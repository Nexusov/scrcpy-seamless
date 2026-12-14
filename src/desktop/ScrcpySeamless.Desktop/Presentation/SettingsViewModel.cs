using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using ScrcpySeamless.Core.Options;

namespace ScrcpySeamless.Desktop.Presentation;

/// <summary>A localized category entry backed by an invariant generated category key.</summary>
public sealed class SettingsCategory(string id, string label) : ObservableViewModel
{
    public string Id { get; } = id;
    public string Label { get => label; internal set => SetProperty(ref label, value); }
}

public sealed record UnsupportedOverride(string Id, string RemoveLabel, ICommand RemoveCommand);

/// <summary>Identifies the two result changes that move the visible list to its start.</summary>
public enum SettingsResultsChange { Category, Search }

/// <summary>Selects one settings editor without discarding either detached draft.</summary>
public enum SettingsSection { Mirroring, Desktop, Shortcuts, Updates }

/// <summary>Exposes one generated editable option and its detached draft value.</summary>
public sealed class OptionRowViewModel : ObservableViewModel
{
    private readonly InMemoryOptionDraft draft;
    private readonly PresentationText text;
    private readonly Action onChanged;
    private string textValue = string.Empty;
    private string? choiceValue;
    private bool booleanValue;
    private bool isHelpExpanded;
    private OptionDiagnostic? diagnostic;

    public OptionRowViewModel(
        OptionDescriptor descriptor,
        InMemoryOptionDraft draft,
        PresentationText text,
        Action onChanged)
    {
        Descriptor = descriptor;
        this.draft = draft;
        this.text = text;
        this.onChanged = onChanged;
        IsCompositePort = descriptor.Id == "port";
        IsBoolean = descriptor.ArgumentShape == OptionArgumentShape.None;
        IsChoice = !IsBoolean && descriptor.EnumValues.Count > 0;
        IsText = !IsBoolean && !IsChoice;
        Choices = descriptor.EnumValues;
        ResetCommand = new ActionCommand(Reset);
        LoadValue();
        text.Track(this);
    }

    public OptionDescriptor Descriptor { get; }
    public string Id => Descriptor.Id;
    public string AutomationId => $"option.{Id}";
    public string ValidationAutomationId => $"{AutomationId}.validation";
    public string Label => text.GetOrDefault($"settings.option.{Id}.title", CatalogLabel);
    public string CatalogLabel => text.Get(Descriptor.LabelResourceKey);
    public string OptionName => $"--{Descriptor.LongName}";
    public string OptionDetails => CatalogLabel == Label ? OptionName : $"{CatalogLabel} · {OptionName}";
    public string Description => text.Get(Descriptor.DescriptionResourceKey);
    public string ShortDescription => text.GetOrDefault($"settings.option.{Id}.hint", Description.Split('\n')[0]);
    public string HelpLabel => text.Get("settings.row.help");
    public string ResetLabel => text.Get("settings.row.reset");
    public string OverrideLabel => text.Get("settings.row.override");
    public string PortUnavailableLabel => text.Get("settings.portUnavailable");
    public bool IsCompositePort { get; }
    public bool CanEdit => true;
    public bool IsBoolean { get; }
    public bool IsChoice { get; }
    public bool IsText { get; }
    public bool IsHelpExpanded
    {
        get => isHelpExpanded;
        set => SetProperty(ref isHelpExpanded, value);
    }
    public IReadOnlyList<string> Choices { get; }
    public ICommand ResetCommand { get; }
    public bool HasOverride => draft.TryGet(Id, out _);
    public bool IsOverrideSelected
    {
        get => HasOverride;
        set
        {
            if (value == HasOverride)
            {
                return;
            }

            if (!value)
            {
                draft.Remove(Id);
                LoadValue();
                onChanged();
                return;
            }

            if (IsBoolean)
            {
                draft.SetBoolean(Id, BooleanValue);
            }
            else
            {
                draft.SetText(Id, IsChoice ? ChoiceValue ?? string.Empty : TextValue);
            }

            DraftChanged();
        }
    }
    public string OriginLabel => HasOverride ? string.Empty : text.Get("settings.default");
    public string DefaultLabel => Descriptor.DefaultValue is string value
        ? string.Format(System.Globalization.CultureInfo.InvariantCulture, text.Get("settings.defaultValue"), value)
        : text.Get("settings.defaultUnspecified");
    public string? ValidationMessage => DescribeDiagnostic(diagnostic);
    public bool HasValidation => diagnostic is not null;

