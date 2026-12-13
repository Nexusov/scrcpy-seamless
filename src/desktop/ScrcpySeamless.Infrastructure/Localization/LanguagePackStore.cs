using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ScrcpySeamless.Infrastructure.Localization;

public sealed record LanguagePack(string Locale, string Name, int Bytes, string Sha256, string? PreviousSha256 = null, string? Rc5Sha256 = null);

/// <summary>Installs only catalogued packs. The primary Desktop serializes changes within its data root.</summary>
public sealed class LanguagePackStore : IDisposable
{
    private const string BaseUrl = "https://raw.githubusercontent.com/Nexusov/scrcpy-seamless/18e0639120d2879a86f3315d1f42cde2563275a7/lang/";
    private const int MaximumPackBytes = 256 * 1024;
    private const int MaximumLocaleBytes = 7;
    private const int ChunkBytes = 8192;
    private static readonly TimeSpan DownloadBudget = TimeSpan.FromSeconds(30);
    private readonly string directory;
    private readonly Dictionary<string, LanguagePack> packs = new(StringComparer.Ordinal);
    private readonly Func<byte[], string, bool> validate;
    private readonly HttpClient client;
    private readonly bool ownsClient;

    public LanguagePackStore(string dataRoot, IReadOnlyList<LanguagePack> catalog,
        Func<byte[], string, bool> validate, HttpClient? client = null)
    {
        directory = Path.Combine(Path.GetFullPath(dataRoot), "translations");
        this.validate = validate;

        foreach (var pack in catalog)
        {
            if (pack.Locale == "en" || !Regex.IsMatch(pack.Locale, @"\A[a-z]{2}(?:-(?:[A-Z]{2}|[A-Z][a-z]{3}))?\z")
                || pack.Bytes is <= 0 or > MaximumPackBytes || pack.Sha256.Length != SHA256.HashSizeInBytes * 2
                || !pack.Sha256.All(char.IsAsciiHexDigit) || !packs.TryAdd(pack.Locale, pack))
            {
                throw new ArgumentException("Invalid language catalog.", nameof(catalog));
            }
        }

        ownsClient = client is null;
        this.client = client ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    }

    private string SelectionPath => Path.Combine(directory, "selected.txt");

    /// <summary>A saved choice is distinct from a pack that is still installed and valid.</summary>
    public string SelectedLocale
    {
        get
        {
            var bytes = ReadBounded(SelectionPath, MaximumLocaleBytes);
            string locale = bytes is null ? "en" : Encoding.ASCII.GetString(bytes);
            return packs.ContainsKey(locale) ? locale : "en";
        }
    }

    public bool Exists(string locale) => locale == "en" || CheckPath(PackPath(GetPack(locale)));

    public byte[]? ReadInstalled(string locale)
    {
        if (locale == "en")
        {
            return null;
        }

        var pack = GetPack(locale);
        var bytes = ReadBounded(PackPath(pack), pack.Bytes);
        if (bytes is null)
        {
            return null;
        }

        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        bool pinned = (bytes.Length == pack.Bytes && hash.Equals(pack.Sha256, StringComparison.OrdinalIgnoreCase))
            || hash.Equals(pack.Rc5Sha256, StringComparison.OrdinalIgnoreCase)
            || hash.Equals(pack.PreviousSha256, StringComparison.OrdinalIgnoreCase);
        return pinned && validate(bytes, locale) ? bytes : null;
    }

    public void Select(string locale)
    {
        if (locale != "en" && ReadInstalled(locale) is null)
        {
            throw new InvalidDataException("This translation is missing or invalid.");
        }

        ReplaceFile(SelectionPath, Encoding.ASCII.GetBytes(locale), CancellationToken.None);
    }

    public void Remove(string locale)
    {
        if (locale == "en" || locale == SelectedLocale)
        {
            throw new InvalidOperationException("The built-in or selected language cannot be removed.");
        }

        string path = PackPath(GetPack(locale));

        if (CheckPath(path))
        {
            File.Delete(path);
        }
    }

    public async Task DownloadAsync(string locale, IProgress<int> percent, CancellationToken token)
    {
        var pack = GetPack(locale);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(DownloadBudget);
        lifetime.Token.ThrowIfCancellationRequested();
        percent.Report(0);
        byte[] bytes;

        try
        {
            bytes = await FetchAsync(pack, percent, lifetime.Token).ConfigureAwait(false);
        }
        catch (IOException error)
        {
            throw new HttpRequestException("Failed to read the language download.", error);
        }

        lifetime.Token.ThrowIfCancellationRequested();

        if (!Matches(pack, bytes))
        {
            throw new InvalidDataException("Language file failed verification.");
        }

        ReplaceFile(PackPath(pack), bytes, lifetime.Token);
        percent.Report(100);
    }

    private async Task<byte[]> FetchAsync(LanguagePack pack, IProgress<int> percent, CancellationToken token)
    {
        using var response = await client.GetAsync(BaseUrl + pack.Locale + ".json",
            HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException("Language download failed.", null, response.StatusCode);
        }

        if (response.Content.Headers.ContentLength is long length && length != pack.Bytes)
        {
            throw new InvalidDataException("Unexpected translation size.");
        }

        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] bytes = new byte[pack.Bytes];
        int received = 0;
        int previous = 0;

        while (received < bytes.Length)
        {
            int count = Math.Min(ChunkBytes, bytes.Length - received);
            int read = await stream.ReadAsync(bytes.AsMemory(received, count), token).ConfigureAwait(false);

            if (read == 0)
            {
                throw new InvalidDataException("Incomplete translation.");
            }

            received += read;
            int progress = Math.Min(99, received * 100 / bytes.Length);

            if (progress != previous)
            {
                previous = progress;
                percent.Report(progress);
            }
        }

        if (await stream.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0)
        {
            throw new InvalidDataException("Oversized translation.");
        }

        return bytes;
    }

    private LanguagePack GetPack(string locale) => packs.TryGetValue(locale, out var pack)
        ? pack : throw new ArgumentException("Unknown language.", nameof(locale));

    private string PackPath(LanguagePack pack) => Path.Combine(directory, pack.Locale + ".json");

    private bool Matches(LanguagePack pack, byte[] bytes) =>
        bytes.Length == pack.Bytes &&
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), pack.Sha256, StringComparison.OrdinalIgnoreCase) &&
        validate(bytes, pack.Locale);

    private bool CheckPath(string path)
    {
        for (DirectoryInfo? parent = new(directory); parent is not null; parent = parent.Parent)
        {
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Translation directories must not be links.");
            }
        }

        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                throw new IOException("Expected a regular translation file.");
            }

            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private byte[]? ReadBounded(string path, int limit)
    {
        if (!CheckPath(path))
        {
            return null;
        }

        using var input = File.OpenRead(path);

        if (input.Length > limit)
        {
            return null;
        }

        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    private void ReplaceFile(string destination, byte[] bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckPath(destination);
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);

        try
        {
            using (output)
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    public void Dispose()
    {
        if (ownsClient)
        {
            client.Dispose();
        }
    }
}
