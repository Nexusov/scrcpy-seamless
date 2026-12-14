using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using ScrcpySeamless.Core.Options;
using ScrcpySeamless.Desktop;
using ScrcpySeamless.Desktop.Presentation;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Avalonia.Input;
using System.Text.Json;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(ScrcpySeamless.Desktop.Tests.TestApplicationBuilder))]

namespace ScrcpySeamless.Desktop.Tests;

/// <summary>Builds the real application against the in-memory platform.</summary>
public static class TestApplicationBuilder
{
    /// <summary>Configures the application without a visible operating-system window.</summary>
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}

/// <summary>Checks that the product shell and typed views load under Avalonia.Headless.</summary>
public sealed class FoundationTests
{
    [AvaloniaFact]
    public void StartupAndMainWindowUseTheSameApplicationIcon()
    {
        var startup = new Window();
        var main = new MainWindow();

        try
        {
            startup.Show();
            main.Show();
            Assert.NotNull(main.Icon);
            Assert.Same(main.Icon, startup.Icon);
        }
        finally
        {
            main.Close();
            startup.Close();
        }
    }

    [Fact]
    public void SyncOnCopyStartsCheckedAndResetRestoresInheritance()
    {
        var draft = new InMemoryOptionDraft();
        var option = GeneratedOptionCatalog.All.Single(item => item.Id == "clipboard-sync-on-copy");
        var row = new OptionRowViewModel(option, draft, new PresentationText(), () => { });
        Assert.True(row.BooleanValue);
        Assert.False(row.HasOverride);
        row.BooleanValue = false;
        row.LoadValue();
        Assert.False(row.BooleanValue);
        Assert.True(row.HasOverride);
        row.ResetCommand.Execute(null);
        Assert.True(row.BooleanValue);
        Assert.False(row.HasOverride);
    }