    public string TextValue
    {
        get => textValue;
        set
        {
            value ??= string.Empty;

            if (!SetProperty(ref textValue, value))
            {
                return;
            }

            draft.SetText(Id, value);
            DraftChanged();
        }
    }

    public string? ChoiceValue
    {
        get => choiceValue;
        set
        {
            if (!SetProperty(ref choiceValue, value) || value is null)
            {
                return;
            }

            draft.SetText(Id, value);
            DraftChanged();
        }
    }

    public bool BooleanValue
    {
        get => booleanValue;
        set
        {
            if (!SetProperty(ref booleanValue, value))
            {
                return;
            }

            draft.SetBoolean(Id, value);
            DraftChanged();
        }
    }

    /// <summary>Displays a semantic Core diagnostic through a Desktop-owned message.</summary>
    public void SetDiagnostic(OptionDiagnostic? diagnostic)
    {
        if (SetProperty(ref this.diagnostic, diagnostic, nameof(ValidationMessage)))
        {
            OnPropertyChanged(nameof(HasValidation));
        }
    }

    private string? DescribeDiagnostic(OptionDiagnostic? diagnostic)
    {
        if (diagnostic?.Code == OptionDiagnosticCode.InvalidValue &&
            Descriptor.Minimum is decimal minimum && Descriptor.Maximum is decimal maximum)
        {
            string rangeKey = Descriptor.ArgumentHint is null ? "settings.validation.range" : "settings.validation.rangeUnit";
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                text.Get(rangeKey), minimum, maximum, Descriptor.ArgumentHint);
        }

        return diagnostic is null ? null : text.Get(diagnostic.Code switch
        {
            OptionDiagnosticCode.InvalidValue => "settings.validation.invalid",
            OptionDiagnosticCode.InvalidValueType => "settings.validation.type",
            OptionDiagnosticCode.MissingArgument => "settings.validation.required",
            OptionDiagnosticCode.MissingRequirement => "settings.validation.requirement",
            OptionDiagnosticCode.Conflict => "settings.validation.conflict",
            OptionDiagnosticCode.RuleViolation when diagnostic.RuleId == "hardware-decoder-codec" => "settings.validation.decoder",
            OptionDiagnosticCode.RuleViolation => "settings.validation.rule",
            _ => "settings.validation.unsupported",
        });
    }

    /// <summary>Refreshes the editor after an in-memory reset without generating a new override.</summary>
    public void LoadValue()
    {
        JsonElement value = draft.TryGet(Id, out JsonElement stored) ? stored : default;
        textValue = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
        choiceValue = IsChoice && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        booleanValue = value.ValueKind == JsonValueKind.Undefined
            ? Descriptor.DefaultValue == "true"
            : value.ValueKind == JsonValueKind.True;
        OnPropertyChanged(nameof(TextValue));
        OnPropertyChanged(nameof(ChoiceValue));
        OnPropertyChanged(nameof(BooleanValue));
        OnPropertyChanged(nameof(HasOverride));
        OnPropertyChanged(nameof(IsOverrideSelected));
        OnPropertyChanged(nameof(OriginLabel));
    }

    /// <summary>Removes only this option's draft override.</summary>
    private void Reset()
    {
        draft.Remove(Id);
        LoadValue();
        onChanged();
    }

    /// <summary>Notifies parent validation and origin presentation after an edit.</summary>
    private void DraftChanged()
    {
        OnPropertyChanged(nameof(HasOverride));
        OnPropertyChanged(nameof(IsOverrideSelected));
        OnPropertyChanged(nameof(OriginLabel));
        onChanged();
    }
}

