using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ScrcpySeamless.Desktop.Presentation;

namespace ScrcpySeamless.Desktop.Views;

public partial class SidebarLanguagePicker : Window
{
    private bool downloading;

    public SidebarLanguagePicker()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            ((LanguageSettingsViewModel)DataContext!).RefreshRows();
            Filter();
            Search.Focus();
            Dispatcher.UIThread.Post(() => Matches.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Classes.Contains("active"))?.BringIntoView(), DispatcherPriority.Loaded);
        };
        Closing += (_, _) =>
        {
            if (downloading && DataContext is LanguageSettingsViewModel { Busy: true } languages)
            {
                languages.CancelCommand.Execute(null);
            }
        };
        AddHandler(KeyDownEvent, OnPickerKey, RoutingStrategies.Tunnel);
    }

    private void DismissPicker(object? sender, RoutedEventArgs args) => Close();

    private void OnBackdropPressed(object? sender, PointerPressedEventArgs args)
    {
        args.Handled = true;
        Close();
    }

    private void OnPickerKey(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            Close();
            return;
        }

        if (Search.IsFocused && args.Key == Key.Down &&
            Matches.ContainerFromIndex(0) is ContentPresenter { Child: Button first })
        {
            args.Handled = first.Focus(NavigationMethod.Directional);
        }
    }

    private void OnFilter(object? sender, TextChangedEventArgs args) => Filter();

    private void Filter()
    {
        if (DataContext is not LanguageSettingsViewModel languages)
        {
            return;
        }

        string query = Search.Text?.Trim() ?? string.Empty;
        var rows = languages.Rows.Where(row =>
            row.Pack.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Pack.Locale.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Matches.ItemsSource = rows;
        Results.ScrollToHome();
        Empty.IsVisible = rows.Length == 0;
    }

    private async void OnChooseLanguage(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not LanguageSettingsViewModel { Busy: false, Confirming: false } languages ||
            sender is not Button { DataContext: LanguageRow row })
        {
            return;
        }

        languages.Selected = row.Pack;

        if (!languages.CanUse)
        {
            Close();
            return;
        }

        downloading = true;
        await languages.UseAsync();
        downloading = false;

        if (IsVisible && languages.ActivePack == row.Pack && !languages.HasStatus)
        {
            Close();
        }
    }
}
