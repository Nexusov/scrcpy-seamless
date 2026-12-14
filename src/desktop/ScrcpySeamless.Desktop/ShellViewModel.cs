using System.Windows.Input;
using ScrcpySeamless.Desktop.Presentation;

namespace ScrcpySeamless.Desktop;

/// <summary>Coordinates implemented Desktop destinations without owning device or settings logic.</summary>
public sealed class ShellViewModel : ObservableViewModel
{
    public PresentationText Text { get; }
    private readonly Action<AppTheme> setTheme;
    private Func<bool>? canEditTheme;
    private object currentPage;
    private ThemeChoice selectedTheme;
    private readonly object? profiles;
    private SessionsWorkspaceViewModel? sessions;
    private DiagnosticsWorkspaceViewModel? diagnostics;
    private bool isSidebarCompact;
    private bool narrowWindow;
    private bool compactWideSidebar;
    private bool compactNarrowSidebar = true;

    public ShellViewModel(
        DevicesViewModel devices,
        SettingsViewModel settings,
        PresentationText text,
        bool isPreview,
        AppTheme initialTheme,
        Action<AppTheme> setTheme,
        object? profiles = null,
        bool isDevelopment = false)
    {
        Text = text;
        text.Track(this);
        Devices = devices;
        Settings = settings;
        this.setTheme = setTheme;
        this.profiles = profiles;
        currentPage = devices;
        IsPreview = isPreview;
        ShowModeLabel = isPreview || isDevelopment;
        Themes = Enum.GetValues<AppTheme>()
            .Select(theme => new ThemeChoice(theme, text, $"app.theme.{theme.ToString().ToLowerInvariant()}"))
            .ToArray();
        selectedTheme = Themes.Single(choice => choice.Theme == initialTheme);
        ShowDevicesCommand = new ActionCommand(ShowDevices);
        ShowSettingsCommand = new ActionCommand(ShowSettings);
        ShowProfilesCommand = new ActionCommand(ShowProfiles);
        ShowSessionsCommand = new ActionCommand(ShowSessions);
        ShowDiagnosticsCommand = new ActionCommand(ShowDiagnostics);
        ToggleSidebarCommand = new ActionCommand(ToggleSidebar);

        if (settings.Preferences is { } preferences)
        {
            preferences.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(DesktopPreferencesViewModel.CanEdit))
                {
                    RefreshThemeEditState();
                }
            };
        }
    }

    public DevicesViewModel Devices { get; }
    public SettingsViewModel Settings { get; }
    public bool IsPreview { get; }
    public bool IsProfilesAvailable => profiles is not null;
    public bool IsSessionsAvailable => sessions is not null;
    public bool IsDiagnosticsAvailable => diagnostics is not null;
    public string ProductName => Text.Get("app.title");
    public string ProductSubtitle => Text.Get("app.subtitle");
    public bool ShowModeLabel { get; }
    public string ModeLabel => Text.Get(IsPreview ? "app.preview" : "app.normal");
    public string CommandsLabel => Text.Get("tools.commands");
    public string DevicesLabel => Text.Get("nav.devices");
    public string SessionsLabel => Text.Get("nav.sessions");
    public string ProfilesLabel => Text.Get("nav.profiles");
    public string SettingsLabel => Text.Get("nav.settings");
    public string DiagnosticsLabel => Text.Get("nav.diagnostics");
    public string ThemeLabel => Text.Get("app.theme.label");
    public LanguageSettingsViewModel? Languages => Settings.Preferences?.Languages;
    public bool IsSidebarCompact
    {
        get => isSidebarCompact;
        private set
        {
            if (SetProperty(ref isSidebarCompact, value))
            {
                OnPropertyChanged(nameof(IsSidebarExpanded));
                OnPropertyChanged(nameof(ToggleSidebarLabel));
            }
        }
    }
    internal void UpdateSidebarWidth(double width)
    {
        const double compactWindowWidth = 780;
        narrowWindow = width < compactWindowWidth;
        IsSidebarCompact = narrowWindow ? compactNarrowSidebar : compactWideSidebar;
    }

    private void ToggleSidebar()
    {
        IsSidebarCompact = !IsSidebarCompact;

        if (narrowWindow)
        {
            compactNarrowSidebar = IsSidebarCompact;
        }
        else
        {
            compactWideSidebar = IsSidebarCompact;
        }
    }

    public bool IsSidebarExpanded => !IsSidebarCompact;
    public string ToggleSidebarLabel => Text.Get(IsSidebarCompact ? "nav.expand" : "nav.collapse");
    public ICommand ToggleSidebarCommand { get; }
    public IReadOnlyList<ThemeChoice> Themes { get; }
    public bool CanEditTheme => Settings.Preferences?.CanEdit != false && canEditTheme?.Invoke() != false;
    public ThemeChoice SelectedTheme
    {
        get => selectedTheme;
        set
        {
            if (!CanEditTheme)
            {
                return;
            }

            if (!SetProperty(ref selectedTheme, value))
            {
                return;
            }

            setTheme(value.Theme);
        }
    }

    /// <summary>Prevents sidebar theme edits during an owned close-time save.</summary>
    public void AttachThemeEditGuard(Func<bool> canEdit) => canEditTheme = canEdit;

    /// <summary>Updates the sidebar theme control when save ownership changes.</summary>
    public void RefreshThemeEditState() => OnPropertyChanged(nameof(CanEditTheme));
    public bool IsDevicesSelected => ReferenceEquals(CurrentPage, Devices);
    public bool IsSettingsSelected => ReferenceEquals(CurrentPage, Settings);
    public bool IsProfilesSelected => profiles is not null && ReferenceEquals(CurrentPage, profiles);
    public bool IsSessionsSelected => sessions is not null && ReferenceEquals(CurrentPage, sessions);
    public bool IsDiagnosticsSelected => diagnostics is not null && ReferenceEquals(CurrentPage, diagnostics);
    public ICommand ShowDevicesCommand { get; }
    public ICommand ShowSettingsCommand { get; }
    public ICommand ShowProfilesCommand { get; }
    public ICommand ShowSessionsCommand { get; }
    public ICommand ShowDiagnosticsCommand { get; }
    internal DiagnosticsWorkspaceViewModel? Diagnostics => diagnostics;

    public object CurrentPage
    {
        get => currentPage;
        private set
        {
            if (!SetProperty(ref currentPage, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsDevicesSelected));
            OnPropertyChanged(nameof(IsSettingsSelected));
            OnPropertyChanged(nameof(IsProfilesSelected));
            OnPropertyChanged(nameof(IsSessionsSelected));
            OnPropertyChanged(nameof(IsDiagnosticsSelected));
        }
    }

    /// <summary>Navigates to the implemented Devices workspace.</summary>
    public void ShowDevices() => CurrentPage = Devices;

    /// <summary>Navigates to the implemented Settings preview.</summary>
    public void ShowSettings() => CurrentPage = Settings;

    public void AttachSessionWorkspaces(SessionsWorkspaceViewModel? workspace, DiagnosticsWorkspaceViewModel observations)
    {
        sessions = workspace;
        diagnostics = observations;
        OnPropertyChanged(nameof(IsSessionsAvailable));
        OnPropertyChanged(nameof(IsDiagnosticsAvailable));
    }

    public void ShowSessions()
    {
        if (sessions is not null)
        {
            CurrentPage = sessions;
        }
    }

    public void ShowDiagnostics()
    {
        if (diagnostics is not null)
        {
            diagnostics.Refresh();
            CurrentPage = diagnostics;
        }
    }

    /// <summary>Opens saved profiles only when the local configuration editor is available.</summary>
    public void ShowProfiles()
    {
        if (profiles is null)
        {
            return;
        }

        CurrentPage = profiles;
    }

    /// <summary>Synchronizes the sidebar with a temporary or committed appearance selection.</summary>
    public void SetRequestedTheme(AppTheme theme)
    {
        ThemeChoice choice = Themes.Single(item => item.Theme == theme);
        SetProperty(ref selectedTheme, choice, nameof(SelectedTheme));
    }

}

/// <summary>Localized presentation choice for an application theme request.</summary>
public sealed class ThemeChoice(AppTheme value, PresentationText text, string key) : LocalizedChoice(text, key)
{
    public AppTheme Theme { get; } = value;
}