/// <summary>Filters the generated catalogue and validates an isolated global-settings draft.</summary>
public sealed class SettingsViewModel : ObservableViewModel
{
    private readonly InMemoryOptionDraft draft;
    private readonly PresentationText text;
    private readonly IReadOnlyList<OptionRowViewModel> allRows;
    private string searchText = string.Empty;
    private string activeSearchGesture = SettingsShortcuts.FocusSearch.ToString();
    private SettingsCategory? selectedCategory;
    private SettingsSection selectedSection = SettingsSection.Mirroring;

    public SettingsViewModel(PresentationText text, InMemoryOptionDraft draft, bool isPreview = true)
    {
        this.draft = draft;
        this.text = text;
        IsPreview = isPreview;
        Categories = Array.AsReadOnly(new[] { new SettingsCategory("all", text.Get("settings.all")) }
            .Concat(GeneratedOptionCatalog.All
                .Where(option => option.Classification == OptionClassification.Editable)
                .Select(option => option.Category)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(category => category, StringComparer.Ordinal)
                .Select(category => new SettingsCategory(category, text.Get($"settings.category.{category}"))))
            .ToArray());
        allRows = GeneratedOptionCatalog.All
            .Where(option => option.Classification == OptionClassification.Editable && option.Id != NativeShortcutBindings.OptionId)
            .Select(option => new OptionRowViewModel(option, draft, text, Validate))
            .ToArray();
        VisibleRows = [];
        ResetDraftCommand = new ActionCommand(ResetDraft);
        ShowMirroringCommand = new ActionCommand(() => SelectedSection = SettingsSection.Mirroring);
        ShowDesktopCommand = new ActionCommand(() => SelectedSection = SettingsSection.Desktop);
        ShowShortcutsCommand = new ActionCommand(() => SelectedSection = SettingsSection.Shortcuts);
        ShowUpdatesCommand = new ActionCommand(() => SelectedSection = SettingsSection.Updates);
        ShowShortcutModifierCommand = new ActionCommand(ShowShortcutModifier);
        ShortcutReference = new NativeShortcutReference(text);
        ShortcutEditor = new NativeShortcutEditor(draft, text, Validate);
        SelectedCategory = Categories[0];
        Validate();
        text.Track(this);
    }

    public bool IsPreview { get; }
    public bool IsPersistent => !IsPreview;
    public ConfigurationWorkspaceViewModel? Configuration { get; private set; }
    public DesktopPreferencesViewModel? Preferences { get; private set; }
    public ReleaseCheckViewModel? Releases { get; private set; }
    public bool HasReleaseChecks => Releases is not null;
    public string? ConfigurationPath { get; private set; }
    public string MirroringSectionLabel => text.Get("settings.section.mirroring");
    public string DesktopSectionLabel => text.Get("settings.section.desktop");
    public string ShortcutsSectionLabel => text.Get("settings.section.shortcuts");
    public string UpdatesSectionLabel => text.Get("releaseCheck.title");
    public NativeShortcutReference ShortcutReference { get; }
    public NativeShortcutEditor ShortcutEditor { get; }
    public string ConfigurationApplyLabel => text.Get("settings.configuration.apply");
    public string ConfigurationCancelLabel => text.Get("settings.configuration.cancel");
    public string ConfigurationReloadLabel => text.Get(Configuration?.ReloadRequiresDiscard == true
        ? "settings.configuration.discardAndReload"
        : "settings.configuration.reload");
    public string MigrationPrepareLabel => text.Get("settings.migration.prepare");
    public string MigrationCommitLabel => text.Get("settings.migration.commit");
    public string MigrationCancelLabel => text.Get("settings.migration.cancel");
    public ICommand ShowMirroringCommand { get; }
    public ICommand ShowDesktopCommand { get; }
    public ICommand ShowShortcutsCommand { get; }
    public ICommand ShowUpdatesCommand { get; }
    public ICommand ShowShortcutModifierCommand { get; }
    public SettingsSection SelectedSection
    {
        get => selectedSection;
        private set
        {
            if (!SetProperty(ref selectedSection, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsMirroringSection));
            OnPropertyChanged(nameof(IsDesktopSection));
            OnPropertyChanged(nameof(IsShortcutsSection));
            OnPropertyChanged(nameof(IsUpdatesSection));
            OnPropertyChanged(nameof(ShowResetDraftButton));
        }
    }
    public bool IsMirroringSection => SelectedSection == SettingsSection.Mirroring;
    public bool IsDesktopSection => SelectedSection == SettingsSection.Desktop;
    public bool IsShortcutsSection => SelectedSection == SettingsSection.Shortcuts;
    public bool IsUpdatesSection => SelectedSection == SettingsSection.Updates;
    public bool ShowResetDraftButton => IsPreview && !IsShortcutsSection;
    public bool IsOptionEditorAvailable => IsPreview || Configuration?.CanEdit == true;

