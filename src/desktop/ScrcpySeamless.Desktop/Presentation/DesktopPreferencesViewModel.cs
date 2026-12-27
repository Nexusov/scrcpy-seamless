using System.Windows.Input;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Infrastructure.Configuration;

namespace ScrcpySeamless.Desktop.Presentation;

/// <summary>Edits separate Desktop preferences without writing on selection or keystrokes.</summary>
public sealed class DesktopPreferencesViewModel : ObservableViewModel
{
    private readonly PresentationText text;
    private readonly VersionedDesktopPreferencesStore store;
    private readonly Action<DesktopAppearancePreferences> previewAppearance;
    private readonly Action<DesktopShortcutPreferences> activateShortcuts;
    private readonly Func<string?, string?> resolveEffectiveFont;
    private readonly Func<CancellationToken, Task>? beforeCommit;
    private Func<bool>? closeSaveActive;
    private DesktopPreferences? baseline;
    private string? revision;
    private DesktopTheme theme = DesktopTheme.System;
    private string accentColor = string.Empty;
    private string backgroundColor = string.Empty;
    private string surfaceColor = string.Empty;
    private string textColor = string.Empty;
    private string fontFamily = string.Empty;
    private int scalePercent = 100;
    private bool showMirrorToolsOnStart = true;
    private string focusSearchBinding = "Control+F";
    private string showDevicesBinding = "Control+1";
    private string showSettingsBinding = "Control+2";
    private string statusMessage = string.Empty;
    private string validationMessage = string.Empty;
    private string fontSubstitutionMessage = string.Empty;
    private bool isBusy;
    private bool isReady;

    public DesktopPreferencesViewModel(
        PresentationText text,
        VersionedDesktopPreferencesStore store,
        Action<DesktopAppearancePreferences> previewAppearance,
        Action<DesktopShortcutPreferences> activateShortcuts,
        Func<string?, string?>? resolveEffectiveFont = null,
        Func<CancellationToken, Task>? beforeCommit = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.previewAppearance = previewAppearance ?? throw new ArgumentNullException(nameof(previewAppearance));
        this.activateShortcuts = activateShortcuts ?? throw new ArgumentNullException(nameof(activateShortcuts));
        this.resolveEffectiveFont = resolveEffectiveFont ?? (requested => requested);
        this.beforeCommit = beforeCommit;
        this.text = text;
        ThemeChoices = Enum.GetValues<DesktopTheme>()
            .Select(theme => new LocalizedChoice(text, $"app.theme.{theme.ToString().ToLowerInvariant()}"))
            .ToArray();
        ScaleChoices = [100, 110, 125, 150];
        CancelCommand = new ActionCommand(CancelChanges);
        ResetCommand = new ActionCommand(ResetToDefaults);
        text.Track(this);
    }

