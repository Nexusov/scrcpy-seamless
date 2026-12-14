using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace ScrcpySeamless.Desktop.Views;

/// <summary>Shows explicit mirror controls and only observed process evidence.</summary>
public partial class DeviceSessionView : UserControl
{
    /// <summary>Loads the typed session view.</summary>
    public DeviceSessionView() => AvaloniaXamlLoader.Load(this);

    private void ResizeHero(object? sender, SizeChangedEventArgs args)
    {
        if (sender is Grid hero)
        {
            hero.Classes.Set("wide", args.NewSize.Width >= 44 * FontSize);
        }
    }
}