    [AvaloniaFact]
    public void CompactNavigationWidensTheCurrentSettingsPageAndKeepsItsSearch()
    {
        var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.Dark, null, true), _ => { });
        var window = new MainWindow(shell) { Width = 800, Height = 500 };
        window.Show();
        window.UpdateLayout();

        var workspace = window.FindControl<ContentControl>("WorkspaceContent")!;
        var settings = Assert.Single(workspace.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
        var sidebar = window.FindControl<Border>("SidebarPanel")!;
        var toggle = window.FindControl<Button>("ToggleSidebarButton")!;
        var search = settings.FindControl<TextBox>("OptionSearch")!;
        search.Text = "buffer";
        double expandedWidth = sidebar.Bounds.Width;

        toggle.Command!.Execute(null);
        window.UpdateLayout();

        Assert.True(sidebar.Bounds.Width < expandedWidth);
        Assert.Same(settings, Assert.Single(workspace.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>()));
        Assert.Equal("buffer", search.Text);
        Assert.Equal(shell.SettingsLabel, Avalonia.Automation.AutomationProperties.GetName(window.FindControl<Button>("SettingsNavigation")!));
        Assert.True(window.FindControl<Button>("DevicesNavigation")!.IsEnabled);

        toggle.Command.Execute(null);
        window.UpdateLayout();
        Assert.Equal(expandedWidth, sidebar.Bounds.Width);
        window.Close();
    }

    /// <summary>Keeps the complete product name inside the sidebar at normal and enlarged metrics.</summary>
    [AvaloniaFact]
    public void SidebarBrandRemainsFullyLaidOutAtReferenceMetrics()
    {
        var application = Assert.IsType<App>(Application.Current);

        try
        {
            foreach (double metricScale in new[] { 1d, 1.5d })
            {
                application.ApplyMetricScale(metricScale);
                var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, null, true), _ => { });
                var window = new MainWindow(shell) { Width = 900, Height = 620 };
                window.Show();
                window.UpdateLayout();

                var brand = Assert.IsType<TextBlock>(window.FindControl<TextBlock>("SidebarBrand"));
                var sidebar = Assert.IsType<Border>(window.FindControl<Border>("SidebarPanel"));
                Point? brandPosition = brand.TranslatePoint(new Point(0, 0), sidebar);

                Assert.Equal(shell.ProductName, brand.Text);
                Assert.NotNull(brandPosition);
                Assert.True(brandPosition.Value.X + brand.Bounds.Width <= sidebar.Bounds.Width,
                    $"Brand extends past the sidebar at {metricScale}x metrics");

                if (metricScale > 1)
                {
                    Assert.True(brand.Bounds.Height > brand.FontSize * 1.5,
                        $"Enlarged brand stayed on one clipped line: {brand.Bounds}");
                }

                window.Close();
            }
        }
        finally
        {
            application.ApplyMetricScale(1);
        }
    }

    /// <summary>Measures the actual bounded Settings viewport and reaches the final option at laptop sizes.</summary>
    [AvaloniaFact]
    public void SettingsControlsRemainReachableAtReferenceSizes()
    {
        foreach ((double width, double height) in new[] { (800d, 500d), (900d, 620d), (1080d, 720d), (1440d, 900d) })
        {
            var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, null, true), _ => { });
            var window = new MainWindow(shell) { Width = width, Height = height };
            window.Show();
            window.UpdateLayout();
            var settings = Assert.Single(window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
            var options = settings.FindControl<ScrollViewer>("OptionScroll")!;
            var picker = settings.FindControl<ComboBox>("CompactCategoryPicker")!;
            var categories = settings.FindControl<ListBox>("CategoryList")!;
            var reset = settings.FindControl<Button>("ResetDraftButton")!;
            Assert.True(options.Viewport.Height > 0, $"No option viewport at {width}x{height}");
            Assert.True(options.Extent.Height > options.Viewport.Height, $"Options do not scroll at {width}x{height}");
            Assert.True(reset.Bounds.Right <= settings.Bounds.Width, $"Reset clipped at {width}x{height}");
            Assert.True(picker.IsVisible || categories.Bounds.Height <= settings.Bounds.Height,
                $"Category navigation unbounded at {width}x{height}");
            var firstOption = window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.OptionRowView>().First();
            var editor = firstOption.FindControl<StackPanel>("OptionControls")!;
            Assert.True(Grid.GetRow(editor) == (width == 800 ? 1 : 0),
                $"Unexpected editor flow at {width}x{height}: row {Grid.GetRow(editor)}, card {firstOption.Bounds}");
            options.Offset = new Vector(0, options.Extent.Height);
            window.UpdateLayout();
            Assert.True(options.Offset.Y > 0, $"Last option is unreachable at {width}x{height}");
            var lastRow = window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.OptionRowView>().Last();
            Point? lastPosition = lastRow.TranslatePoint(new Point(0, 0), options);
            Assert.NotNull(lastPosition);
            Assert.True(lastPosition.Value.Y + lastRow.Bounds.Height <= options.Viewport.Height + 2,
                $"Final option remains clipped at {width}x{height}");
            window.Close();
        }
    }

    /// <summary>Uses the full width below a compact category picker without losing draft or search focus.</summary>
    [AvaloniaFact]
    public void CompactCategoryResultsSpanAvailableWidth()
    {
        App application = Assert.IsType<App>(Application.Current);
        application.ApplyMetricScale(1.5);
        object? selectedFontSize = application.Resources["BodyFontSize"];

        try
        {
            ShellViewModel shell = DesktopComposition.Create(
                new DesktopLaunchOptions(true, AppTheme.Light, null, true), _ => { });
            MainWindow window = new(shell) { Width = 900, Height = 620 };
            window.Show();
            window.UpdateLayout();
            ScrcpySeamless.Desktop.Views.SettingsView settings = Assert.Single(
                window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
            Grid columns = settings.FindControl<Grid>("SettingsColumns")!;
            Grid results = settings.FindControl<Grid>("SettingsResults")!;
            ComboBox picker = settings.FindControl<ComboBox>("CompactCategoryPicker")!;
            TextBox search = settings.FindControl<TextBox>("OptionSearch")!;
            ScrollViewer options = settings.FindControl<ScrollViewer>("OptionScroll")!;

            Assert.True(picker.IsVisible);
            Assert.Equal(0, Grid.GetRow(picker));
            Assert.Equal(1, Grid.GetRow(results));
            Assert.Equal(0, Grid.GetColumn(results));
            Assert.InRange(Math.Abs(results.Bounds.Width - columns.Bounds.Width), 0, 1);
            Assert.InRange(Math.Abs(search.Bounds.Width - results.Bounds.Width), 0, 1);
            Assert.True(options.Extent.Height > options.Viewport.Height);
            options.Offset = new Vector(0, 200);
            window.UpdateLayout();
            Assert.True(options.Offset.Y > 0);

            OptionRowViewModel row = Assert.Single(shell.Settings.VisibleRows,
                option => option.Id == "audio-output-buffer");
            row.TextValue = "900";
            picker.SelectedItem = shell.Settings.Categories[0];
            search.Focus();
            search.Text = "audio-output-buffer";
            window.UpdateLayout();
            Assert.True(search.IsFocused);
            Assert.Equal("900", shell.Settings.DraftValues[row.Id].GetString());
            Assert.Equal(selectedFontSize, application.Resources["BodyFontSize"]);
            window.Close();
        }
        finally
        {
            application.ApplyMetricScale(1);
        }
    }

    /// <summary>Uses the same preview metric tokens to validate enlarged controls at a small client size.</summary>
    [AvaloniaFact]
    public void EnlargedMetricsKeepNavigationAndSettingsReachable()
    {
        var application = Assert.IsType<App>(Application.Current);
        application.ApplyMetricScale(1.5);

        try
        {
            var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, null, true), _ => { });
            var window = new MainWindow(shell) { Width = 800, Height = 500 };
            window.Show();
            window.UpdateLayout();
            var settings = Assert.Single(window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
            var scroll = settings.FindControl<ScrollViewer>("OptionScroll")!;
            var reset = settings.FindControl<Button>("ResetDraftButton")!;
            var picker = settings.FindControl<ComboBox>("CompactCategoryPicker")!;
            var theme = Assert.IsType<Button>(window.FindControl<Button>("ToggleThemeButton"));
            var option = window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.OptionRowView>().First();
            var editor = option.FindControl<StackPanel>("OptionControls")!;
            Assert.True(picker.IsVisible);
            Assert.Equal(1, Grid.GetRow(editor));
            Assert.True(reset.Bounds.Right <= settings.Bounds.Width);
            Assert.True(scroll.Viewport.Height > 0,
                $"Window={window.Bounds} Settings={settings.Bounds} Scroll={scroll.Bounds} Viewport={scroll.Viewport} Reset={reset.Bounds}");
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.True(theme.Bounds.Height > 0);
            Assert.True(theme.Focus(NavigationMethod.Tab));
            Assert.Contains(window.GetVisualDescendants().OfType<ScrollViewer>(),
                viewer => viewer.Extent.Height > viewer.Viewport.Height);

            shell.Devices.SelectScenario("reconnect");
            Assert.Single(shell.Devices.Cards).DetailsExpanded = true;
            shell.ShowDevicesCommand.Execute(null);
            window.UpdateLayout();
            var devices = Assert.Single(window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.DevicesView>());
            var deviceScroll = Assert.Single(devices.GetVisualDescendants().OfType<ScrollViewer>());
            var details = Assert.Single(devices.GetVisualDescendants().OfType<Expander>());
            var finalMetric = details.GetVisualDescendants().OfType<TextBlock>().Last();
            finalMetric.BringIntoView();
            window.UpdateLayout();
            Point? metricPosition = finalMetric.TranslatePoint(new Point(0, 0), deviceScroll);
            Assert.NotNull(metricPosition);
            Assert.True(metricPosition.Value.Y + finalMetric.Bounds.Height <= deviceScroll.Viewport.Height + 2);
            window.Close();
        }
        finally
        {
            application.ApplyMetricScale(1);
        }
    }

    /// <summary>Wraps the preview title before the Reset action at the minimum supported size.</summary>
    [AvaloniaFact]
    public void MinimumPreviewSettingsHeaderKeepsTitleAndResetDistinctAtEnlargedMetrics()
    {
        App application = Assert.IsType<App>(Application.Current);
        application.ApplyMetricScale(1.5);
        ShellViewModel shell = DesktopComposition.Create(
            new DesktopLaunchOptions(true, AppTheme.Light, null, true), _ => { });
        MainWindow window = new(shell) { Width = 660, Height = 460 };

        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.True(shell.IsSidebarCompact);
            shell.ToggleSidebarCommand.Execute(null);
            window.UpdateLayout();
            Assert.True(shell.IsSidebarExpanded);
            ScrcpySeamless.Desktop.Views.SettingsView settings = Assert.Single(
                window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
            TextBlock title = Assert.Single(settings.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == shell.Settings.Title);
            Button reset = settings.FindControl<Button>("ResetDraftButton")!;
            Point? titlePosition = title.TranslatePoint(new Point(0, 0), settings);
            Point? resetPosition = reset.TranslatePoint(new Point(0, 0), settings);

            Assert.NotNull(titlePosition);
            Assert.NotNull(resetPosition);
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, title.TextWrapping);
            Assert.True(title.Bounds.Height > title.FontSize * 1.5,
                $"Title did not wrap at minimum size: title={title.Bounds}, font={title.FontSize}");
            Assert.True(titlePosition.Value.X + title.Bounds.Width <= resetPosition.Value.X,
                $"Preview title overlaps Reset: title={title.Bounds}, reset={reset.Bounds}");
        }
        finally
        {
            window.Close();
            application.ApplyMetricScale(1);
        }
    }

    /// <summary>Enlarged Settings exposes editing, validation, reset, and help through its scroll viewport.</summary>
    [AvaloniaFact]
    public void EnlargedSettingsOptionControlsRemainReachableByScrolling()
    {
        var application = Assert.IsType<App>(Application.Current);
        application.ApplyMetricScale(1.5);

        try
        {
            var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.Dark, null, true), _ => { });
            shell.Settings.SearchText = "audio-output-buffer";
            var row = Assert.Single(shell.Settings.VisibleRows);
            row.TextValue = "1001";
            var window = new MainWindow(shell) { Width = 900, Height = 620 };
            window.Show();
            window.UpdateLayout();

            var settings = Assert.Single(window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
            var scroll = settings.FindControl<ScrollViewer>("OptionScroll")!;
            var option = Assert.Single(window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.OptionRowView>());
            var editor = option.FindControl<TextBox>("OptionEditor")!;
            var validation = Assert.Single(option.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == row.ValidationMessage);
            Assert.Equal($"{row.AutomationId}.validation",
                Avalonia.Automation.AutomationProperties.GetAutomationId(validation));
            Assert.Equal(row.ValidationMessage,
                Avalonia.Automation.AutomationProperties.GetName(validation));
            var reset = Assert.Single(option.GetVisualDescendants().OfType<Button>(),
                button => button.Content?.ToString() == row.ResetLabel);
            var help = Assert.Single(option.GetVisualDescendants().OfType<Expander>());
            help.IsExpanded = true;
            window.UpdateLayout();
            var helpHeader = Assert.Single(help.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == row.HelpLabel);
            var helpDescription = Assert.Single(help.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == row.Description);
            var helpDefault = Assert.Single(help.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == row.DefaultLabel);

            Assert.True(scroll.Viewport.Height > 0);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);

            foreach (Control control in new Control[] { editor, validation, reset, helpHeader, helpDescription, helpDefault })
            {
                control.BringIntoView();
                window.UpdateLayout();
                Point? position = control.TranslatePoint(new Point(0, 0), scroll);

                Assert.NotNull(position);
                Assert.InRange(position.Value.Y, -2, scroll.Viewport.Height);
                Assert.True(position.Value.Y + control.Bounds.Height <= scroll.Viewport.Height + 2,
                    $"{control.GetType().Name} remains below the enlarged option viewport: " +
                    $"text={(control as TextBlock)?.Text}, position={position}, control={control.Bounds}, " +
                    $"viewport={scroll.Viewport}, offset={scroll.Offset}, extent={scroll.Extent}");
            }

            Assert.True(editor.Focus());
            Assert.True(editor.IsFocused);
            window.Close();
        }
        finally
        {
            application.ApplyMetricScale(1);
        }
    }

    /// <summary>Only result changes reset the real option scroller; drafts and search focus survive.</summary>
    [AvaloniaFact]
    public async Task SettingsResultsResetOnlyForCategoryAndSearch()
    {
        MainWindow? changingWindow = null;
        var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, null, true),
            theme => changingWindow!.RequestedThemeVariant = App.ResolveTheme(theme));
        var window = changingWindow = new MainWindow(shell) { Width = 1080, Height = 720 };
        window.Show();
        window.UpdateLayout();
        var settings = Assert.Single(window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
        var options = settings.FindControl<ScrollViewer>("OptionScroll")!;
        var search = settings.FindControl<TextBox>("OptionSearch")!;
        var audio = Assert.Single(shell.Settings.Categories, category => category.Id == "Audio");
        options.Offset = new Vector(0, 300);
        window.UpdateLayout();
        Assert.True(options.Offset.Y > 0);
        shell.Settings.SelectedCategory = audio;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        window.UpdateLayout();
        Assert.Equal(0, options.Offset.Y);

        shell.Settings.SelectedCategory = shell.Settings.Categories[0];
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        window.UpdateLayout();
        options.Offset = new Vector(0, 250);
        window.UpdateLayout();
        var row = Assert.Single(shell.Settings.VisibleRows, option => option.Id == "audio-output-buffer");
        row.TextValue = "1001";
        window.UpdateLayout();
        Assert.True(options.Offset.Y > 0);
        Assert.Contains("0–1000 ms", row.ValidationMessage);
        shell.SelectedTheme = Assert.Single(shell.Themes, choice => choice.Theme == AppTheme.Dark);
        window.UpdateLayout();
        Assert.True(options.Offset.Y > 0);
        window.Width = 1100;
        window.UpdateLayout();
        Assert.True(options.Offset.Y > 0);

        search.Focus();
        search.Text = "audio-output-buffer";
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        window.UpdateLayout();
        Assert.True(search.IsFocused);
        Assert.Equal(0, options.Offset.Y);
        Assert.Equal("1001", shell.Settings.DraftValues[row.Id].GetString());
        window.Close();
    }

    /// <summary>Expanded diagnostics keep unknown channel evidence and long copy inside the card.</summary>
    [AvaloniaFact]
    public void DeviceDetailsAndLongContentRemainHonestAndReachable()
    {
        var text = new PresentationText(new Dictionary<string, string>
        {
            ["devices.preview.name"] = string.Concat(Enumerable.Repeat("Long Android device name ", 12)),
            ["devices.hint.failure"] = string.Concat(Enumerable.Repeat("Connection details remain readable. ", 16)),
        });
        var devices = new DevicesViewModel(StaticDevicePresentationSource.Preview(text), text);
        var settings = new SettingsViewModel(text, new InMemoryOptionDraft());
        var shell = new ShellViewModel(devices, settings, text, true, AppTheme.System, _ => { });
        devices.SelectScenario("reconnect");
        var card = Assert.Single(devices.Cards);
        Assert.Equal("Unverified", card.Audio);
        Assert.Equal("Recovering", card.Streaming);
        card.DetailsExpanded = true;
        var window = new MainWindow(shell) { Width = 800, Height = 500 };
        window.Show();
        window.UpdateLayout();
        var details = Assert.Single(window.GetVisualDescendants().OfType<Expander>(),
            expander => expander.Header?.ToString() == card.DetailsLabel);
        Assert.True(details.IsExpanded);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Unverified");

        devices.SelectScenario("failure");
        window.UpdateLayout();
        var longHint = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
            block => block.IsVisible &&
                block.Text?.StartsWith("Connection details remain readable.", StringComparison.Ordinal) == true);
        Assert.Equal(Avalonia.Media.TextWrapping.Wrap, longHint.TextWrapping);
        Assert.True(longHint.Bounds.Width <= window.Bounds.Width);
        window.Close();
    }

    /// <summary>The displayed Settings gesture is the binding that focuses its local search.</summary>
    [AvaloniaFact]
    public void ShortcutHelpMatchesImplementedLocalBinding()
    {
        var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, null, true), _ => { });
        var window = new MainWindow(shell);
        window.Show();
        var settings = Assert.Single(window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
        var binding = Assert.Single(window.KeyBindings);
        Assert.Equal(SettingsShortcuts.FocusSearch, binding.Gesture);
        Assert.Contains(SettingsShortcuts.FocusSearch.ToString(), shell.Settings.ShortcutHelp);
        foreach (Button start in new[] { settings.FindControl<Button>("ResetDraftButton")!, window.FindControl<Button>("SettingsNavigation")! })
        {
            start.Focus();
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(settings.FindControl<TextBox>("OptionSearch")!.IsFocused);
        }
        window.Close();
    }

    /// <summary>Escape dismisses a close failure without closing the owner or hiding enlarged text.</summary>
    [AvaloniaFact]
    public async Task EnlargedCloseFailureDialogIsReadableAndSafelyDismissed()
    {
        App application = Assert.IsType<App>(Application.Current);
        application.ApplyMetricScale(1.5);
        ShellViewModel shell = DesktopComposition.Create(
            new DesktopLaunchOptions(true, AppTheme.System, null, true), _ => { });
        DialogProbeWindow window = new(shell) { Width = 660, Height = 460 };

        try
        {
            window.Show();
            Task pendingDialog = window.ShowCloseFailureForTest();
            Window dialog = Assert.Single(window.OwnedWindows);
            dialog.UpdateLayout();
            TextBlock message = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>());

            Assert.True(message.Bounds.Bottom <= dialog.Bounds.Height,
                $"Close failure text clipped: message={message.Bounds}, dialog={dialog.Bounds}");
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.True(pendingDialog.IsCompleted);
            Assert.True(window.IsVisible);
        }
        finally
        {
            window.Close();
            application.ApplyMetricScale(1);
        }
    }

    /// <summary>Keeps all three dirty-close decisions inside the dialog at enlarged metrics.</summary>
    [AvaloniaFact]
    public async Task EnlargedDirtyCloseDialogKeepsActionsVisibleAndEscapeMeansStay()
    {
        App application = Assert.IsType<App>(Application.Current);
        application.ApplyMetricScale(1.5);
        ShellViewModel shell = DesktopComposition.Create(
            new DesktopLaunchOptions(true, AppTheme.System, null, true), _ => { });
        DialogProbeWindow window = new(shell) { Width = 660, Height = 460 };

        try
        {
            window.Show();
            Task<bool> pendingDecision = window.AskCloseDecisionForTest("configuration and desktop preferences");
            Window dialog = Assert.Single(window.OwnedWindows);
            dialog.UpdateLayout();
            Button[] buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Equal(3, buttons.Length);

            foreach (Button button in buttons)
            {
                Point? position = button.TranslatePoint(new Point(0, 0), dialog);
                Assert.NotNull(position);
                Assert.True(position.Value.X + button.Bounds.Width <= dialog.Bounds.Width,
                    $"Close action exceeds enlarged dialog width: action={button.Content}, position={position}, dialog={dialog.Bounds}");
                Assert.True(position.Value.Y + button.Bounds.Height <= dialog.Bounds.Height,
                    $"Close action exceeds enlarged dialog height: action={button.Content}, position={position}, dialog={dialog.Bounds}");
            }

            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.True(await pendingDecision);
            Assert.True(window.IsVisible);

            Task<bool> windowCloseDecision = window.AskCloseDecisionForTest("configuration");
            Assert.Single(window.OwnedWindows).Close();
            Assert.True(await windowCloseDecision);
            Assert.True(window.IsVisible);
        }
        finally
        {
            window.Close();
            application.ApplyMetricScale(1);
        }
    }

    /// <summary>System request inherits framework changes; explicit choices keep their variant.</summary>
    [AvaloniaFact]
    public void ThemeChoiceUsesFrameworkInheritance()
    {
        var application = Application.Current!;
        application.RequestedThemeVariant = ThemeVariant.Light;
        var shell = DesktopComposition.Create(new DesktopLaunchOptions(false, AppTheme.System, null, false),
            theme => application.RequestedThemeVariant = App.ResolveTheme(theme));
        var window = new MainWindow(shell);
        window.Show();
        Assert.Equal(AppTheme.System, shell.SelectedTheme.Theme);
        Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
        application.RequestedThemeVariant = ThemeVariant.Dark;
        Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
        shell.SelectedTheme = Assert.Single(shell.Themes, choice => choice.Theme == AppTheme.Light);
        Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
        shell.SelectedTheme = Assert.Single(shell.Themes, choice => choice.Theme == AppTheme.System);
        Assert.Equal(ThemeVariant.Default, application.RequestedThemeVariant);
        window.Close();
        application.RequestedThemeVariant = ThemeVariant.Default;
    }
    /// <summary>Loads the normal empty state and navigates only to implemented destinations.</summary>
    [AvaloniaFact]
    public void ShellLoadsAndNavigates()
    {
        var shell = DesktopComposition.Create(new DesktopLaunchOptions(false, AppTheme.System, null, false), _ => { });
        var window = new MainWindow(shell);
        window.Show();

        var devices = window.FindControl<Button>("DevicesNavigation");
        var settings = window.FindControl<Button>("SettingsNavigation");
        var content = window.FindControl<ContentControl>("WorkspaceContent");
        Assert.NotNull(devices);
        Assert.NotNull(settings);
        Assert.NotNull(content);
        Assert.Same(shell.Devices, content.Content);
        Assert.True(shell.Devices.IsEmpty);

        settings.Command!.Execute(null);
        Assert.Same(shell.Settings, content.Content);
        devices.Command!.Execute(null);
        Assert.Same(shell.Devices, content.Content);

        window.Close();
    }

    /// <summary>Checks practical laptop dimensions and both Fluent theme variants.</summary>
    [AvaloniaFact]
    public void ShellLaysOutInLightAndDark()
    {
        var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, "fallback", false), _ => { });
        var window = new MainWindow(shell) { Width = 900, Height = 620, RequestedThemeVariant = ThemeVariant.Light };
        window.Show();
        window.UpdateLayout();
        Assert.True(window.Bounds.Width >= 780);
        Assert.True(window.Bounds.Height >= 580);

        window.RequestedThemeVariant = ThemeVariant.Dark;
        window.UpdateLayout();
        Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
        Assert.Single(shell.Devices.Cards);
        window.Close();
    }

    /// <summary>Mounting and searching Settings does not create an override or hide validation.</summary>
    [AvaloniaFact]
    public void SettingsViewKeepsDraftDetachedAndShowsCoreError()
    {
        var normal = DesktopComposition.Create(new DesktopLaunchOptions(false, AppTheme.System, null, true), _ => { });
        var window = new MainWindow(normal) { Width = 900, Height = 620 };
        window.Show();
        window.UpdateLayout();
        Assert.Empty(normal.Settings.DraftValues);

        normal.Settings.SearchText = "max-size";
        window.UpdateLayout();
        Assert.Empty(normal.Settings.DraftValues);

        var row = Assert.Single(normal.Settings.VisibleRows);
        var editor = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "OptionEditor");
        editor.Text = "08";
        window.UpdateLayout();
        Assert.Equal("08", normal.Settings.DraftValues["max-size"].GetString());
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block =>
            block.Text == row.ValidationMessage && block.IsVisible);

        var reset = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ResetDraftButton");
        reset.Command!.Execute(null);
        window.UpdateLayout();
        Assert.Empty(normal.Settings.DraftValues);
        Assert.False(row.HasOverride);
        window.Close();
    }

    /// <summary>Keeps localized option text in presentation while Core exposes only stable keys.</summary>
    [Fact]
    public void OptionResourcesBelongToDesktopAssembly()
    {
        const string resourceName = "ScrcpySeamless.Desktop.Resources.Options.GeneratedOptionResources.en.json";
        var coreResources = typeof(GeneratedOptionCatalog).Assembly.GetManifestResourceNames();
        Assert.DoesNotContain(coreResources, name => name.Contains("GeneratedOptionResources", StringComparison.Ordinal));

        using var stream = typeof(App).Assembly.GetManifestResourceStream(resourceName);
        Assert.True(stream is not null, string.Join(", ", typeof(App).Assembly.GetManifestResourceNames()));
        using var resources = JsonDocument.Parse(stream);
        foreach (var descriptor in GeneratedOptionCatalog.All)
        {
            Assert.True(resources.RootElement.TryGetProperty(descriptor.LabelResourceKey, out _));
            Assert.True(resources.RootElement.TryGetProperty(descriptor.DescriptionResourceKey, out _));
        }
    }
}

/// <summary>Exposes only the close failure dialog for deterministic headless keyboard checks.</summary>
internal sealed class DialogProbeWindow(ShellViewModel shell) : MainWindow(shell)
{
    /// <summary>Shows the same owner-bound failure dialog as the normal close path.</summary>
    public Task ShowCloseFailureForTest() => ShowCloseFailureAsync();

    /// <summary>Reports whether Escape kept the existing dirty draft in the owner window.</summary>
    public async Task<bool> AskCloseDecisionForTest(string groups) =>
        await AskCloseDecisionAsync(groups) == CloseDecision.Stay;
}