    internal void AttachReleases(ReleaseCheckViewModel releases)
    {
        Releases = releases;
        OnPropertyChanged(nameof(Releases));
        OnPropertyChanged(nameof(HasReleaseChecks));
    }

    public string ConfigurationStatusMessage
    {
        get
        {
            if (Configuration is null)
            {
                return string.Empty;
            }

            // The separate profile editor must be staged or cancelled before Settings Apply or Reload.
            if (Configuration.HasPendingProfileEdit && !Configuration.HasError)
            {
                return text.Get("settings.configuration.pendingProfileEdit");
            }

            if (Configuration.ReloadBlockedByUnsavedChanges && !Configuration.HasError &&
                Configuration.LastApplyResult is null)
            {
                return text.Get("settings.configuration.pendingDraft");
            }

            string? migrationKey = Configuration.LastMigrationResult?.Status switch
            {
                Infrastructure.Configuration.LegacyMigrationStatus.NoLegacyData => "settings.migration.noLegacy",
                Infrastructure.Configuration.LegacyMigrationStatus.AlreadyV2 => "settings.migration.alreadyV2",
                Infrastructure.Configuration.LegacyMigrationStatus.InvalidV2 => "settings.migration.invalidV2",
                Infrastructure.Configuration.LegacyMigrationStatus.InvalidLegacy => "settings.migration.invalidLegacy",
                Infrastructure.Configuration.LegacyMigrationStatus.LegacyChanged => "settings.migration.legacyChanged",
                Infrastructure.Configuration.LegacyMigrationStatus.Busy => "settings.migration.busy",
                Infrastructure.Configuration.LegacyMigrationStatus.RevisionConflict => "settings.migration.conflict",
                _ => Configuration.LastMigrationResult?.ErrorKind is not null
                    ? "settings.migration.failure"
                    : null,
            };

            if (migrationKey is not null)
            {
                return $"{text.Get(migrationKey)} {ConfigurationPath}";
            }

            string key = Configuration.LastApplyResult?.Status switch
            {
                Infrastructure.Configuration.ConfigurationSessionApplyStatus.RevisionConflict => "settings.configuration.conflict",
                Infrastructure.Configuration.ConfigurationSessionApplyStatus.Invalid => "settings.configuration.invalidDraft",
                Infrastructure.Configuration.ConfigurationSessionApplyStatus.IoError => "settings.configuration.writeFailure",
                Infrastructure.Configuration.ConfigurationSessionApplyStatus.Busy => "settings.configuration.busy",
                Infrastructure.Configuration.ConfigurationSessionApplyStatus.Applied => "settings.configuration.saved",
                _ => Configuration.Status switch
                {
                    ConfigurationWorkspaceStatus.Loading => "settings.configuration.loading",
                    ConfigurationWorkspaceStatus.Missing => "settings.configuration.missing",
                    ConfigurationWorkspaceStatus.Ready => "settings.configuration.ready",
                    ConfigurationWorkspaceStatus.Invalid => "settings.configuration.invalidFile",
                    ConfigurationWorkspaceStatus.Inaccessible => "settings.configuration.readFailure",
                    _ => "settings.configuration.loading",
                },
            };
            return Configuration.HasError ? $"{text.Get(key)} {ConfigurationPath}" : text.Get(key);
        }
    }
    public string MigrationSummaryMessage => Configuration?.MigrationSummary is { } summary
        ? string.Format(System.Globalization.CultureInfo.InvariantCulture, text.Get("settings.migration.summary"),
            summary.ProfileCount, summary.OptionOverrideCount)
        : string.Empty;
    public string Title => text.Get(IsPreview ? "settings.title" : "settings.title.normal");
    public string Subtitle => text.Get(IsPreview ? "settings.subtitle" : "settings.subtitle.normal");
    public string SearchLabel => text.Get("settings.search");
    public string SearchWatermark => text.Get("settings.searchWatermark");
    public string ShortcutHelp => activeSearchGesture.Length == 0
        ? text.Get("settings.shortcut.unbound")
        : $"{activeSearchGesture}: {text.Get(SettingsShortcuts.FocusSearchHelpKey)}";
    public string CategoriesLabel => text.Get("settings.categories");
    public string EmptyLabel => text.Get("settings.noResults");
    public string ResetLabel => text.Get("settings.reset");
    public string ResetRowLabel => text.Get("settings.row.reset");
    public string PortUnavailableLabel => text.Get("settings.portUnavailable");
    public IReadOnlyList<SettingsCategory> Categories { get; }
    public IReadOnlyList<UnsupportedOverride> UnsupportedOverrides { get; private set; } = [];
    internal IReadOnlyList<OptionRowViewModel> SearchableOptions => allRows;
    public ObservableCollection<OptionRowViewModel> VisibleRows { get; }
    public ICommand ResetDraftCommand { get; }
    public int VisibleCount => VisibleRows.Count;
    public bool HasNoResults => VisibleCount == 0;
    public IReadOnlyDictionary<string, JsonElement> DraftValues => draft.Values;
    public event Action<SettingsResultsChange>? ResultsChanged;

