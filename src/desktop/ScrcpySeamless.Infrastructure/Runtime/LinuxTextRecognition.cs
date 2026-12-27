using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScrcpySeamless.Infrastructure.Runtime;

/// <summary>Reads a clipboard PNG locally with the portable Linux OCR engine.</summary>
public static class LinuxTextRecognition
{
    private const int MaxFileBytes = 64 * 1024 * 1024;
    private const int MaxOutputBytes = 256 * 1024;
    private const string Catalog = "ScrcpySeamless.Infrastructure.portable-ocr-linux-x64.json";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(25);

    public static Task<string> ReadAsync(byte[] png, string locale, CancellationToken token) =>
        ReadAsync(AppContext.BaseDirectory, png, locale, token);

    internal static async Task<string> ReadAsync(string root, byte[] png, string locale, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidatePng(png);

        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException();
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Budget);
        var engine = await VerifyEngineAsync(root, locale, deadline.Token).ConfigureAwait(false);
        return await RecognizeAsync(engine, png, deadline.Token).ConfigureAwait(false);
    }

    private static void ValidatePng(ReadOnlySpan<byte> png)
    {
        // Tesseract also accepts a list of image paths on stdin. Only pass re-encoded PNGs.
        ReadOnlySpan<byte> header = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];

        if (png.Length is < 33 or > MaxFileBytes || !png.StartsWith(header))
        {
            throw new InvalidDataException("Expected a PNG image.");
        }

        uint width = BinaryPrimitives.ReadUInt32BigEndian(png[16..]);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(png[20..]);

        if (width == 0 || height == 0 || (ulong)width * height > 16_000_000)
        {
            throw new InvalidDataException("Invalid clipboard image dimensions.");
        }
    }

    internal static string Model(string locale) => locale switch
    {
        "cs" => "ces",
        "da" => "dan",
        "de" => "deu",
        "es" => "spa",
        "fr" => "fra",
        "ja" => "jpn",
        "ko" => "kor",
        "pl" => "pol",
        "pt-BR" => "por",
        "ru" => "rus",
        "sv" => "swe",
        "tr" => "tur",
        "uk" => "ukr",
        "zh-Hans" => "chi_sim",
        _ => "eng",
    };

    private static async Task<ProcessStartInfo> VerifyEngineAsync(string root, string locale, CancellationToken token)
    {
        string directory = Path.Combine(root, "ocr");
        string data = Path.Combine(directory, "tessdata");
        string executable = Path.Combine(directory, "tesseract");

        if (new DirectoryInfo(directory).LinkTarget is not null || new DirectoryInfo(data).LinkTarget is not null)
        {
            throw new InvalidDataException("Invalid OCR directory.");
        }

        using var manifest = OpenFile(Path.Combine(root, "build-provenance.json"), 16 * 1024);
        using var metadata = await JsonDocument.ParseAsync(manifest, cancellationToken: token).ConfigureAwait(false);
        string? expected = metadata.RootElement.GetProperty("TesseractSha256").GetString();
        await VerifyFileAsync(executable, expected, token).ConfigureAwait(false);
        using var source = typeof(LinuxTextRecognition).Assembly.GetManifestResourceStream(Catalog)!;
        using var catalog = JsonDocument.Parse(source);
        string model = Model(locale);
        string languages = model == "eng" ? model : model + "+eng";

        foreach (string language in languages.Split('+'))
        {
            string path = Path.Combine(data, language + ".traineddata");
            string? digest = catalog.RootElement.GetProperty("Languages").GetProperty(language).GetString();
            await VerifyFileAsync(path, digest, token).ConfigureAwait(false);
        }

        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "stdin", "stdout", "--tessdata-dir", data, "-l", languages, "--dpi", "300" },
        };
        start.Environment.Clear();
        start.Environment["LC_ALL"] = "C.UTF-8";
        start.Environment["OMP_THREAD_LIMIT"] = "1";
        return start;
    }

    private static FileStream OpenFile(string path, int limit)
    {
        var file = new FileInfo(path);

        if (!file.Exists || file.LinkTarget is not null || file.Length <= 0 || file.Length > limit)
        {
            throw new InvalidDataException("Invalid OCR package file.");
        }

        return file.OpenRead();
    }

    private static async Task VerifyFileAsync(string path, string? expected, CancellationToken token)
    {
        using var stream = OpenFile(path, MaxFileBytes);
        var actual = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);

        if (Convert.ToHexStringLower(actual) != expected)
        {
            throw new InvalidDataException("OCR package verification failed.");
        }
    }

    internal static async Task<string> RecognizeAsync(ProcessStartInfo start, byte[] png, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var child = Process.Start(start) ?? throw new IOException("OCR process did not start.");
        var output = ReadTextAsync(child.StandardOutput.BaseStream);
        var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var input = SendAsync(child.StandardInput.BaseStream, png);

        try
        {
            await child.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            try
            {
                child.Kill();
            }
            catch (Exception error) when ((error is InvalidOperationException or Win32Exception) && child.HasExited)
            {
                // The exact helper exited between cancellation and termination.
            }

            await child.WaitForExitAsync().ConfigureAwait(false);
        }

        try
        {
            await Task.WhenAll(input, output, errors).ConfigureAwait(false);
        }
        catch (IOException error) when (token.IsCancellationRequested)
        {
            // Stopping the helper can interrupt a pending write to its stdin.
            throw new OperationCanceledException("OCR cancelled.", error, token);
        }

        token.ThrowIfCancellationRequested();

        if (child.ExitCode != 0)
        {
            throw new IOException("OCR process did not complete successfully.");
        }

        return await output.ConfigureAwait(false);
    }

    private static async Task SendAsync(Stream input, byte[] png)
    {
        await using (input)
        {
            await input.WriteAsync(png).ConfigureAwait(false);
        }
    }

    private static async Task<string> ReadTextAsync(Stream output)
    {
        byte[] buffer = new byte[MaxOutputBytes + 1];
        int length = await output.ReadAtLeastAsync(buffer, buffer.Length, false).ConfigureAwait(false);

        if (length > MaxOutputBytes)
        {
            await output.CopyToAsync(Stream.Null).ConfigureAwait(false);
            throw new InvalidDataException("OCR output is too large.");
        }

        return new UTF8Encoding(false, true).GetString(buffer, 0, length).Trim();
    }
}
