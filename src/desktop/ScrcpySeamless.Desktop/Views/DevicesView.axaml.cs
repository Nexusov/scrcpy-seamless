using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using ScrcpySeamless.Desktop.Presentation;

namespace ScrcpySeamless.Desktop.Views;

/// <summary>Displays availability and session evidence from one presentation source.</summary>
public partial class DevicesView : UserControl
{
    /// <summary>Loads the typed Devices workspace.</summary>
    public DevicesView()
    {
        AvaloniaXamlLoader.Load(this);
        DetachedFromVisualTree += (_, _) =>
        {
            if (DataContext is DevicesViewModel { IsQrPairing: true } devices)
            {
                devices.CancelPair();
            }
        };
    }
}