    internal override void RefreshLanguage()
    {
        // Keep category instances stable for the list and compact selector's two-way bindings.
        foreach (SettingsCategory category in Categories)
        {
            category.Label = text.Get(category.Id == "all" ? "settings.all" : $"settings.category.{category.Id}");
        }

        UnsupportedOverrides = UnsupportedOverrides.Select(item => item with
        {
            RemoveLabel = FormatRemoveLabel(item.Id),
        }).ToArray();

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            Filter();
        }

        base.RefreshLanguage();
    }

    private string FormatRemoveLabel(string id) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, text.Get("settings.removeUnsupported"), id);

    /// <summary>Attaches real save groups only after the normal composition selected an explicit data root.</summary>
    public void AttachPersistence(ConfigurationWorkspaceViewModel configuration,
        DesktopPreferencesViewModel preferences, string configurationPath)
    {
        Configuration = configuration;
        Preferences = preferences;
        ConfigurationPath = configurationPath;
        configuration.DraftReplaced += () => RefreshValues(draft.Values);
        configuration.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ConfigurationStatusMessage));
            OnPropertyChanged(nameof(ConfigurationReloadLabel));
            OnPropertyChanged(nameof(MigrationSummaryMessage));
            OnPropertyChanged(nameof(IsOptionEditorAvailable));
        };
        OnPropertyChanged(nameof(Configuration));
        OnPropertyChanged(nameof(Preferences));
        OnPropertyChanged(nameof(ConfigurationStatusMessage));
        OnPropertyChanged(nameof(IsOptionEditorAvailable));
    }

    /// <summary>Keeps visible help aligned with the last committed local command binding.</summary>
    public void SetActiveShortcutHelp(string gesture)
    {
        SetProperty(ref activeSearchGesture, gesture, nameof(ShortcutHelp));
    }

    /// <summary>Opens the existing generated modifier option without changing its draft value.</summary>
    private void ShowShortcutModifier()
    {
        SelectedSection = SettingsSection.Mirroring;
        SelectedCategory = Categories.First(category => category.Id == "Control");
        SearchText = "shortcut-mod";
    }

    /// <summary>Loads a detached persisted snapshot without changing the active search or category.</summary>
    public void RefreshValues(IReadOnlyDictionary<string, JsonElement> values)
    {
        draft.Replace(values);
        ShortcutEditor.Reload();

        foreach (OptionRowViewModel row in allRows)
        {
            row.LoadValue();
        }

        Validate();
    }

    public string SearchText
    {
        get => searchText;
        set
        {
            if (SetProperty(ref searchText, value ?? string.Empty))
            {
                Filter();
                ResultsChanged?.Invoke(SettingsResultsChange.Search);
            }
        }
    }

    public SettingsCategory? SelectedCategory
    {
        get => selectedCategory;
        set
        {
            if (SetProperty(ref selectedCategory, value))
            {
                Filter();
                ResultsChanged?.Invoke(SettingsResultsChange.Category);
            }
        }
    }

    /// <summary>Validates the entire detached draft using Core rules.</summary>
    private void Validate()
    {
        OptionSelectionResult result = draft.Validate();
        var unsupported = result.Diagnostics
            .Where(issue => issue.Code is OptionDiagnosticCode.UnknownOption or OptionDiagnosticCode.NotEditable)
            .Select(issue => issue.OptionId).ToArray();

        if (!unsupported.SequenceEqual(UnsupportedOverrides.Select(item => item.Id)))
        {
            UnsupportedOverrides = unsupported.Select(id => new UnsupportedOverride(id,
                FormatRemoveLabel(id),
                new ActionCommand(() =>
                {
                    draft.Remove(id);
                    Validate();
                }))).ToArray();
            OnPropertyChanged(nameof(UnsupportedOverrides));
        }

        foreach (OptionRowViewModel row in allRows)
        {
            row.SetDiagnostic(result.Diagnostics.FirstOrDefault(issue => issue.OptionId == row.Id));
        }
    }

    /// <summary>Filters localized labels and descriptions without changing draft values.</summary>
    private void Filter()
    {
        string query = SearchText.Trim();
        string? category = SelectedCategory?.Id;
        IEnumerable<OptionRowViewModel> matches = allRows.Where(row =>
            (category is null or "all" || row.Descriptor.Category == category) &&
            (query.Length == 0 || row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.CatalogLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.ShortDescription.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.OptionName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.Id.Contains(query, StringComparison.OrdinalIgnoreCase)));

        if (category is null or "all" && query.Length == 0)
        {
            matches = matches.OrderBy(row => row.Id switch
            {
                "max-size" => 0,
                "max-fps" => 1,
                "no-audio-playback" => 2,
                "clipboard-sync-on-copy" => 3,
                "always-on-top" => 4,
                _ => 5,
            });
        }

        VisibleRows.Clear();

        foreach (OptionRowViewModel row in matches)
        {
            VisibleRows.Add(row);
        }

        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(HasNoResults));
    }

    /// <summary>Discards all preview edits and restores the unmodified catalogue view.</summary>
    private void ResetDraft()
    {
        draft.Reset();
        ShortcutEditor.Reload();

        foreach (OptionRowViewModel row in allRows)
        {
            row.LoadValue();
        }

        Validate();
    }
}
