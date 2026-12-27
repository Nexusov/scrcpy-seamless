using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using ScrcpySeamless.Core.Application.Updates;
using ScrcpySeamless.Infrastructure.Updates;
using Xunit;

namespace ScrcpySeamless.Infrastructure.Tests.Updates;

[SupportedOSPlatform("linux")]
public sealed class LinuxUpdateTests : IDisposable
{
    private const string Old = "2.2.0";
    private const string New = "2.3.0";
    private const string Desktop = "ScrcpySeamless.Desktop";
    private const string Prefix = $"scrcpy-seamless-{New}-linux-x64";
    private static readonly string? Fixture = Environment.GetEnvironmentVariable("SCRCPY_TEST_UPDATE_FIXTURE");
    public static bool Linux => OperatingSystem.IsLinux();
    public static bool HasFixture => Linux && Fixture is not null;
    public static bool HasArchive => Linux && Environment.GetEnvironmentVariable("SCRCPY_TEST_UPDATE_ARCHIVE") is not null;
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("linux update ");
    private string Root => scratch.FullName;
    private string Install => Path.Combine(Root, "portable app");
    private string Archive => Path.Combine(Root, "next.tar.gz");
    private string Staged => Path.Combine(Root, "staged");

    [Fact(Skip = "Requires the assembled Linux release.", SkipUnless = nameof(HasArchive))]
    public void ActualReleaseCanBeStagedForInstallation()
    {
        string archive = Environment.GetEnvironmentVariable("SCRCPY_TEST_UPDATE_ARCHIVE")!;
        string runtime = Environment.GetEnvironmentVariable("SCRCPY_TEST_PRODUCTION_RUNTIME")!;
        string package = Path.GetDirectoryName(runtime)!;
        using var build = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(package, "build-provenance.json")));
        string version = build.RootElement.GetProperty("Version").GetString()!;
        var asset = new PortableReleaseAsset(new Uri("https://example.invalid/"), new FileInfo(archive).Length, Hash(archive));
        string incoming = LinuxPortablePackage.Extract(archive, Staged, version, asset, TestContext.Current.CancellationToken);
        Assert.Equal(LinuxPortablePackage.Verify(package, null, TestContext.Current.CancellationToken), incoming);
    }

    [Theory(Skip = "Requires the Linux update host.", SkipUnless = nameof(HasFixture))]
    [InlineData("commit")]
    [InlineData("exit")]
    [InlineData("cancel")]
    [InlineData("failed")]
    public async Task RealHelperRequiresOwnerExitAndExplicitCommit(string mode)
    {
        CreatePackage(Install, Old, Fixture);
        Directory.CreateDirectory(Path.Combine(Install, "data", "themes"));
        File.WriteAllText(Path.Combine(Install, "data", "themes", "custom"), "blue");
        CreateArchive(Fixture);
        File.WriteAllText(Path.Combine(Root, "fixture.marker"), string.Empty);
        var start = new ProcessStartInfo(Path.Combine(Install, Desktop)) { UseShellExecute = false, ArgumentList = { mode } };
        using var owner = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await owner.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, owner.ExitCode);
        string work = File.ReadAllText(Path.Combine(Root, "armed"));
        if (mode == "failed")
        {
            Assert.Equal(Old + ":failed", await ReadReceiptAsync(Path.Combine(Root, "restarted"), timeout.Token));
            Assert.Equal("blue", File.ReadAllText(Path.Combine(Install, "data", "themes", "custom")));
            return;
        }

        string result = await ReadReceiptAsync(Path.Combine(work, "result"), timeout.Token);
        Assert.Equal("blue", File.ReadAllText(Path.Combine(Install, "data", "themes", "custom")));
        Assert.Equal("saved", File.ReadAllText(Path.Combine(Install, "data", "saved at close")));

        if (mode == "commit")
        {
            Assert.Equal("Installed", result);
            Assert.Equal(New, await ReadReceiptAsync(Path.Combine(Root, "restarted"), timeout.Token));
            Assert.Equal(Old, File.ReadAllText(Path.Combine(work, "backup", "version")));
            Assert.Equal("blue", File.ReadAllText(Path.Combine(work, "backup", "data", "themes", "custom")));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(Install, "data", "themes", "custom")));
            return;
        }

        Assert.Equal("Cancelled", result);
        Assert.Equal(Old, File.ReadAllText(Path.Combine(Install, "version")));
        Assert.False(File.Exists(Path.Combine(Root, "restarted")));
    }

    private static async Task<string> ReadReceiptAsync(string path, CancellationToken token)
    {
        while (!File.Exists(path))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), token);
        }

        return await File.ReadAllTextAsync(path, token);
    }

    [Theory(Skip = "Requires Linux filesystem semantics.", SkipUnless = nameof(Linux))]
    [InlineData("tampered")]
    [InlineData("link")]
    [InlineData("owner")]
    [InlineData("sums")]
    public async Task FailureBeforeExchangeLeavesOriginalTreeIntact(string fault)
    {
        CreatePackage(Install, Old);
        CreateArchive();
        string work = Directory.CreateDirectory(Path.Combine(Root, "work")).FullName;
        var update = await LinuxPortableInstaller.PrepareAsync(Install, work, New, Asset(), Archive,
            TestContext.Current.CancellationToken);
        using var other = fault == "owner" ? File.OpenRead(Path.Combine(Install, "SHA256SUMS")) : null;

        if (fault == "link")
        {
            Directory.CreateSymbolicLink(Path.Combine(Install, "data"), Root);
        }
        else if (fault == "tampered")
        {
            File.AppendAllText(Path.Combine(work, "staged", Desktop), "changed");
        }
        else if (fault == "sums")
        {
            File.AppendAllText(Path.Combine(Install, "SHA256SUMS"), "changed");
        }

        Assert.True(Record.Exception(update.Replace) is InvalidDataException or IOException);
        Assert.Equal(Old, File.ReadAllText(Path.Combine(Install, "version")));
        Assert.False(Directory.Exists(Path.Combine(work, "backup")));
    }

    [Theory(Skip = "Requires Linux filesystem semantics.", SkipUnless = nameof(Linux))]
    [InlineData("../outside")]
    [InlineData("data/configuration.json")]
    [InlineData("/absolute")]
    [InlineData("symlink")]
    [InlineData("duplicate")]
    public void RejectsUnsafeArchiveBeforeInstall(string name)
    {
        using (var stream = File.Create(Archive))
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest))
        using (var writer = new TarWriter(gzip))
        {
            var entry = new PaxTarEntry(name == "symlink" ? TarEntryType.SymbolicLink : TarEntryType.RegularFile,
                $"{Prefix}/{name}");

            if (name == "symlink")
            {
                entry.LinkName = "../outside";
            }

            writer.WriteEntry(entry);

            if (name == "duplicate")
            {
                writer.WriteEntry(entry);
            }
        }

        Assert.Throws<InvalidDataException>(() => LinuxPortablePackage.Extract(Archive, Staged, New, Asset(),
            TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(Root, "outside")));
    }

    [Fact(Skip = "Requires Linux filesystem semantics.", SkipUnless = nameof(Linux))]
    public void ChecksDigestAndVersionBeforeReplacement()
    {
        CreateArchive();
        var asset = Asset();
        var token = TestContext.Current.CancellationToken;
        Assert.Throws<InvalidDataException>(() => LinuxPortablePackage.Extract(Archive, Staged, New,
            asset with { Sha256 = new string('0', 64) }, token));
        Assert.Throws<InvalidDataException>(() => LinuxPortablePackage.Extract(Archive, Staged, Old, asset, token));
    }

    private PortableReleaseAsset Asset() => new(new Uri("https://example.invalid/"), new FileInfo(Archive).Length, Hash(Archive));

    private void CreateArchive(string? fixture = null)
    {
        string path = Path.Combine(Root, Prefix);
        CreatePackage(path, New, fixture);
        using var stream = File.Create(Archive);
        using var gzip = new GZipStream(stream, CompressionLevel.Fastest);
        TarFile.CreateFromDirectory(path, gzip, includeBaseDirectory: true);
    }

    private static void CreatePackage(string path, string version, string? fixture = null)
    {
        Directory.CreateDirectory(path);

        if (fixture is not null)
        {
            foreach (var file in Directory.GetFiles(fixture))
            {
                string name = Path.GetFileName(file);
                File.Copy(file, Path.Combine(path, name == "ScrcpySeamless.UpdateFixture" ? Desktop : name));
            }
        }

        string runtime = Directory.CreateDirectory(Path.Combine(path, "runtime")).FullName;
        Directory.CreateDirectory(Path.Combine(path, "ocr"));
        File.WriteAllText(Path.Combine(path, "version"), version);
        File.WriteAllText(Path.Combine(path, Desktop + ".dll"), "fixture");
        File.WriteAllText(Path.Combine(runtime, "scrcpy-server"), "fixture");

        foreach (string name in new[] { Desktop, "runtime/adb", "runtime/scrcpy", "ocr/tesseract" })
        {
            string file = Path.Combine(path, name);

            if (!File.Exists(file))
            {
                File.WriteAllText(file, "fixture");
            }

            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        string revision = new('a', 40);
        var build = new { Version = version, RuntimeIdentifier = "linux-x64", SourceSha = revision,
            TesseractSha256 = Hash(Path.Combine(path, "ocr/tesseract")) };
        File.WriteAllText(Path.Combine(path, "build-provenance.json"), JsonSerializer.Serialize(build));
        var files = Directory.GetFiles(runtime).ToDictionary(file => Path.GetFileName(file), Hash);
        File.WriteAllText(Path.Combine(runtime, "runtime-manifest.json"),
            JsonSerializer.Serialize(new { SourceSha = revision, Files = files }));
        string[] entries = Directory.GetFiles(path, "*", SearchOption.AllDirectories)
            .Select(file => $"{Hash(file)}  {Path.GetRelativePath(path, file)}").ToArray();
        File.WriteAllLines(Path.Combine(path, "SHA256SUMS"), entries);
    }

    private static string Hash(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    public void Dispose() => scratch.Delete(recursive: true);
}
