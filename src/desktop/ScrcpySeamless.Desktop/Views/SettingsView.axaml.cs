using Avalonia.Controls;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ScrcpySeamless.Desktop.Presentation;

namespace ScrcpySeamless.Desktop.Views;

/// <summary>Shows a searchable, categorized in-memory draft of generated settings.</summary>
public partial class SettingsView : UserControl
{
    private const double CompactCategoryWidth = 720;
    private const double FullHeaderHeight = 550;
    private const double NarrowHeaderAllowance = 100;
    private const double DefaultBodyFontSize = 13;
    private SettingsViewModel? observedViewModel;

    /// <summary>Loads the typed Settings preview.</summary>
    public SettingsView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) => BindResults();
        AttachedToVisualTree += (_, _) => BindResults();
        DetachedFromVisualTree += (_, _) => UnbindResults();
        SizeChanged += (_, _) => UpdateLayoutMode();
        this.FindControl<TextBox>("OptionSearch")!.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.FontSizeProperty)
            {
                UpdateLayoutMode();
            }
        };
    }

    /// <summary>Subscribes only while this view is mounted.</summary>
    private void BindResults()
    {
        UnbindResults();
        observedViewModel = DataContext as SettingsViewModel;

        if (observedViewModel is not null)
        {
            observedViewModel.ResultsChanged += OnResultsChanged;
            observedViewModel.PropertyChanged += OnSettingsPropertyChanged;

            UpdateLayoutMode();
        }
    }

    /// <summary>Releases the view-local result subscription.</summary>
    private void UnbindResults()
    {
        if (observedViewModel is null)
        {
            return;
        }

        observedViewModel.ResultsChanged -= OnResultsChanged;
        observedViewModel.PropertyChanged -= OnSettingsPropertyChanged;
        observedViewModel = null;
    }

    /// <summary>Reclaims the configuration toolbar space for the reference and update sections.</summary>
    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(SettingsViewModel.SelectedSection))
        {
            this.FindControl<Expander>("CompactSettingsMoreActions")!.IsExpanded = false;
            UpdateLayoutMode();
        }
    }

    /// <summary>Reveals the first changed result after the item layout catches up.</summary>
    private void OnResultsChanged(SettingsResultsChange change)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (observedViewModel is null)
            {
                return;
            }

            ScrollViewer scroll = this.FindControl<ScrollViewer>("OptionScroll")!;
            scroll.Offset = new Vector(scroll.Offset.X, 0);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Gives compact windows one bounded category selector above results.</summary>
    private void UpdateLayoutMode()
    {
        Grid columns = this.FindControl<Grid>("SettingsColumns")!;
        Grid navigation = this.FindControl<Grid>("CategoryNavigation")!;
        ComboBox picker = this.FindControl<ComboBox>("CompactCategoryPicker")!;
        Grid results = this.FindControl<Grid>("SettingsResults")!;
        bool compact = Bounds.Width < CompactCategoryWidth;
        // Reserve room for editing when scaled metrics or wrapped section buttons increase the header.
        double scale = this.FindControl<TextBox>("OptionSearch")!.FontSize / DefaultBodyFontSize;
        bool shortWindow = Bounds.Height < FullHeaderHeight * scale + (compact ? NarrowHeaderAllowance : 0);
        bool showToolbar = observedViewModel is { IsPersistent: true, IsMirroringSection: true };
        this.FindControl<Grid>("SettingsRoot")!.Classes.Set("compact", shortWindow);
        this.FindControl<Grid>("SettingsHeader")!.IsVisible = !shortWindow || observedViewModel?.IsPreview == true;
        this.FindControl<TextBlock>("SettingsEyebrow")!.IsVisible = !shortWindow;
        this.FindControl<TextBlock>("SettingsSubtitle")!.IsVisible = !shortWindow;
        this.FindControl<TextBlock>("SettingsShortcutHelp")!.IsVisible = !shortWindow;
        this.FindControl<Border>("SettingsStatusBlock")!.IsVisible = showToolbar && !shortWindow;
        this.FindControl<Border>("CompactSettingsToolbar")!.IsVisible = showToolbar && shortWindow;
        navigation.IsVisible = !compact;
        picker.IsVisible = compact;
        columns.ColumnDefinitions = compact ? new ColumnDefinitions("*") : new ColumnDefinitions("160,*");
        columns.RowDefinitions = compact ? new RowDefinitions("Auto,*") : new RowDefinitions("*");
        columns.ColumnSpacing = compact ? 0 : 12;
        columns.RowSpacing = compact ? 8 : 0;
        Grid.SetColumn(results, compact ? 0 : 1);
        Grid.SetRow(results, compact ? 1 : 0);
        results.RowSpacing = shortWindow ? 6 : 12;
    }
}
