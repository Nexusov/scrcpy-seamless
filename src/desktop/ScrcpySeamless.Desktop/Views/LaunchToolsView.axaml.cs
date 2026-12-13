using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using ScrcpySeamless.Desktop.Presentation;

namespace ScrcpySeamless.Desktop.Views;

public partial class LaunchToolsView : UserControl
{
    public LaunchToolsView() => InitializeComponent();

    private async void SendImage(object? sender, RoutedEventArgs args) => await UseImageAsync(false);
    private async void ReadText(object? sender, RoutedEventArgs args) => await UseImageAsync(true);

    private async Task UseImageAsync(bool recognize)
    {
        if (DataContext is not LaunchToolsViewModel tools ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        Recognized.IsVisible = false;
        Recognized.Text = "";
        await tools.UseImageAsync(recognize, async () =>
        {
            using var image = await clipboard.TryGetBitmapAsync();

            if (image is null || (long) image.PixelSize.Width * image.PixelSize.Height > 16_000_000)
            {
                return null;
            }

            using var stream = new MemoryStream();
            image.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            return stream.ToArray();
        }, result =>
        {
            Recognized.Text = result;
            Recognized.IsVisible = true;
        });
    }
}
