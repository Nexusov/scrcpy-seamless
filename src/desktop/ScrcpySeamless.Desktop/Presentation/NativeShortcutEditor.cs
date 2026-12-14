using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using ScrcpySeamless.Core.Options;

namespace ScrcpySeamless.Desktop.Presentation;

/// <summary>Edits one invocation option in the existing detached configuration draft.</summary>
public sealed class NativeShortcutEditor : ObservableViewModel
{
    private readonly InMemoryOptionDraft draft;
    private readonly PresentationText text;
    private readonly Action changed;
    private bool loading;
    private bool canEdit;
    private string? invalidActions;

    public NativeShortcutEditor(InMemoryOptionDraft draft, PresentationText text, Action changed)
    {
        this.draft = draft;
        this.text = text;
        this.changed = changed;
        Rows = Array.AsReadOnly(GeneratedNativeShortcutCatalog.Actions
            .Select(action => new NativeShortcutEditorRow(action, text, Save)).ToArray());
        ResetCommand = new ActionCommand(() =>
        {
            draft.Remove(NativeShortcutBindings.OptionId);
            Reload();
            changed();
        });
        Reload();
        text.Track(this);
    }

    public IReadOnlyList<NativeShortcutEditorRow> Rows { get; }
    public ICommand ResetCommand { get; }
    public string Help => text.Get("shortcuts.editor.help");
    public string ResetLabel => text.Get("shortcuts.editor.resetAll");
    public string ValidationMessage => !CanEdit
        ? text.Get("shortcuts.editor.invalidStored")
        : invalidActions is null ? string.Empty : $"{text.Get("shortcuts.editor.invalid")} {invalidActions}".TrimEnd();
    public bool HasValidation => !CanEdit || invalidActions is not null;
    public bool CanEdit { get => canEdit; private set => SetProperty(ref canEdit, value); }

    /// <summary>Reload never repairs or discards malformed persisted bindings implicitly.</summary>
    public void Reload()
    {
        loading = true;
        string raw = "{}";
        bool stringValue = !draft.TryGet(NativeShortcutBindings.OptionId, out JsonElement value)
            || value.ValueKind == JsonValueKind.String;

        if (value.ValueKind == JsonValueKind.String)
        {
            raw = value.GetString()!;
        }
        CanEdit = stringValue && NativeShortcutBindings.TryParse(raw, out _);
        SetValidation(null);
        Dictionary<string, string> overrides = CanEdit
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(raw)! : [];

        foreach (NativeShortcutEditorRow row in Rows)
        {
            row.Load(overrides.TryGetValue(row.Id, out string? gesture) ? gesture : null);
        }
        loading = false;
    }

    private void Save()
    {
        if (loading || !CanEdit)
        {
            return;
        }
        Dictionary<string, string?> overrides = new(StringComparer.Ordinal);

        foreach (NativeShortcutEditorRow row in Rows)
        {
            if (row.IsCustom || row.IsDisabled)
            {
                overrides.Add(row.Id, row.IsDisabled ? string.Empty : row.StoredGesture);
            }
        }

        if (overrides.Count == 0)
        {
            draft.Remove(NativeShortcutBindings.OptionId);
            SetValidation(null);
            changed();
            return;
        }
        string raw = JsonSerializer.Serialize(overrides);
        bool valid = NativeShortcutBindings.TryParse(raw, out _, out IReadOnlyList<NativeShortcutBindingIssue> issues);

        if (!valid)
        {
            string actions = string.Join(", ", issues.Select(issue => issue.ActionId).Where(id => id.Length != 0).Distinct());
            SetValidation(actions);
        }
        else
        {
            SetValidation(null);
        }
        // Invalid text stays in this detached draft so Apply's Core validation can reject it.
        draft.SetText(NativeShortcutBindings.OptionId, raw);
        changed();
    }

    private void SetValidation(string? actions)
    {
        invalidActions = actions;
        OnPropertyChanged(nameof(ValidationMessage));
        OnPropertyChanged(nameof(HasValidation));
    }
}

/// <summary>Default retains aliases; a custom gesture replaces them; disabled emits no binding.</summary>
public sealed class NativeShortcutEditorRow : ObservableViewModel
{
    private readonly Action changed;
    private readonly NativeShortcutDefinition action;
    private readonly PresentationText text;
    private const int DefaultIndex = 0;
    private const int CustomIndex = 1;
    private const int DisabledIndex = 2;
    private ReadOnlyCollection<string> modes;
    private int modeIndex;
    private string gesture = string.Empty;

    public NativeShortcutEditorRow(NativeShortcutDefinition action, PresentationText text, Action changed)
    {
        this.changed = changed;
        this.action = action;
        this.text = text;
        modes = GetModes();
        text.Track(this);
    }

    private ReadOnlyCollection<string> GetModes() => Array.AsReadOnly(new[]
    {
        text.Get("shortcuts.editor.default"),
        text.Get("shortcuts.editor.custom"),
        text.Get("shortcuts.editor.disabled"),
    });

    internal override void RefreshLanguage()
    {
        modes = GetModes();
        base.RefreshLanguage();
        OnPropertyChanged(nameof(ModeIndex));
    }

    public string Id => action.Id;
    public string Action => text.Get($"shortcuts.action.{Id}");
    public string Condition => action.Condition.Length == 0 ? string.Empty : text.Get($"shortcuts.condition.{action.Condition}");
    public string DefaultGesture => text.DefaultShortcut(action);
    public IReadOnlyList<string> Modes => modes;
    public string ModeLabel => text.Get("shortcuts.editor.mode");
    public string GestureLabel => text.Get("shortcuts.editor.gesture");
    public string ModeAutomationId => $"shortcut.{Id}.mode";
    public string GestureAutomationId => $"shortcut.{Id}.gesture";
    public string ModeAccessibleName => $"{Action}: {ModeLabel}";
    public string GestureAccessibleName => $"{Action}: {GestureLabel}";
    public bool IsCustom => ModeIndex == CustomIndex;
    public bool IsDisabled => ModeIndex == DisabledIndex;
    public string Mode
    {
        get => Modes[ModeIndex];
        set => ModeIndex = modes.IndexOf(value);
    }

    // The ComboBox edits an invariant index, even when two translated labels coincide.
    public int ModeIndex
    {
        get => modeIndex;
        set
        {
            if (value < 0 || value >= Modes.Count || !SetProperty(ref modeIndex, value))
            {
                return;
            }

            OnPropertyChanged(nameof(Mode));
            OnPropertyChanged(nameof(IsCustom));
            OnPropertyChanged(nameof(IsDisabled));
            changed();
        }
    }
    // The configuration and native parser use MOD even when the editor displays ALT.
    internal string? StoredGesture => gesture.Length == 0 ? null :
        gesture.StartsWith("ALT+", StringComparison.OrdinalIgnoreCase) ? "MOD+" + gesture[4..] : gesture;

    public string Gesture
    {
        get => gesture;
        set
        {
            string label = value?.StartsWith("MOD+", StringComparison.Ordinal) == true
                ? "ALT+" + value[4..] : value ?? string.Empty;

            if (SetProperty(ref gesture, label))
            {
                changed();
            }
        }
    }

    internal void Load(string? value)
    {
        Gesture = value ?? string.Empty;
        ModeIndex = value is null ? DefaultIndex : value.Length == 0 ? DisabledIndex : CustomIndex;
    }
}