    public string Title => text.Get("preferences.title");
    public LanguageSettingsViewModel? Languages { get; internal set; }
    public string Subtitle => text.Get("preferences.subtitle");
    public string AppearanceLabel => text.Get("preferences.appearance");
    public string ShortcutsLabel => text.Get("preferences.shortcuts");
    public string ThemeLabel => text.Get("preferences.theme");
    public string AccentLabel => text.Get("preferences.accent");
    public string BackgroundLabel => text.Get("preferences.background");
    public string SurfaceLabel => text.Get("preferences.surface");
    public string TextColorLabel => text.Get("preferences.textColor");
    public string PaletteHint => text.Get("preferences.paletteHint");
    public string FontLabel => text.Get("preferences.font");
    public bool SupportsMirrorTools => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();
    public string MirrorToolsLabel => text.Get("launchUi.showTools");
    public string ScaleLabel => text.Get("preferences.scale");
    public string FocusSearchLabel => text.Get("preferences.focusSearch");
    public string ShowDevicesLabel => text.Get("preferences.showDevices");
    public string ShowSettingsLabel => text.Get("preferences.showSettings");
    public string ApplyLabel => text.Get("preferences.apply");
    public string CancelLabel => text.Get("preferences.cancel");
    public string ResetLabel => text.Get("preferences.reset");
    public string ReloadLabel => text.Get("preferences.reload");
    public string DefaultHint => text.Get("preferences.defaultHint");
    public string UnboundHint => text.Get("preferences.unboundHint");
    public IReadOnlyList<LocalizedChoice> ThemeChoices { get; }
    public string DefaultLabel => text.Get("settings.default");
    public int ThemeIndex
    {
        get => (int)Theme;
        set
        {
            if (value >= 0 && value < ThemeChoices.Count)
            {
                Theme = (DesktopTheme)value;
            }
        }
    }
    public IReadOnlyList<int> ScaleChoices { get; }
    public ICommand CancelCommand { get; }
    public ICommand ResetCommand { get; }
    public bool IsBusy => isBusy;
    public bool IsReady => isReady;
    public bool CanEdit => IsReady && !IsBusy && closeSaveActive?.Invoke() != true;
    public bool CanReload => !IsBusy && closeSaveActive?.Invoke() != true;
    public bool IsDirty => isReady && !MatchesBaseline();
    public bool CanApply => CanEdit && IsDirty && ValidationMessage.Length == 0;
    public bool CanCancel => CanEdit && IsDirty;

    internal override void RefreshLanguage()
    {
        if (HasValidation)
        {
            ValidateDraft();
        }

        if (HasFontSubstitution)
        {
            UpdateFontSubstitution();
        }

        base.RefreshLanguage();
    }

    /// <summary>Shares close-time edit ownership with the preference editor.</summary>
    public void AttachCloseSaveGuard(Func<bool> isActive) => closeSaveActive = isActive;

    /// <summary>Refreshes edit commands when the close workflow takes or releases ownership.</summary>
    public void RefreshCloseSaveState() => NotifyDraftState();
    public bool HasStatus => StatusMessage.Length > 0;
    public bool HasValidation => ValidationMessage.Length > 0;
    public bool HasFontSubstitution => FontSubstitutionMessage.Length > 0;

    public DesktopTheme Theme
    {
        get => theme;
        set
        {
            if (!CanEdit)
            {
                return;
            }

            if (SetProperty(ref theme, value))
            {
                OnPropertyChanged(nameof(ThemeIndex));
                DraftChanged(preview: true);
            }
        }
    }

    public string AccentColor
    {
        get => accentColor;
        set => EditColor(ref accentColor, value);
    }

    public string BackgroundColor
    {
        get => backgroundColor;
        set => EditColor(ref backgroundColor, value);
    }

    public string SurfaceColor
    {
        get => surfaceColor;
        set => EditColor(ref surfaceColor, value);
    }

    public string TextColor
    {
        get => textColor;
        set => EditColor(ref textColor, value);
    }

    private void EditColor(ref string field, string value, [CallerMemberName] string? propertyName = null)
    {
        if (CanEdit && SetProperty(ref field, value ?? string.Empty, propertyName))
        {
            DraftChanged(preview: true);
        }
    }

    public string FontFamily
    {
        get => fontFamily;
        set
        {
            if (!CanEdit)
            {
                return;
            }

            if (SetProperty(ref fontFamily, value ?? string.Empty))
            {
                DraftChanged(preview: true);
            }
        }
    }

    internal bool HideMirrorToolsOnLaunch => baseline?.Appearance.HideMirrorToolsOnStart == true;

    public bool ShowMirrorToolsOnStart
    {
        get => showMirrorToolsOnStart;
        set
        {
            if (CanEdit && SetProperty(ref showMirrorToolsOnStart, value))
            {
                DraftChanged(preview: false);
            }
        }
    }

