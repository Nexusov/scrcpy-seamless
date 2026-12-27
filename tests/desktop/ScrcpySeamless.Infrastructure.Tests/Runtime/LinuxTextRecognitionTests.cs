using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using ScrcpySeamless.Infrastructure.Runtime;
using Xunit;

namespace ScrcpySeamless.Infrastructure.Tests.Runtime;

public sealed class LinuxTextRecognitionTests
{
    // Monochrome 490x130 synthetic PNG reading "HELLO 123". No system clipboard access.
    private static byte[] Sample() => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAeoAAACCAQMAAACzcxn6AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAGUExURQAA" +
        "AP///6XZn90AAAAJcEhZcwAADsMAAA7DAcdvqGQAAAH9SURBVGje7dZRjoQgDADQGj785AjuTTwaHI3sSTgCn3wY2baAOhtX" +
        "qfO1GUxmgg5Py1igkN45HHTeeeedd955551/Eg+mia/YctMCeBw7rDDkRtT4UUTmO+4mvOA1PxwgPz5o6m2w3yjgHmDaOLVj" +
        "DaeJWyhPw9MVQFM4Ao6nKvfUaaFb+TqaFo4PLMEij3QrBzA38/1NWOaDjEcYLQe78rDDgLcp/+Up50iP3ETmC3G1QLKzbecB" +
        "EM7c0MmP2Mkap5u5x3MO1hPX2AmMF3BVODzjmDN25wmSTwJO4+SxMp8SbPkk5F+6dKK7NPOpNMBv3LVzGjeNPw07F7z3jY8l" +
        "hymQ86TFg5NWnfEp84ESyMh5yeGBEii1cww07DyonIgPOSWhV4+5G98K3jIX/POvHDMX+fSQrywF8/31xeWVQzBlXnlet8L4" +
        "kAfu/ZjnjImqmW8Tlr+dkvK6XPCpHd/ioKV85O0plR0WrzsJ3xbqzGfqJuHDgS/02sEIXty2SdFp5KVKxnGLrDzQjzD7C04T" +
        "x+Aejr1oCkXQLq9tnusS3CKnqynzi+/lAXLPHKCd78VJ5Q6uyoNffC+NKve3xcmRHwszV7hp564OtfJ4W9cdeaixVr7cVpVH" +
        "vpXElafzmvav47CblwuzhF8enXf+afz7Pwffeeedd955552f8x8j0EhS+cH4IQAAAABJRU5ErkJggg==");

    [Fact]
    public void OnlyKnownModelsCanEnterTheCommandLine()
    {
        string[] locales = ["en", "cs", "da", "de", "es", "fr", "ja", "ko", "pl", "pt-BR", "ru", "sv", "tr", "uk", "zh-Hans"];
        using var source = typeof(LinuxTextRecognition).Assembly.GetManifestResourceStream(
            "ScrcpySeamless.Infrastructure.portable-ocr-linux-x64.json");
        Assert.NotNull(source);
        using var catalog = JsonDocument.Parse(source);
        var models = catalog.RootElement.GetProperty("Languages").EnumerateObject().Select(pair => pair.Name);
        Assert.Equal(models.Order(StringComparer.Ordinal), locales.Select(LinuxTextRecognition.Model).Order(StringComparer.Ordinal));
        Assert.Equal("rus", LinuxTextRecognition.Model("ru"));
        Assert.Equal("eng", LinuxTextRecognition.Model("../path+--help"));
    }

    [Fact]
    public async Task RejectsAFileListAndOversizedPngBeforeOpeningTheEngine()
    {
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            LinuxTextRecognition.ReadAsync("not an image.png\n"u8.ToArray(), "en", token));
        var png = Sample();
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16), uint.MaxValue);
        await Assert.ThrowsAsync<InvalidDataException>(() => LinuxTextRecognition.ReadAsync(png, "en", token));
    }

    [Fact]
    public async Task PackagedEngineReadsThePngWithEnglishAndAnAdditionalModel()
    {
        string? runtime = Environment.GetEnvironmentVariable("SCRCPY_TEST_PRODUCTION_RUNTIME");
        Assert.SkipUnless(OperatingSystem.IsLinux() && runtime is not null,
            "Set SCRCPY_TEST_PRODUCTION_RUNTIME to the staged Linux runtime directory.");
        var root = Directory.GetParent(runtime)!.FullName;

        foreach (var language in new[] { "en", "ru" })
        {
            string result = await LinuxTextRecognition.ReadAsync(root, Sample(), language, TestContext.Current.CancellationToken);
            Assert.Equal("HELLO 123", result);
        }
    }

    [Fact]
    public async Task UnverifiedFilesPreventLaunch()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux package layout");
        var root = Directory.CreateTempSubdirectory("OCR integrity ");
        try
        {
            var directory = root.CreateSubdirectory("ocr");
            string engine = Path.Combine(directory.FullName, "tesseract");
            File.WriteAllText(engine, "synthetic");
            string manifest = Path.Combine(root.FullName, "build-provenance.json");
            File.WriteAllText(manifest, """{"TesseractSha256":"wrong"}""");
            Task<string> Read() => LinuxTextRecognition.ReadAsync(root.FullName, Sample(), "en", TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<InvalidDataException>(Read);
            var digest = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(engine));
            File.WriteAllText(manifest, JsonSerializer.Serialize(new { TesseractSha256 = Convert.ToHexStringLower(digest) }));
            var data = directory.CreateSubdirectory("tessdata");
            File.WriteAllText(Path.Combine(data.FullName, "eng.traineddata"), "corrupt");
            await Assert.ThrowsAsync<InvalidDataException>(Read);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task RejectsOversizedAndFailedOutputEvenIfTextWasReturned()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux pipe fixture");
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<InvalidDataException>(() => LinuxTextRecognition.RecognizeAsync(
            Command("cat >/dev/null; head -c 1048576 /dev/zero"), Sample(), token));
        await Assert.ThrowsAsync<IOException>(() => LinuxTextRecognition.RecognizeAsync(
            Command("cat >/dev/null; echo partial; exit 1"), Sample(), token));
    }

    [Fact]
    public async Task CancellationSettlesBlockedHelperAndPipesBeforeReturning()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux pipe fixture");
        var root = Directory.CreateTempSubdirectory("OCR cancellation ");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            using var watcher = new FileSystemWatcher(root.FullName, "started");
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Renamed += (_, _) => started.TrySetResult();
            watcher.EnableRaisingEvents = true;
            var command = Command("echo $$ >starting && mv starting started && exec sleep infinity");
            command.WorkingDirectory = root.FullName;
            Task<string> work = LinuxTextRecognition.RecognizeAsync(command, new byte[1_000_000], deadline.Token);
            await started.Task.WaitAsync(deadline.Token);
            int pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(root.FullName, "started"), deadline.Token));
            using var process = Process.GetProcessById(pid);
            await deadline.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
            Assert.True(process.HasExited);
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static ProcessStartInfo Command(string command) => new("/bin/sh")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardInput = true,
        RedirectStandardError = true,
        ArgumentList = { "-c", command },
    };
}
