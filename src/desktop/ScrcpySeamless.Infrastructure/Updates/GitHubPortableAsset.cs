using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using ScrcpySeamless.Core.Application.Updates;

namespace ScrcpySeamless.Infrastructure.Updates;

internal static class GitHubPortableAsset
{
    private const string AssetPrefix = "https://api.github.com/repos/Nexusov/scrcpy-seamless/releases/assets/";
    private const string RedirectHost = "release-assets.githubusercontent.com";
    private const string RedirectPath = "/github-production-release-asset/";
    private const string DigestPrefix = "sha256:";
    private const int DigestHexLength = 64;
    private const long MaximumArchiveBytes = 512L * 1024 * 1024;
    private const int BufferBytes = 64 * 1024;
    private static readonly TimeSpan DownloadBudget = TimeSpan.FromMinutes(10);

    public static PortableReleaseAsset? Read(JsonElement release, string version)
    {
        if (version.Contains('+') || GetUnique(release, "immutable").ValueKind != JsonValueKind.True ||
            GetUnique(release, "assets") is not { ValueKind: JsonValueKind.Array } assets)
        {
            return null;
        }

        string suffix = OperatingSystem.IsLinux() ? "linux-x64.tar.gz" : "win-x64.zip";
        string expectedName = $"scrcpy-seamless-{version}-{suffix}";
        PortableReleaseAsset? result = null;

        foreach (JsonElement asset in assets.EnumerateArray())
        {
            JsonElement name = GetUnique(asset, "name");

            if (name.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            if (!name.ValueEquals(expectedName))
            {
                continue;
            }

            if (result is not null || !TryReadAsset(asset, out result))
            {
                return null;
            }
        }

        return result;
    }

    private static bool TryReadAsset(JsonElement asset, out PortableReleaseAsset? portable)
    {
        portable = null;
        JsonElement state = GetUnique(asset, "state");
        JsonElement size = GetUnique(asset, "size");
        JsonElement id = GetUnique(asset, "id");
        JsonElement digest = GetUnique(asset, "digest");

        if (state.ValueKind != JsonValueKind.String || !state.ValueEquals("uploaded") ||
            size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out long bytes) ||
            bytes is <= 0 or > MaximumArchiveBytes || id.ValueKind != JsonValueKind.Number ||
            !id.TryGetInt64(out long assetId) || assetId <= 0 || digest.ValueKind != JsonValueKind.String ||
            digest.GetString() is not { } digestText || !digestText.StartsWith(DigestPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string sha256 = digestText[DigestPrefix.Length..];

        if (!IsDigest(sha256))
        {
            return false;
        }

        Uri url = new(AssetPrefix + assetId.ToString(CultureInfo.InvariantCulture));
        portable = new(url, bytes, sha256);
        return true;
    }

    private static JsonElement GetUnique(JsonElement element, string name)
    {
        JsonElement result = default;

        if (element.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!property.NameEquals(name))
            {
                continue;
            }

            if (result.ValueKind != JsonValueKind.Undefined)
            {
                return default;
            }

            result = property.Value;
        }

        return result;
    }

    public static async Task DownloadAsync(HttpClient client, TimeProvider timeProvider, PortableReleaseAsset asset,
        Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(destination);

        if (!IsTrustedAssetUri(asset.DownloadUri) || !IsDigest(asset.Sha256) || asset.Size is <= 0 or > MaximumArchiveBytes)
        {
            throw new ArgumentException("The portable release asset metadata is invalid.", nameof(asset));
        }

        if (!destination.CanWrite || !destination.CanSeek || destination.Length != 0 || destination.Position != 0)
        {
            throw new ArgumentException("A fresh, empty destination stream is required.", nameof(destination));
        }

        using CancellationTokenSource deadline = new(DownloadBudget, timeProvider);
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        lifetime.Token.ThrowIfCancellationRequested();
        using HttpResponseMessage response = await RequestAsync(client, asset.DownloadUri, api: true, lifetime.Token)
            .ConfigureAwait(false);

        if (response.StatusCode != HttpStatusCode.Found)
        {
            await CopyVerifiedAsync(response, asset, destination, lifetime.Token).ConfigureAwait(false);
            return;
        }

        Uri? redirect = response.Headers.Location;

        if (!IsTrustedCdnUri(redirect))
        {
            throw new IOException("GitHub returned an unexpected portable asset redirect.");
        }

        using HttpResponseMessage redirected = await RequestAsync(client, redirect!, api: false, lifetime.Token)
            .ConfigureAwait(false);
        await CopyVerifiedAsync(redirected, asset, destination, lifetime.Token).ConfigureAwait(false);
    }

    private static async Task<HttpResponseMessage> RequestAsync(HttpClient client, Uri uri, bool api, CancellationToken token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("scrcpy-Seamless-portable-update/1.0");

        if (api)
        {
            request.Headers.Accept.ParseAdd("application/octet-stream");
            request.Headers.Add("X-GitHub-Api-Version", GitHubReleaseChecker.ApiVersion);
        }

        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
    }

    private static async Task CopyVerifiedAsync(HttpResponseMessage response, PortableReleaseAsset asset,
        Stream destination, CancellationToken token)
    {
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new IOException("GitHub did not return a portable archive body.");
        }

        if (response.Content.Headers.ContentLength is long length && length != asset.Size)
        {
            throw new InvalidDataException("The portable archive length does not match the release metadata.");
        }

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using Stream source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] buffer = new byte[BufferBytes];
        long remaining = asset.Size;

        while (true)
        {
            int requested = (int)Math.Min(buffer.Length, remaining + 1);
            int read = await source.ReadAsync(buffer.AsMemory(0, requested), token).ConfigureAwait(false);

            if (read == 0)
            {
                break;
            }

            if (read > remaining)
            {
                throw new InvalidDataException("The portable archive exceeds its declared length.");
            }

            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            remaining -= read;
        }

        if (remaining != 0 || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(asset.Sha256)))
        {
            throw new InvalidDataException("The portable archive length or SHA-256 does not match the release metadata.");
        }

        await destination.FlushAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    private static bool IsTrustedAssetUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || !uri.AbsoluteUri.StartsWith(AssetPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> id = uri.AbsoluteUri.AsSpan(AssetPrefix.Length);
        return !id.IsEmpty && id[0] is >= '1' and <= '9' &&
            long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private static bool IsTrustedCdnUri(Uri? uri) => uri is { IsAbsoluteUri: true } &&
        uri.Scheme == Uri.UriSchemeHttps && uri.Host == RedirectHost && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.AbsolutePath.StartsWith(RedirectPath, StringComparison.Ordinal);

    private static bool IsDigest(string? digest) => digest is { Length: DigestHexLength } && digest.All(Uri.IsHexDigit);
}
