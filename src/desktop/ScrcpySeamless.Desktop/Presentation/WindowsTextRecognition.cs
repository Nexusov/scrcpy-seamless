#if WINDOWS
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ScrcpySeamless.Desktop.Presentation;

internal static class WindowsTextRecognition
{
    public static async Task<string> ReadAsync(byte[] png, CancellationToken token)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ||
            OcrEngine.TryCreateFromUserProfileLanguages() is not { } engine)
        {
            return "";
        }

        using var source = new MemoryStream(png, false);
        using var input = source.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(input).AsTask(token);

        if (decoder.PixelWidth > OcrEngine.MaxImageDimension || decoder.PixelHeight > OcrEngine.MaxImageDimension)
        {
            return "";
        }

        using var image = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(token);
        var result = await engine.RecognizeAsync(image).AsTask(token);
        return string.Join(Environment.NewLine, result.Lines.Select(line => line.Text));
    }
}
#endif
