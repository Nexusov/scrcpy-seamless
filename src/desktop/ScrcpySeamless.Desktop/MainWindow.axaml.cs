using System.Globalization;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Desktop.Views;
using ScrcpySeamless.Infrastructure.Runtime;

namespace ScrcpySeamless.Desktop;

internal sealed record PortableUpdateHandoff(Func<Task> ArmAsync, Action Authorize, Action Cancel);

/// <summary>Hosts the typed Desktop navigation shell.</summary>
public partial class MainWindow : Window
{
    private NormalDesktopComposition? normalComposition;
    private Func<Task>? settleApplication;
    private bool closeApproved;
    private bool closePromptOpen;
    private PortableUpdateHandoff? pendingUpdate;
    private readonly PresentationText closeText;

    /// <summary>Provides a truthful empty design-time shell.</summary>
    public MainWindow() : this(DesktopComposition.Create(new DesktopLaunchOptions(false, AppTheme.System, null, false), _ => { }))
    {
    }

    /// <summary>Loads the same product shell for normal and preview composition.</summary>
    public MainWindow(ShellViewModel viewModel)
    {
        InitializeComponent();
        Classes.Set("motion", DesktopMotionPreference.IsEnabled());
        DataContext = viewModel;
        closeText = viewModel.Text;
        AddHandler(KeyDownEvent, OnCommandGesture, RoutingStrategies.Tunnel);
        UpdateCaption(viewModel);
        UpdateThemeButton(viewModel);
        ActualThemeVariantChanged += (_, _) => UpdateThemeButton(viewModel);
        Closing += OnClosing;
        PropertyChanged += (_, change) =>
        {
            if (change.Property == WindowStateProperty)
            {
                UpdateMaximizeButton();
            }

            if (change.Property == TitleProperty)
            {
                UpdateCaptionText(viewModel);
            }
        };
        SizeChanged += (_, args) => viewModel.UpdateSidebarWidth(args.NewSize.Width);
        viewModel.PropertyChanged += (_, change) =>
        {
            if (string.IsNullOrEmpty(change.PropertyName))
            {
                UpdateCaption(viewModel);
            }

            if (string.IsNullOrEmpty(change.PropertyName) || change.PropertyName == nameof(ShellViewModel.SelectedTheme))
            {
                UpdateThemeButton(viewModel);
            }

            if (change.PropertyName == nameof(ShellViewModel.IsSidebarCompact))
            {
                UpdateCaptionText(viewModel);
            }

            if (change.PropertyName == nameof(ShellViewModel.CurrentPage))
            {
                RevealSelectedPage();
            }
        };
        this.FindControl<ScrollViewer>("NavigationScroll")!.SizeChanged += (_, _) => RevealSelectedPage();

        if (viewModel.IsPreview)
        {
            KeyBindings.Add(new KeyBinding
            {
                Gesture = SettingsShortcuts.FocusSearch,
                Command = new ActionCommand(FocusSettingsSearch),
            });
        }
    }

    private async void OpenLanguages(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not ShellViewModel { Languages: { } languages } || OwnedWindows.Count != 0)
        {
            return;
        }

