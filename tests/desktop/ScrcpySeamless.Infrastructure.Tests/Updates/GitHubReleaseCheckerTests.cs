using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ScrcpySeamless.Core.Application.Updates;
using ScrcpySeamless.Infrastructure.Updates;
using Xunit;

namespace ScrcpySeamless.Infrastructure.Tests.Updates;

public sealed class GitHubReleaseCheckerTests
{
    private static readonly TimeSpan TestBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private const string Release = "[{\"tag_name\":\"v2.0.1\",\"draft\":false,\"prerelease\":false}]";
    private static readonly string PackageSuffix = OperatingSystem.IsLinux() ? "linux-x64.tar.gz" : "win-x64.zip";
    private static readonly string OtherSuffix = OperatingSystem.IsLinux() ? "win-x64.zip" : "linux-x64.tar.gz";
    private static readonly string PackageName = $"scrcpy-seamless-2.0.1-{PackageSuffix}";
    private const string AssetUrl = "https://api.github.com/repos/Nexusov/scrcpy-seamless/releases/assets/42";
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancellingUnusedStagingPreservesInstallationAndBackups(bool backupPresent)
    {
        string root = Directory.CreateTempSubdirectory("seamless-test-").FullName;

        try
        {
            string install = Directory.CreateDirectory(Path.Combine(root, "portable")).FullName;
            var update = new PortableUpdateOperation(install, "2.0.1", new(new Uri(AssetUrl), 1, Digest));
            string work = update.StagingDirectory;
            Directory.CreateDirectory(Path.Combine(work, "staged"));
            File.WriteAllText(Path.Combine(work, "staged", "test.txt"), "test");

            if (backupPresent)
            {
                Directory.CreateDirectory(Path.Combine(work, "backup"));
            }

            update.Cancel();
            Assert.Equal(backupPresent, Directory.Exists(work));
            Assert.True(Directory.Exists(install));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private const string CdnUrl = "https://release-assets.githubusercontent.com/github-production-release-asset/test?token=fixture";
    private static readonly byte[] Payload = "synthetic ZIP"u8.ToArray();
    private static readonly string Digest = Convert.ToHexString(SHA256.HashData(Payload));

    [Fact]
    public async Task RequestsOnlyExplicitFixedOfficialMetadataAndConstructsTrustedLink()
    {
        using Handler handler = new((message, _) =>
        {
            Assert.Equal(HttpMethod.Get, message.Method);
            Assert.Equal("https://api.github.com/repos/Nexusov/scrcpy-seamless/releases?per_page=30", message.RequestUri!.AbsoluteUri);
            Assert.Equal("application/vnd.github+json", Assert.Single(message.Headers.Accept).MediaType);
            Assert.Equal("2026-03-10", Assert.Single(message.Headers.GetValues("X-GitHub-Api-Version")));
            Assert.NotEmpty(message.Headers.UserAgent);
            Assert.Null(message.Headers.Authorization);
            Assert.False(message.Headers.Contains("Cookie"));
            return Task.FromResult(Json("[{\"tag_name\":\"v2.0.1+build.7\",\"draft\":false,\"prerelease\":false," +
                "\"html_url\":\"https://untrusted.invalid/launch\",\"body\":\"<script>private</script>\"}]"));
        });
        using GitHubReleaseChecker checker = Checker(handler);
        Assert.Equal(0, handler.Calls);

        ReleaseCheckResult result = await checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.Calls);
        Assert.Equal(ReleaseCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal("2.0.1+build.7", result.Version);
        Assert.Equal("https://github.com/Nexusov/scrcpy-seamless/releases/tag/v2.0.1%2Bbuild.7", result.ReleaseUri!.AbsoluteUri);
        Assert.Equal("github.com", result.ReleaseUri.Host);
    }

    [Theory]
    [InlineData("2.0.0-rc.1+build", ReleaseChannel.Prerelease, "2.0.0")]
    [InlineData("2.0.0", ReleaseChannel.Stable, "2.0.1")]
    public async Task NewImmutableReleaseUsesTheExactPortableAssetFromTheRepositoryApi(
        string current, ReleaseChannel channel, string published)
    {
        var archive = Asset(name: $"scrcpy-seamless-{published}-{PackageSuffix}");
        var other = Asset(name: $"scrcpy-seamless-{published}-{OtherSuffix}", id: 101);
        using Handler handler = Respond(PortableRelease([other, archive], version: published));
        using GitHubReleaseChecker checker = Checker(handler);

        ReleaseCheckResult result = await checker.CheckAsync(new(current, channel), TestContext.Current.CancellationToken);

        Assert.Equal(ReleaseCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(published, result.Version);
        Assert.Equal($"https://github.com/Nexusov/scrcpy-seamless/releases/tag/v{published}", result.ReleaseUri!.AbsoluteUri);
        Assert.Equal(new PortableReleaseAsset(new(AssetUrl), Payload.Length, Digest), result.PortableAsset);
    }

    [Theory]
    [InlineData("mutable")]
    [InlineData("duplicate")]
    [InlineData("invalid hash")]
    [InlineData("missing hash")]
    [InlineData("wrong name")]
    [InlineData("large")]
    [InlineData("not uploaded")]
    [InlineData("invalid id")]
    [InlineData("other platform")]
    public async Task IneligibleAssetStillOffersNotificationWithoutInstallation(string reason)
    {
        object asset = reason switch
        {
            "invalid hash" => Asset(digest: "sha256:not-a-hash"),
            "missing hash" => new { name = PackageName, id = 42, size = Payload.Length, state = "uploaded" },
            "wrong name" => Asset(name: "scrcpy-seamless-2.0.1-win-x64-g00000000.zip"),
            "large" => Asset(size: 512L * 1024 * 1024 + 1),
            "not uploaded" => Asset(state: "starter"),
            "invalid id" => Asset(id: -1),
            "other platform" => Asset(name: $"scrcpy-seamless-2.0.1-{OtherSuffix}"),
            _ => Asset(),
        };
        object[] assets = reason == "duplicate" ? [asset, asset] : [asset];
        using Handler handler = Respond(PortableRelease(assets, immutable: reason != "mutable"));
        using GitHubReleaseChecker checker = Checker(handler);

        ReleaseCheckResult result = await checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken);

        Assert.Equal(ReleaseCheckStatus.UpdateAvailable, result.Status);
        Assert.NotNull(result.ReleaseUri);
        Assert.Null(result.PortableAsset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DownloadsOnlyFromRepositoryAndApprovedRedirectWithMatchingDigest(bool redirect)
    {
        List<string> destinations = [];
        using Handler handler = new((request, _) =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            destinations.Add(url);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));

            if (url == AssetUrl)
            {
                Assert.Equal("application/octet-stream", Assert.Single(request.Headers.Accept).MediaType);

                if (redirect)
                {
                    return Task.FromResult(Redirect(CdnUrl));
                }
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        });
        using GitHubReleaseChecker checker = Checker(handler);
        using MemoryStream target = new();

        await checker.DownloadAsync(new(new(AssetUrl), Payload.Length, Digest), target, TestContext.Current.CancellationToken);

        Assert.Equal(Payload, target.ToArray());
        Assert.Equal(redirect ? [AssetUrl, CdnUrl] : new[] { AssetUrl }, destinations);
    }

    [Theory]
    [InlineData("https://example.invalid/github-production-release-asset/test")]
    [InlineData("http://release-assets.githubusercontent.com/github-production-release-asset/test")]
    [InlineData("https://fake@release-assets.githubusercontent.com/github-production-release-asset/test")]
    [InlineData("https://release-assets.githubusercontent.com:1234/github-production-release-asset/test")]
    [InlineData("https://release-assets.githubusercontent.com/other/test")]
    public async Task UnexpectedRedirectNeverContactsItsDestination(string location)
    {
        using Handler handler = new((_, _) => Task.FromResult(Redirect(location)));
        using GitHubReleaseChecker checker = Checker(handler);
        using MemoryStream target = new();

        await Assert.ThrowsAsync<IOException>(() => checker.DownloadAsync(new(new(AssetUrl), Payload.Length, Digest), target,
            TestContext.Current.CancellationToken));

        Assert.Equal(1, handler.Calls);
        Assert.Equal(0, target.Length);
    }

    [Theory]
    [InlineData("larger")]
    [InlineData("smaller")]
    [InlineData("same length tampered")]
    public async Task UntrustedDownloadSizeOrSha256CannotComplete(string mismatch)
    {
        byte[] body = mismatch switch
        {
            "larger" => [.. Payload, byte.MaxValue, byte.MaxValue],
            "smaller" => Payload[..^1],
            _ => Enumerable.Repeat(byte.MaxValue, Payload.Length).ToArray(),
        };
        using TrackingStream source = new(body);
        using Handler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(source),
        }));
        using GitHubReleaseChecker checker = Checker(handler);
        using MemoryStream target = new();

