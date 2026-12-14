using Avalonia.Controls;
using Avalonia.Input;

namespace ScrcpySeamless.Desktop.Views;

/// <summary>Shows explicit mirror controls and only observed process evidence.</summary>
public partial class DeviceSessionView : UserControl
{
    /// <summary>Loads the typed session view.</summary>
    public DeviceSessionView() => InitializeComponent();

    internal void FocusPrimary() => PrimaryAction.Focus(NavigationMethod.Tab);
}
