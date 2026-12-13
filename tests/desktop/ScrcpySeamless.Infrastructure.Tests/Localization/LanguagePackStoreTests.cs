using System.Net;
using System.Security.Cryptography;
using ScrcpySeamless.Infrastructure.Localization;
using Xunit;

namespace ScrcpySeamless.Infrastructure.Tests.Localization;

public sealed class LanguagePackStoreTests : IDisposable
{
    private static readonly byte[] Contents = """{"locale":"pt-BR","messages":{"test":"Teste"}}"""u8.ToArray();
    private static readonly LanguagePack Pack = new("pt-BR", "Português", Contents.Length,
        Convert.ToHexStringLower(SHA256.HashData(Contents)));
    private readonly string root = Directory.CreateTempSubdirectory("seamless-language-").FullName;
    private string DirectoryPath => Path.Combine(root, "translations");
    private string InstalledPath => Path.Combine(DirectoryPath, "pt-BR.json");

    [Fact]
    public async Task InstallAndSelectAreSeparateAndInstalledLanguagesWorkOffline()
    {
        using HttpClient client = new(new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://raw.githubusercontent.com/Nexusov/scrcpy-seamless/18e0639120d2879a86f3315d1f42cde2563275a7/lang/pt-BR.json",
                request.RequestUri!.AbsoluteUri);
            return Success(Contents);
        }));
        using var store = Create(client);
        Assert.Equal("en", store.SelectedLocale);
        Assert.False(store.Exists(Pack.Locale));
        Assert.False(Directory.Exists(DirectoryPath));
        Assert.Throws<InvalidDataException>(() => store.Select(Pack.Locale));

        var progress = new List<int>();
        await store.DownloadAsync(Pack.Locale, new ProgressSink(progress.Add), TestContext.Current.CancellationToken);
        Assert.Equal(0, progress.First());
        Assert.Equal(100, progress.Last());
        Assert.Equal(progress.Order(), progress);
        Assert.Equal("en", store.SelectedLocale);
        store.Select(Pack.Locale);

        using HttpClient offline = new(new Handler(_ => throw new InvalidOperationException("Unexpected network access.")));
        using var reopened = Create(offline);
        Assert.Equal(Pack.Locale, reopened.SelectedLocale);
        Assert.True(reopened.Exists(Pack.Locale));
        Assert.Equal(Contents, reopened.ReadInstalled(Pack.Locale));
        Assert.Throws<InvalidOperationException>(() => reopened.Remove(Pack.Locale));
        reopened.Select("en");
        reopened.Select(Pack.Locale);
        reopened.Select("en");
        reopened.Remove(Pack.Locale);
        Assert.False(reopened.Exists(Pack.Locale));
        Assert.Throws<InvalidOperationException>(() => reopened.Remove("en"));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task ShortCorruptOrOversizedBodyCannotReplaceInstalledBytes(int sizeDelta, bool chunked)
    {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllBytes(InstalledPath, Contents);
        using HttpClient client = new(new Handler(_ =>
        {
            var response = Success(new byte[Contents.Length + sizeDelta]);

            if (chunked)
            {
                response.Content.Headers.ContentLength = null;
                Assert.Null(response.Content.Headers.ContentLength);
            }

            return response;
        }));
        using var store = Create(client);
        store.Select(Pack.Locale);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.DownloadAsync(Pack.Locale, new ProgressSink(_ => { }), TestContext.Current.CancellationToken));
        Assert.Equal(Contents, File.ReadAllBytes(InstalledPath));
        Assert.Equal(Pack.Locale, store.SelectedLocale);
        Assert.Empty(Directory.GetFiles(DirectoryPath, "*.tmp"));
    }

    [Fact]
    public async Task ContractValidationAppliesToBothDiskAndDownloadedBytes()
    {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllBytes(InstalledPath, Contents);
        using HttpClient client = new(new Handler(_ => Success(Contents)));
        using LanguagePackStore store = new(root, [Pack], (_, _) => false, client);
        Assert.True(store.Exists(Pack.Locale));
        Assert.Null(store.ReadInstalled(Pack.Locale));
        Assert.Throws<InvalidDataException>(() => store.Select(Pack.Locale));
        store.Remove(Pack.Locale);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.DownloadAsync(Pack.Locale, new ProgressSink(_ => { }), TestContext.Current.CancellationToken));
        Assert.False(store.Exists(Pack.Locale));
    }

    [Fact]
    public void MissingOrCorruptSelectionAndDamagedPackAreRecoverable()
    {
        using HttpClient client = new(new Handler(_ => throw new InvalidOperationException()));
        using var store = Create(client);
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(Path.Combine(DirectoryPath, "selected.txt"), "../pt-BR");
        Assert.Equal("en", store.SelectedLocale);
        File.WriteAllBytes(InstalledPath, Contents);
        store.Select(Pack.Locale);
        File.WriteAllBytes(InstalledPath, new byte[Contents.Length]);
        Assert.True(store.Exists(Pack.Locale));
        Assert.Null(store.ReadInstalled(Pack.Locale));
        Assert.Equal(Pack.Locale, store.SelectedLocale);
        store.Select("en");
        store.Remove(Pack.Locale);
        Assert.Null(store.ReadInstalled(Pack.Locale));
        Assert.Equal("en", store.SelectedLocale);
    }

    [Theory]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task HttpFailuresPreserveStatusAndDoNotInstall(HttpStatusCode status)
    {
        using HttpClient client = new(new Handler(_ => new HttpResponseMessage(status)));
        using var store = Create(client);
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            store.DownloadAsync(Pack.Locale, new ProgressSink(_ => { }), TestContext.Current.CancellationToken));
        Assert.Equal(status, exception.StatusCode);
        Assert.False(store.Exists(Pack.Locale));
        Assert.Equal("en", store.SelectedLocale);
    }

    [Fact]
    public async Task FailedInstallLeavesOriginalSelectionAndFilesystemEntryIntact()
    {
        using HttpClient client = new(new Handler(_ => Success(Contents)));
        using var store = Create(client);
        Directory.CreateDirectory(InstalledPath);
        var progress = new List<int>();
        await Assert.ThrowsAsync<IOException>(() =>
            store.DownloadAsync(Pack.Locale, new ProgressSink(progress.Add), TestContext.Current.CancellationToken));
        Assert.DoesNotContain(100, progress);
        Assert.True(Directory.Exists(InstalledPath));
        Assert.Empty(Directory.GetFiles(DirectoryPath, "*.tmp"));
        Assert.Equal("en", store.SelectedLocale);
    }

    [Fact]
    public async Task CancellationDuringDownloadDoesNotCommitOrReportSuccess()
    {
        using HttpClient client = new(new Handler(_ => Success(Contents)));
        using var store = Create(client);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var progress = new ProgressSink(value =>
        {
            Assert.InRange(value, 0, 99);
            if (value > 0)
            {
                cancelled.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.DownloadAsync(Pack.Locale, progress, cancelled.Token));
        Assert.False(store.Exists(Pack.Locale));
    }

    [Theory]
    [InlineData("../pt-BR")]
    [InlineData("PT-br")]
    [InlineData("other")]
    public async Task UnknownLocaleNeverBecomesAPathOrRequest(string locale)
    {
        using HttpClient client = new(new Handler(_ => throw new InvalidOperationException()));
        using var store = Create(client);
        Assert.Throws<ArgumentException>(() => store.Remove(locale));
        Assert.Throws<ArgumentException>(() => store.Select(locale));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.DownloadAsync(locale, new ProgressSink(_ => { }), TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(DirectoryPath));
    }

    private LanguagePackStore Create(HttpClient client) =>
        new(root, [Pack], (bytes, locale) => locale == Pack.Locale && bytes.AsSpan().SequenceEqual(Contents), client);

    private static HttpResponseMessage Success(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(bytes, writable: false)) };

    public void Dispose() => Directory.Delete(root, recursive: true);

    private sealed class ProgressSink(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request));
    }
}