        await Assert.ThrowsAsync<InvalidDataException>(() => checker.DownloadAsync(new(new(AssetUrl), Payload.Length, Digest), target,
            TestContext.Current.CancellationToken));

        Assert.InRange(source.BytesRead, 1, Payload.Length + 1);
        Assert.InRange(target.Length, 0, Payload.Length);
        Assert.True(source.Disposed);
    }

    [Fact]
    public async Task CancellationReleasesAWaitingAssetBody()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using BlockingReadStream source = new(entered);
        using Handler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(source),
        }));
        using GitHubReleaseChecker checker = Checker(handler);
        using MemoryStream target = new();
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Task download = checker.DownloadAsync(new(new(AssetUrl), Payload.Length, Digest), target, cancellation.Token);
        await entered.Task.WaitAsync(TestBudget, TestContext.Current.CancellationToken);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download.WaitAsync(TestBudget, TestContext.Current.CancellationToken));
        Assert.True(source.Disposed);
        Assert.Equal(0, target.Length);
    }

    private static object Asset(string? name = null, long? size = null, string? digest = null, long id = 42,
        string state = "uploaded") => new
    {
        name = name ?? PackageName, size = size ?? Payload.Length, digest = digest ?? "sha256:" + Digest, id, state,
        browser_download_url = "https://untrusted.invalid/fixture",
    };

    private static string PortableRelease(object[] assets, bool immutable = true, string version = "2.0.1") => JsonSerializer.Serialize(new[]
    {
        new { tag_name = $"v{version}", draft = false, prerelease = false, immutable, assets },
    });

    private static HttpResponseMessage Redirect(string location)
    {
        HttpResponseMessage response = new(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location);
        return response;
    }

    [Theory]
    [InlineData(ReleaseChannel.Stable, "2.0.0")]
    [InlineData(ReleaseChannel.Prerelease, "2.1.0-beta.11")]
    public async Task SelectsSemanticMaximumWithinExplicitChannel(ReleaseChannel channel, string expected)
    {
        string[] tags = ["v2.1.0-beta.2", "v2.0.0", "v2.1.0-beta.11", "v1.9.9", "old-unversioned"];
        string body = JsonSerializer.Serialize(tags.Select(tag => new
        {
            tag_name = tag,
            draft = false,
            prerelease = tag.Contains("beta", StringComparison.Ordinal),
        }));
        using Handler handler = Respond(body);
        using GitHubReleaseChecker checker = Checker(handler);

        ReleaseCheckResult result = await checker.CheckAsync(new("1.0.0", channel), TestContext.Current.CancellationToken);

        Assert.Equal(ReleaseCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(expected, result.Version);
    }

    [Theory]
    [InlineData("2.0.1+local", "v2.0.1+other")]
    [InlineData("3.0.0-dev.1", "v2.0.1")]
    public async Task DoesNotInventUpdateFromBuildMetadataOrOlderWindow(string current, string tag)
    {
        using Handler handler = Respond($"[{{\"tag_name\":\"{tag}\",\"draft\":false,\"prerelease\":false}}]");
        using GitHubReleaseChecker checker = Checker(handler);
        ReleaseCheckResult result = await checker.CheckAsync(new(current, ReleaseChannel.Prerelease), TestContext.Current.CancellationToken);
        Assert.Equal(ReleaseCheckStatus.NoNewerRelease, result.Status);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"tag_name\":\"v99.0.0\",\"draft\":true,\"prerelease\":false}]")]
    [InlineData("[{\"tag_name\":\"v99.0.0-beta\",\"draft\":false,\"prerelease\":false}]")]
    [InlineData("[{\"tag_name\":\"not-semver\",\"draft\":false,\"prerelease\":false}]")]
    public async Task UnknownTagsDraftsAndExcludedChannelDoNotBecomeAnUpdate(string body)
    {
        using Handler handler = Respond(body);
        using GitHubReleaseChecker checker = Checker(handler);
        Assert.Equal(ReleaseCheckStatus.NoEligibleRelease,
            (await checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken)).Status);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("[{\"tag_name\":\"v2.0.1\",\"draft\":false}]")]
    [InlineData("[{\"tag_name\":42,\"draft\":false,\"prerelease\":false}]")]
    [InlineData("[{\"tag_name\":\"v2.0.1\",\"draft\":\"false\",\"prerelease\":false}]")]
    [InlineData("[{\"tag_name\":\"v2.0.1\",\"draft\":true,\"draft\":false,\"prerelease\":false}]")]
    [InlineData("[{")]
    public async Task RejectsMalformedOrAmbiguousMetadataWithoutRawOutput(string body)
    {
        using Handler handler = Respond(body);
        using GitHubReleaseChecker checker = Checker(handler);
        ReleaseCheckResult result = await checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken);
        Assert.Equal(ReleaseCheckStatus.InvalidResponse, result.Status);
        Assert.Null(result.Version);
        Assert.Null(result.ReleaseUri);
    }

    [Fact]
    public async Task BoundsEntryCountAndJsonDepth()
    {
        string entry = Release[1..^1];
        using Handler many = Respond("[" + string.Join(',', Enumerable.Repeat(entry, GitHubReleaseChecker.MaximumReleases + 1)) + "]");
        using GitHubReleaseChecker manyChecker = Checker(many);
        Assert.Equal(ReleaseCheckStatus.InvalidResponse,
            (await manyChecker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken)).Status);
        string deep = "[{\"tag_name\":\"v2.0.1\",\"draft\":false,\"prerelease\":false,\"ignored\":" +
            new string('[', GitHubReleaseChecker.MaximumJsonDepth) + "0" + new string(']', GitHubReleaseChecker.MaximumJsonDepth) + "}]";
        using Handler nested = Respond(deep);
        using GitHubReleaseChecker nestedChecker = Checker(nested);
        Assert.Equal(ReleaseCheckStatus.InvalidResponse,
            (await nestedChecker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BoundsDeclaredAndUndeclaredBodyAndDisposesStream(bool declared)
    {
        TrackingStream stream = new(new byte[GitHubReleaseChecker.MaximumResponseBytes + 8192]);
        using Handler handler = new((_, _) =>
        {
            StreamContent content = new(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            if (declared)
            {
                content.Headers.ContentLength = GitHubReleaseChecker.MaximumResponseBytes + 8192;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using GitHubReleaseChecker checker = Checker(handler);
        Assert.Equal(ReleaseCheckStatus.ResponseTooLarge,
            (await checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken)).Status);
        Assert.True(stream.Disposed);
        Assert.Equal(declared ? 0 : GitHubReleaseChecker.MaximumResponseBytes + 1, stream.BytesRead);
    }

    [Theory]
    [InlineData(429, null, ReleaseCheckStatus.RateLimited)]
    [InlineData(403, "0", ReleaseCheckStatus.RateLimited)]
    [InlineData(403, "12", ReleaseCheckStatus.Unavailable)]
    [InlineData(404, null, ReleaseCheckStatus.Unavailable)]
    [InlineData(500, null, ReleaseCheckStatus.Unavailable)]
    [InlineData(302, null, ReleaseCheckStatus.Unavailable)]
    public async Task ReportsHttpStatesWithoutRetryOrRedirect(int code, string? remaining, ReleaseCheckStatus expected)
    {
        using Handler handler = new((_, _) =>
        {
            HttpResponseMessage response = new((HttpStatusCode)code);
            response.Headers.Location = new Uri("https://untrusted.invalid/");

            if (remaining is not null)
            {
                response.Headers.Add("X-RateLimit-Remaining", remaining);
            }

            return Task.FromResult(response);
        });
        using GitHubReleaseChecker checker = Checker(handler);
        Assert.Equal(expected, (await checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken)).Status);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task SecondaryRateLimitHasTypedStatus()
    {
        using Handler handler = new((_, _) =>
        {
            HttpResponseMessage response = new(HttpStatusCode.Forbidden);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return Task.FromResult(response);
        });
        using GitHubReleaseChecker checker = Checker(handler);
        Assert.Equal(ReleaseCheckStatus.RateLimited,
            (await checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task CancellationAndControlledTimeoutRemainDistinct()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using Handler handler = new(async (_, token) =>
        {
            entered.TrySetResult();
            TaskCompletionSource<HttpResponseMessage> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration = token.Register(() => pending.TrySetCanceled(token));
            return await pending.Task;
        });
        ManualClock clock = new();
        using GitHubReleaseChecker checker = new(handler, clock, Timeout);
        using CancellationTokenSource cancellation = new();
        Task<ReleaseCheckResult> checking = checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), cancellation.Token);
        await entered.Task.WaitAsync(TestBudget, TestContext.Current.CancellationToken);
        cancellation.Cancel();
        Assert.Equal(ReleaseCheckStatus.Cancelled, (await checking.WaitAsync(TestBudget, TestContext.Current.CancellationToken)).Status);
        Assert.True(clock.Timer!.Disposed);

        entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        checking = checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestBudget, TestContext.Current.CancellationToken);
        Assert.Equal(Timeout, clock.Timer!.DueTime);
        clock.Timer.Fire();
        Assert.Equal(ReleaseCheckStatus.TimedOut, (await checking.WaitAsync(TestBudget, TestContext.Current.CancellationToken)).Status);
        Assert.True(clock.Timer.Disposed);
    }

    [Fact]
    public async Task OfflineAndUnattributedCancellationDoNotExposeExceptions()
    {
        using Handler offline = new((_, _) => throw new HttpRequestException("private network details"));
        using GitHubReleaseChecker offlineChecker = Checker(offline);
        ReleaseCheckResult result = await offlineChecker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken);
        Assert.Equal(new ReleaseCheckResult(ReleaseCheckStatus.Offline), result);
        using Handler cancelled = new((_, _) => throw new OperationCanceledException("private details"));
        using GitHubReleaseChecker cancelledChecker = Checker(cancelled);
        Assert.Equal(new ReleaseCheckResult(ReleaseCheckStatus.Unavailable),
            await cancelledChecker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TimeoutWhileReadingBodySettlesStreamAndTimer()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        BlockingReadStream stream = new(entered);
        using Handler handler = new((_, _) =>
        {
            StreamContent content = new(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        ManualClock clock = new();
        using GitHubReleaseChecker checker = new(handler, clock, Timeout);
        Task<ReleaseCheckResult> checking = checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable),
            TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestBudget, TestContext.Current.CancellationToken);
        clock.Timer!.Fire();
        ReleaseCheckResult result = await checking.WaitAsync(TestBudget, TestContext.Current.CancellationToken);
        Assert.Equal(ReleaseCheckStatus.TimedOut, result.Status);
        Assert.True(stream.Disposed);
        Assert.True(clock.Timer.Disposed);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData(null)]
    public async Task MissingOrNonJsonMediaCannotBecomeAnUpdate(string? media)
    {
        using Handler handler = new((_, _) =>
        {
            HttpResponseMessage response = Json(Release);
            response.Content.Headers.ContentType = media is null ? null : new MediaTypeHeaderValue(media);
            return Task.FromResult(response);
        });
        using GitHubReleaseChecker checker = Checker(handler);
        Assert.Equal(ReleaseCheckStatus.InvalidResponse,
            (await checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task InvalidCurrentVersionOrChannelNeverStartsRequest()
    {
        using Handler handler = Respond(Release);
        using GitHubReleaseChecker checker = Checker(handler);
        Assert.Equal(ReleaseCheckStatus.InvalidRequest,
            (await checker.CheckAsync(new("2.0", ReleaseChannel.Stable), TestContext.Current.CancellationToken)).Status);
        Assert.Equal(ReleaseCheckStatus.InvalidRequest,
            (await checker.CheckAsync(new("2.0.0", (ReleaseChannel)42), TestContext.Current.CancellationToken)).Status);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        Assert.Equal(ReleaseCheckStatus.Cancelled,
            (await checker.CheckAsync(new("2.0.0", ReleaseChannel.Stable), cancellation.Token)).Status);
        Assert.Equal(0, handler.Calls);
    }

    private static GitHubReleaseChecker Checker(HttpMessageHandler handler) => new(handler, TimeProvider.System, Timeout);

    private static Handler Respond(string body) => new((_, _) => Task.FromResult(Json(body)));

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return send(request, cancellationToken);
        }
    }

    private class TrackingStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream inner = new(bytes);
        public int BytesRead { get; private set; }
        public bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = inner.Read(buffer.Span);
            BytesRead += read;
            return ValueTask.FromResult(read);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class BlockingReadStream(TaskCompletionSource entered) : TrackingStream([])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            TaskCompletionSource<int> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration = cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));
            return await pending.Task;
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public ManualTimer? Timer { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timer = new(callback, state, dueTime);
            return Timer;
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, TimeSpan dueTime) : ITimer
    {
        public TimeSpan DueTime { get; } = dueTime;
        public bool Disposed { get; private set; }
        public bool Change(TimeSpan dueTime, TimeSpan period) => !Disposed;
        public void Fire() => callback(state);
        public void Dispose() => Disposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