        var picker = new SidebarLanguagePicker
        {
            DataContext = languages,
            Width = ClientSize.Width,
            Height = ClientSize.Height,
            RequestedThemeVariant = ActualThemeVariant,
        };
        await picker.ShowDialog(this);
        this.FindControl<Button>("LanguageButton")!.Focus();
    }

    private ThemeChoice OppositeTheme(ShellViewModel shell) =>
        shell.Themes.Single(choice => choice.Theme == (ActualThemeVariant == ThemeVariant.Dark ? AppTheme.Light : AppTheme.Dark));

    private void UpdateThemeButton(ShellViewModel shell)
    {
        var target = OppositeTheme(shell);
        this.FindControl<PathIcon>("SunGlyph")!.IsVisible = target.Theme == AppTheme.Light;
        this.FindControl<PathIcon>("MoonGlyph")!.IsVisible = target.Theme == AppTheme.Dark;
        var button = this.FindControl<Button>("ToggleThemeButton")!;
        string label = $"{shell.ThemeLabel} · {shell.SelectedTheme.Label} → {target.Label}";
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
    }

    private void OnToggleTheme(object? sender, RoutedEventArgs args)
    {
        var shell = (ShellViewModel)DataContext!;
        shell.SelectedTheme = OppositeTheme(shell);
    }

    private void UpdateCaption(ShellViewModel shell)
    {
        SetCaptionLabel("MinimizeWindowButton", "window.minimize");
        SetCaptionLabel("CloseWindowButton", "window.close");
        UpdateMaximizeButton();
        UpdateCaptionText(shell);
    }

    private void UpdateCaptionText(ShellViewModel shell)
    {
        // Temporary startup and close warnings also reach the custom title bar.
        string? caption = Title;

        if (caption == shell.ProductName)
        {
            caption = shell.ShowModeLabel ? shell.ModeLabel : shell.IsSidebarCompact ? shell.ProductName : null;
        }

        this.FindControl<TextBlock>("WindowCaption")!.Text = caption;
    }

    private void SetCaptionLabel(string name, string key)
    {
        var button = this.FindControl<Button>(name)!;
        string label = closeText.Get(key);
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
    }

    private void UpdateMaximizeButton()
    {
        bool maximized = WindowState == WindowState.Maximized;
        this.FindControl<PathIcon>("MaximizeGlyph")!.IsVisible = !maximized;
        this.FindControl<PathIcon>("RestoreGlyph")!.IsVisible = maximized;
        SetCaptionLabel("MaximizeWindowButton", maximized ? "window.restore" : "window.maximize");
    }

    private void OnMinimizeWindow(object? sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;

    private void OnToggleMaximized(object? sender, RoutedEventArgs args)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnCloseWindow(object? sender, RoutedEventArgs args) => Close();

    private void RevealSelectedPage()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                this.FindControl<ScrollViewer>("NavigationScroll")!.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(button => button.Classes.Contains("active"))?.BringIntoView();
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Enables the normal-only dirty-draft close guard after composition.</summary>
    public void AttachNormalComposition(NormalDesktopComposition composition, Func<Task>? settleApplication = null)
    {
        normalComposition = composition;
        this.settleApplication = settleApplication;
        Opened += OnPrimaryOpened;
    }

    private void OnPrimaryOpened(object? sender, EventArgs eventArgs)
    {
        Opened -= OnPrimaryOpened;
        normalComposition?.Releases?.CheckCommand.Execute(null);

        if (normalComposition?.Devices is { IsLiveEnabled: true, DiscoveryState: LiveDiscoveryState.Initial } devices)
        {
            _ = devices.FindDevicesAsync();
        }
    }

    /// <summary>Activates only committed Desktop command bindings in the local window.</summary>
    public void ApplyShortcuts(DesktopShortcutPreferences preferences)
    {
        assignedKeys = preferences;
        KeyBindings.Clear();
        Bind(DesktopCommandIds.ShowDevices, () => ((ShellViewModel)DataContext!).ShowDevices());
        Bind(DesktopCommandIds.ShowSettings, () => ((ShellViewModel)DataContext!).ShowSettings());
        Bind(DesktopCommandIds.FocusSettingsSearch, FocusSettingsSearch);

        void Bind(string commandId, Action action)
        {
            string binding = preferences.EffectiveBinding(commandId);

            if (binding.Length == 0)
            {
                return;
            }

            string[] parts = binding.Split('+');
            string keyName = parts[^1].Length == 1 && char.IsAsciiDigit(parts[^1][0])
                ? "D" + parts[^1]
                : parts[^1] switch
                {
                    "Comma" => nameof(Key.OemComma),
                    "Period" => nameof(Key.OemPeriod),
                    _ => parts[^1],
                };

            if (!Enum.TryParse(keyName, ignoreCase: true, out Key key))
            {
                return;
            }

            KeyModifiers modifiers = parts[0] == "Alt" ? KeyModifiers.Alt : KeyModifiers.Control;

            if (parts.Length == 3)
            {
                modifiers |= KeyModifiers.Shift;
            }

            KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(key, modifiers), Command = new ActionCommand(action) });
        }
    }

    /// <summary>Focuses the real Settings search through its visible control route.</summary>
    private void FocusSettingsSearch()
    {
        var shell = (ShellViewModel)DataContext!;
        shell.ShowSettings();
        shell.Settings.ShowMirroringCommand.Execute(null);
        Dispatcher.UIThread.Post(() => this.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(control => control.Name == "OptionSearch")?.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>Reports an unexpected startup failure without exposing raw paths or contents.</summary>
    public void ShowStartupFailure(string errorKind)
    {
        Title = $"scrcpy Seamless — startup failed ({errorKind})";
    }

    internal bool RequestPortableUpdate(PortableUpdateHandoff update)
    {
        if (!IsVisible || closePromptOpen || pendingUpdate is not null || normalComposition is not { IsBusy: false, IsCloseSaveActive: false })
        {
            return false;
        }

        pendingUpdate = update;
        Dispatcher.UIThread.Post(Close);
        return true;
    }

    /// <summary>Holds the window open until owned saves settle and dirty groups receive a decision.</summary>
    private async void OnClosing(object? sender, WindowClosingEventArgs eventArgs)
    {
        NormalDesktopComposition? composition = normalComposition;
        PortableUpdateHandoff? update = pendingUpdate;
        pendingUpdate = null;

        if (closeApproved || composition is null)
        {
            return;
        }

        if (composition.IsBusy || composition.IsCloseSaveActive)
        {
            eventArgs.Cancel = true;
            update?.Cancel();
            Title = "scrcpy Seamless — save in progress; close again when complete";
            return;
        }

        if (!composition.HasDirtyGroups && !composition.HasLiveOperations && settleApplication is null && update is null)
        {
            return;
        }

        eventArgs.Cancel = true;

        if (closePromptOpen)
        {
            return;
        }

        closePromptOpen = true;
        bool shutdownComplete = false;

        try
        {
            CloseDecision decision = composition.HasDirtyGroups
                ? await AskCloseDecisionAsync(composition.DirtyGroupsLabel)
                : CloseDecision.Discard;

            if (decision == CloseDecision.Stay)
            {
                return;
            }

            if (decision == CloseDecision.Apply)
            {
                bool applied = await composition.SaveAndCloseAsync(CancellationToken.None);

                if (!applied)
                {
                    await ShowCloseFailureAsync();
                    return;
                }

                if (composition.HasDirtyGroups || composition.IsBusy || composition.IsCloseSaveActive)
                {
                    await ShowCloseFailureAsync();
                    return;
                }
            }
            // Closing discards in-memory drafts without touching a stale or invalid authority.

            if (update is not null)
            {
                // The close decision covers exactly the drafts visible at confirmation.
                IsEnabled = false;

                try
                {
                    await update.ArmAsync();
                }
                finally
                {
                    IsEnabled = true;
                }
            }

            if (!await composition.ShutdownLiveAsync())
            {
                await ShowStopFailureAsync();
                return;
            }

            shutdownComplete = true;

            if (settleApplication is { } settle)
            {
                try
                {
                    await settle();
                }
                catch (Exception exception) when (update is null)
                {
                    System.Diagnostics.Trace.TraceError("Application shutdown settlement failed: {0}", exception.GetType().Name);
                }
            }

            // An immediately completed application settlement must not reenter Closing.
            if (settleApplication is not null || update is not null)
            {
                await Task.Yield();
            }

            update?.Authorize();
            closeApproved = true;
            Close();
        }
        catch (Exception exception) when (update is not null)
        {
            System.Diagnostics.Trace.TraceError("Portable update handoff failed: {0}", exception.GetType().Name);
            await ShowUpdateDialogAsync(closeText.Get("releaseCheck.installFailed"));

            if (shutdownComplete)
            {
                // Closed activation and session owners cannot resume editing.
                await Task.Yield();
                closeApproved = true;
                Close();
            }
        }
        finally
        {
            if (update is not null)
            {
                try
                {
                    update.Cancel();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Without the commit receipt the helper leaves the installation in place.
                    System.Diagnostics.Trace.TraceError("Portable update cancellation failed: {0}", exception.GetType().Name);
                }
            }

            closePromptOpen = false;
        }
    }

    internal virtual Task<bool> ShowUpdateDialogAsync(string message, bool canInstall = false)
    {
        var dialog = new Window
        {
            Title = closeText.Get("releaseCheck.install"),
            Width = 470,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var content = new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 14 };
        content.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        var dismiss = new Button { Content = closeText.Get(canInstall ? "releaseCheck.later" : "releaseCheck.dismiss") };
        dismiss.Click += (_, _) => dialog.Close(false);
        actions.Children.Add(dismiss);

        if (canInstall)
        {
            var install = new Button { Content = closeText.Get("releaseCheck.installAndRestart") };
            install.Classes.Add("primary");
            AutomationProperties.SetAutomationId(install, "releaseCheck.confirmInstall");
            install.Click += (_, _) => dialog.Close(true);
            actions.Children.Add(install);
        }

        dialog.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key == Key.Escape)
            {
                eventArgs.Handled = true;
                dialog.Close(false);
            }
        };
        content.Children.Add(actions);
        dialog.Content = content;
        return dialog.ShowDialog<bool>(this);
    }

    /// <summary>Asks for the exact owned save groups without silently writing or discarding.</summary>
    protected virtual Task<CloseDecision> AskCloseDecisionAsync(string groups)
    {
        Window dialog = new()
        {
            Title = closeText.Get("close.unsavedTitle"),
            Width = 480,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
        };
        dialog.KeyDown += (_, keyEventArgs) =>
        {
            if (keyEventArgs.Key != Key.Escape)
            {
                return;
            }

            keyEventArgs.Handled = true;
            dialog.Close(CloseDecision.Stay);
        };
        StackPanel content = new() { Margin = new Avalonia.Thickness(20), Spacing = 14 };
        content.Children.Add(new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentCulture, closeText.Get("close.unsavedMessage"), groups),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        // Wrapped actions remain individually reachable when application metrics are enlarged.
        WrapPanel actions = new() { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };

        foreach ((string label, string automationId, CloseDecision decision) in new[]
        {
            (closeText.Get("close.saveAndClose"), "close.saveAndClose", CloseDecision.Apply),
            (closeText.Get("close.discardAndClose"), "close.discardAndClose", CloseDecision.Discard),
            (closeText.Get("close.keepEditing"), "close.keepEditing", CloseDecision.Stay),
        })
        {
            Button button = new() { Content = label };
            AutomationProperties.SetAutomationId(button, automationId);
            button.Click += (_, _) => dialog.Close(decision);
            actions.Children.Add(button);
        }

        content.Children.Add(actions);
        dialog.Content = content;
        return dialog.ShowDialog<CloseDecision>(this);
    }

    /// <summary>Explains a partial or failed close-time save while retaining all unsaved drafts.</summary>
    protected virtual async Task ShowCloseFailureAsync()
    {
        Window dialog = new()
        {
            Title = closeText.Get("close.failureTitle"),
            Width = 480,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBlock
            {
                Margin = new Avalonia.Thickness(20),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = closeText.Get("close.failureMessage"),
            },
        };
        dialog.KeyDown += (_, keyEventArgs) =>
        {
            if (keyEventArgs.Key != Key.Escape)
            {
                return;
            }

            keyEventArgs.Handled = true;
            dialog.Close();
        };
        await dialog.ShowDialog(this);
    }

    /// <summary>Explains which owned cleanup remains incomplete after a failed close.</summary>
    protected virtual async Task ShowStopFailureAsync()
    {
        bool awaitingAdbCleanup = normalComposition?.IsLiveShutdownPending == true;
        Window dialog = new()
        {
            Title = awaitingAdbCleanup
                ? "scrcpy Seamless — device cleanup still pending"
                : "scrcpy Seamless — native cleanup incomplete",
            Width = 480,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBlock
            {
                Margin = new Avalonia.Thickness(20),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = awaitingAdbCleanup
                    ? "Native stopped, but an owned ADB operation has not settled. Device actions remain disabled; wait for it to finish and retry Close. Drafts remain in memory."
                    : "The owned native session could not be confirmed stopped and cleaned up. The control center remains open; review its status and retry Stop.",
            },
        };
        dialog.KeyDown += (_, keyEventArgs) =>
        {
            if (keyEventArgs.Key != Key.Escape)
            {
                return;
            }

            keyEventArgs.Handled = true;
            dialog.Close();
        };
        await dialog.ShowDialog(this);
    }

    protected enum CloseDecision { Stay, Apply, Discard }

    /// <summary>Loads the window markup.</summary>
    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