    public int ScalePercent
    {
        get => scalePercent;
        set
        {
            if (!CanEdit)
            {
                return;
            }

            if (SetProperty(ref scalePercent, value))
            {
                DraftChanged(preview: true);
            }
        }
    }

    public string FocusSearchBinding
    {
        get => focusSearchBinding;
        set
        {
            if (!CanEdit)
            {
                return;
            }

            if (SetProperty(ref focusSearchBinding, value ?? string.Empty))
            {
                DraftChanged(preview: false);
            }
        }
    }

    public string ShowDevicesBinding
    {
        get => showDevicesBinding;
        set
        {
            if (!CanEdit)
            {
                return;
            }

            if (SetProperty(ref showDevicesBinding, value ?? string.Empty))
            {
                DraftChanged(preview: false);
            }
        }
    }

    public string ShowSettingsBinding
    {
        get => showSettingsBinding;
        set
        {
            if (!CanEdit)
            {
                return;
            }

            if (SetProperty(ref showSettingsBinding, value ?? string.Empty))
            {
                DraftChanged(preview: false);
            }
        }
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set
        {
            if (SetProperty(ref statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public string ValidationMessage
    {
        get => validationMessage;
        private set
        {
            if (SetProperty(ref validationMessage, value))
            {
                OnPropertyChanged(nameof(HasValidation));
                OnPropertyChanged(nameof(CanApply));
            }
        }
    }

    public string FontSubstitutionMessage
    {
        get => fontSubstitutionMessage;
        private set
        {
            if (SetProperty(ref fontSubstitutionMessage, value))
            {
                OnPropertyChanged(nameof(HasFontSubstitution));
            }
        }
    }

    /// <summary>Loads the selected document without creating it and activates only validated saved bindings.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (!CanReload)
        {
            return;
        }

        SetBusy(true);

        try
        {
            DesktopPreferencesReadResult loaded = await store.ReadAsync(cancellationToken);
            await OnUiThreadAsync(() =>
            {
                if (loaded.Status is DesktopPreferencesReadStatus.Loaded or DesktopPreferencesReadStatus.Missing)
                {
                    baseline = ClonePreferences(loaded.Preferences!);
                    revision = loaded.Revision;
                    SetReady(true);
                    RestoreFromBaseline();
                    activateShortcuts(CloneShortcuts(baseline.Shortcuts));
                    StatusMessage = string.Empty;
                    return;
                }

                baseline = null;
                revision = loaded.Revision;
                SetReady(false);
                RestoreSafeDefaults();
                activateShortcuts(CloneShortcuts(new DesktopPreferences().Shortcuts));
                StatusMessage = loaded.Status == DesktopPreferencesReadStatus.Unsupported
                    ? string.Format(text.Get("preferences.unsupported"), store.PreferencesFile)
                    : string.Format(text.Get("preferences.badFile"), store.PreferencesFile);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await OnUiThreadAsync(() =>
            {
                baseline = null;
                SetReady(false);
                RestoreSafeDefaults();
                activateShortcuts(CloneShortcuts(new DesktopPreferences().Shortcuts));
                StatusMessage = string.Format(text.Get("preferences.cannotRead"), FailureCategory(error), store.PreferencesFile);
            });
        }
        finally
        {
            await OnUiThreadAsync(() => SetBusy(false));
        }
    }

    /// <summary>Validates and atomically saves one captured preferences candidate away from the UI thread.</summary>
    public async Task<bool> ApplyAsync(CancellationToken cancellationToken)
        => await ApplyCoreAsync(cancellationToken, closeOwned: false);

    /// <summary>Commits preferences while the close workflow owns both save groups.</summary>
    internal Task<bool> ApplyForCloseAsync(CancellationToken cancellationToken)
        => ApplyCoreAsync(cancellationToken, closeOwned: true);

    /// <summary>Validates and commits one immutable preference candidate.</summary>
    private async Task<bool> ApplyCoreAsync(CancellationToken cancellationToken, bool closeOwned)
    {
        if (IsBusy || !IsReady || (!closeOwned && closeSaveActive?.Invoke() == true))
        {
            return false;
        }

        DesktopPreferences candidate = CaptureDraft();
        IReadOnlyList<ScrcpySeamless.Core.ValidationIssue> issues = candidate.Validate();

        if (issues.Count > 0)
        {
            ValidationMessage = DescribeIssue(issues[0].Path);
            return false;
        }

        if (!IsDirty)
        {
            StatusMessage = text.Get("preferences.unchanged");
            return true;
        }

        SetBusy(true);

        try
        {
            if (beforeCommit is not null)
            {
                await beforeCommit(cancellationToken);
            }

            DesktopPreferencesCommitResult result = await Task.Run(
                () => store.Commit(revision, candidate, cancellationToken), cancellationToken);
            return await OnUiThreadAsync(() => HandleCommit(result, candidate));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await OnUiThreadAsync(() => StatusMessage = string.Format(text.Get("preferences.cannotSave"), FailureCategory(error), store.PreferencesFile));
            return false;
        }
        catch (OperationCanceledException)
        {
            await OnUiThreadAsync(() => StatusMessage = text.Get("preferences.canceled"));
            return false;
        }
        finally
        {
            await OnUiThreadAsync(() => SetBusy(false));
        }
    }

    /// <summary>Discards only the Desktop draft and restores the most recently committed appearance.</summary>
    public void CancelChanges()
    {
        if (!CanEdit)
        {
            return;
        }

        RestoreFromBaseline();
        StatusMessage = text.Get("preferences.discarded");
    }

    /// <summary>Explicitly discards the current draft and re-reads the selected file after a conflict.</summary>
    public Task ReloadAsync(CancellationToken cancellationToken)
    {
        return LoadAsync(cancellationToken);
    }

    /// <summary>Places safe defaults in the draft; persistence still requires Apply.</summary>
    public void ResetToDefaults()
    {
        if (!CanEdit)
        {
            return;
        }

        AssignDraft(new DesktopPreferences());
        StatusMessage = text.Get("preferences.previewDefaults");
    }

    /// <summary>Sets all draft fields without passing through per-field edit handlers.</summary>
    private void AssignDraft(DesktopPreferences preferences)
    {
        theme = preferences.Appearance.Theme;
        accentColor = preferences.Appearance.AccentColor ?? string.Empty;
        backgroundColor = preferences.Appearance.BackgroundColor ?? string.Empty;
        surfaceColor = preferences.Appearance.SurfaceColor ?? string.Empty;
        textColor = preferences.Appearance.TextColor ?? string.Empty;
        fontFamily = preferences.Appearance.FontFamily ?? string.Empty;
        scalePercent = preferences.Appearance.ScalePercent;
        showMirrorToolsOnStart = !preferences.Appearance.HideMirrorToolsOnStart;
        focusSearchBinding = preferences.Shortcuts.EffectiveBinding(DesktopCommandIds.FocusSettingsSearch);
        showDevicesBinding = preferences.Shortcuts.EffectiveBinding(DesktopCommandIds.ShowDevices);
        showSettingsBinding = preferences.Shortcuts.EffectiveBinding(DesktopCommandIds.ShowSettings);

        foreach (string property in new[]
        {
            nameof(Theme), nameof(ThemeIndex), nameof(AccentColor), nameof(BackgroundColor), nameof(SurfaceColor),
            nameof(TextColor), nameof(FontFamily), nameof(ScalePercent), nameof(ShowMirrorToolsOnStart),
            nameof(FocusSearchBinding), nameof(ShowDevicesBinding), nameof(ShowSettingsBinding),
        })
        {
            OnPropertyChanged(property);
        }

        ValidateDraft();
        previewAppearance(CaptureDraft().Appearance);
        UpdateFontSubstitution();
        NotifyDraftState();
    }

    /// <summary>Restores the loaded or last committed baseline without a disk write.</summary>
    private void RestoreFromBaseline()
    {
        AssignDraft(baseline ?? new DesktopPreferences());
    }

    /// <summary>Uses safe rendering defaults after an invalid or unreadable file.</summary>
    private void RestoreSafeDefaults()
    {
        AssignDraft(new DesktopPreferences());
    }

    /// <summary>Builds a detached immutable-in-flight candidate from the editor fields.</summary>
    private DesktopPreferences CaptureDraft()
    {
        return new DesktopPreferences
        {
            Appearance = new DesktopAppearancePreferences
            {
                Theme = Theme,
                AccentColor = OptionalText(AccentColor),
                BackgroundColor = OptionalText(BackgroundColor),
                SurfaceColor = OptionalText(SurfaceColor),
                TextColor = OptionalText(TextColor),
                FontFamily = OptionalText(FontFamily),
                ScalePercent = ScalePercent,
                HideMirrorToolsOnStart = !ShowMirrorToolsOnStart,
            },
            Shortcuts = new DesktopShortcutPreferences
            {
                Bindings = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [DesktopCommandIds.FocusSettingsSearch] = FocusSearchBinding.Trim(),
                    [DesktopCommandIds.ShowDevices] = ShowDevicesBinding.Trim(),
                    [DesktopCommandIds.ShowSettings] = ShowSettingsBinding.Trim(),
                },
            },
        };
    }

    private static string? OptionalText(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Reports a field change and previews valid appearance without activating draft shortcuts.</summary>
    private void DraftChanged(bool preview)
    {
        if (IsBusy || !IsReady)
        {
            return;
        }

        ValidateDraft();

        if (preview && CaptureDraft().Appearance.Validate(nameof(DesktopPreferences.Appearance)).Count == 0)
        {
            previewAppearance(CaptureDraft().Appearance);
            UpdateFontSubstitution();
        }

        StatusMessage = string.Empty;
        NotifyDraftState();
    }

    /// <summary>Shows a local validation state without writing or normalizing saved gestures.</summary>
    private void ValidateDraft()
    {
        IReadOnlyList<ScrcpySeamless.Core.ValidationIssue> issues = CaptureDraft().Validate();
        ValidationMessage = issues.Count == 0 ? string.Empty : DescribeIssue(issues[0].Path);
    }

    private string DescribeIssue(string path)
    {
        string? color = path switch
        {
            "Appearance.AccentColor" => AccentLabel,
            "Appearance.BackgroundColor" => BackgroundLabel,
            "Appearance.SurfaceColor" => SurfaceLabel,
            "Appearance.TextColor" => TextColorLabel,
            _ => null,
        };

        if (color is not null)
        {
            return string.Format(text.Get("preferences.badColor"), color);
        }

        string? shortcut = path switch
        {
            "Shortcuts.Bindings." + DesktopCommandIds.FocusSettingsSearch => FocusSearchLabel,
            "Shortcuts.Bindings." + DesktopCommandIds.ShowDevices => ShowDevicesLabel,
            "Shortcuts.Bindings." + DesktopCommandIds.ShowSettings => ShowSettingsLabel,
            _ => null,
        };

        if (shortcut is not null)
        {
            return string.Format(text.Get("preferences.badShortcut"), shortcut);
        }

        return path switch
        {
            "Appearance.FontFamily" => text.Get("preferences.badFont"),
            "Appearance.ScalePercent" => text.Get("preferences.badScale"),
            _ => text.Get("preferences.invalidDraft"),
        };
    }

    /// <summary>Explains when the saved font request cannot be rendered on this machine.</summary>
    private void UpdateFontSubstitution()
    {
        string? requested = string.IsNullOrWhiteSpace(FontFamily) ? null : FontFamily.Trim();
        string? effective = resolveEffectiveFont(requested);
        FontSubstitutionMessage = requested is not null &&
            !string.Equals(requested, effective, StringComparison.OrdinalIgnoreCase)
            ? string.Format(text.Get("preferences.fontUnavailable"), requested, effective ?? text.Get("settings.default"))
            : string.Empty;
    }

    /// <summary>Commits the candidate as baseline only after a successful compare-and-swap.</summary>
    private bool HandleCommit(DesktopPreferencesCommitResult result, DesktopPreferences candidate)
    {
        if (result.Status is DesktopPreferencesCommitStatus.Committed or DesktopPreferencesCommitStatus.Unchanged)
        {
            baseline = ClonePreferences(candidate);
            revision = result.Revision;
            activateShortcuts(CloneShortcuts(candidate.Shortcuts));
            StatusMessage = result.Status == DesktopPreferencesCommitStatus.Unchanged
                ? text.Get("preferences.unchanged")
                : text.Get("preferences.saved");
            NotifyDraftState();
            return true;
        }

        StatusMessage = result.Status switch
        {
            DesktopPreferencesCommitStatus.RevisionConflict => text.Get("preferences.conflict"),
            DesktopPreferencesCommitStatus.Busy => text.Get("preferences.busy"),
            DesktopPreferencesCommitStatus.InvalidExistingDocument => text.Get("preferences.invalidSaved"),
            _ => text.Get("preferences.invalidValues"),
        };
        return false;
    }

    /// <summary>Updates derived Apply and Cancel availability after an edit or commit.</summary>
    private void NotifyDraftState()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanReload));
    }

    /// <summary>Compares only documented preference fields in the detached edit group.</summary>
    private bool MatchesBaseline()
    {
        if (baseline is null)
        {
            return true;
        }

        DesktopPreferences draft = CaptureDraft();
        return baseline.Appearance == draft.Appearance &&
            DesktopCommandIds.Supported.All(commandId =>
                string.Equals(baseline.Shortcuts.EffectiveBinding(commandId),
                    draft.Shortcuts.EffectiveBinding(commandId), StringComparison.Ordinal));
    }

    /// <summary>Detaches the baseline from I/O results and active-shortcut callbacks.</summary>
    private static DesktopPreferences ClonePreferences(DesktopPreferences source)
    {
        return new DesktopPreferences
        {
            SchemaVersion = source.SchemaVersion,
            Appearance = source.Appearance,
            Shortcuts = CloneShortcuts(source.Shortcuts),
        };
    }

    /// <summary>Copies editable bindings before another component may activate them.</summary>
    private static DesktopShortcutPreferences CloneShortcuts(DesktopShortcutPreferences source)
    {
        return new DesktopShortcutPreferences
        {
            Bindings = new Dictionary<string, string>(source.Bindings, StringComparer.Ordinal),
        };
    }

    /// <summary>Prevents duplicate edits or commits while an owned operation is in flight.</summary>
    private void SetBusy(bool value)
    {
        if (SetProperty(ref isBusy, value, nameof(IsBusy)))
        {
            NotifyDraftState();
        }
    }

    /// <summary>Notifies the view when a safe editable document becomes available.</summary>
    private void SetReady(bool value)
    {
        if (SetProperty(ref isReady, value, nameof(IsReady)))
        {
            NotifyDraftState();
        }
    }

    /// <summary>Applies asynchronous I/O results to bindings and visual callbacks on the UI thread.</summary>
    private static async Task OnUiThreadAsync(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(action);
    }

    /// <summary>Applies an async result and returns its value on the UI thread.</summary>
    private static async Task<T> OnUiThreadAsync<T>(Func<T> action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            return action();
        }

        return await Dispatcher.UIThread.InvokeAsync(action);
    }

    /// <summary>Describes an I/O category without including the exception's potentially sensitive text.</summary>
    private string FailureCategory(Exception error)
    {
        return error is UnauthorizedAccessException ? text.Get("preferences.denied") : text.Get("preferences.ioFailure");
    }
}
