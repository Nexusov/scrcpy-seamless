using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ScrcpySeamless.Desktop.Presentation;

namespace ScrcpySeamless.Desktop.Views;

public partial class LaunchToolsView : UserControl
{
    public LaunchToolsView()
    {
        InitializeComponent();
        Apps.AddHandler(KeyDownEvent, ConfirmApp, RoutingStrategies.Tunnel);
    }

    private void ResizeModes(object? sender, SizeChangedEventArgs args)
    {
        if (sender is UniformGrid modes)
        {
            modes.Columns = args.NewSize.Width >= 46 * FontSize ? 4 : 2;
        }
    }

    private void OpenPicker(object? sender, EventArgs args)
    {
        if (DataContext is LaunchToolsViewModel tools)
        {
            tools.Query = "";

            if (!tools.HasApps)
            {
                tools.Load.Execute(null);
            }

            AppSearch.Focus();
        }
    }

    private void TapApp(object? sender, TappedEventArgs args)
    {
        if (args.Source is Control source && source.FindAncestorOfType<ListBoxItem>(true)?.DataContext is AppChoice app)
        {
            ChooseApp(app);
        }
    }

    private void ConfirmApp(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && sender is ListBox { SelectedItem: AppChoice app })
        {
            args.Handled = true;
            ChooseApp(app);
        }
    }

    private void ChooseApp(AppChoice app)
    {
        if (DataContext is LaunchToolsViewModel tools)
        {
            tools.Chosen = app;
            AppPicker.Flyout?.Hide();
        }
    }

    private void ChooseScreen(object? sender, RoutedEventArgs args)
    {
        if (DataContext is LaunchToolsViewModel tools)
        {
            tools.SelectScreen();
            AppPicker.Flyout?.Hide();
        }
    }
}
