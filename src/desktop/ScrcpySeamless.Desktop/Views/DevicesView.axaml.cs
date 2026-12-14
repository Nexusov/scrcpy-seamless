using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using ScrcpySeamless.Desktop.Presentation;

namespace ScrcpySeamless.Desktop.Views;

/// <summary>Displays availability and session evidence from one presentation source.</summary>
public partial class DevicesView : UserControl
{
    /// <summary>Loads the typed Devices workspace.</summary>
    public DevicesView()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) =>
        {
            if (DataContext is DevicesViewModel { IsQrPairing: true } devices)
            {
                devices.CancelPair();
            }
        };
    }

    private void ChooseRoute(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsFocused: true } route)
        {
            return;
        }

        // The command can collapse the chooser. Keep keyboard navigation on the next action.
        Dispatcher.UIThread.Post(() =>
        {
            if (!route.IsEffectivelyVisible && SessionPanel.IsEffectivelyVisible)
            {
                SessionPanel.GetVisualDescendants().OfType<DeviceSessionView>().FirstOrDefault()
                    ?.FocusPrimary();
            }
        }, DispatcherPriority.Loaded);
    }

    private void ResizeHeader(object? sender, SizeChangedEventArgs args)
    {
        if (sender is Grid header)
        {
            header.Classes.Set("compact", args.NewSize.Width < 42 * FontSize);
        }
    }

    private void ResizeActions(object? sender, SizeChangedEventArgs args)
    {
        if (sender is UniformGrid actions)
        {
            actions.Columns = args.NewSize.Width >= 45 * FontSize ? 3 : 1;
        }
    }

    private async void SendImage(object? sender, RoutedEventArgs args) => await UseImageAsync(false);
    private async void ReadText(object? sender, RoutedEventArgs args) => await UseImageAsync(true);

    private async Task UseImageAsync(bool recognize)
    {
        if (DataContext is not DevicesViewModel { LaunchTools: { } tools } ||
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
