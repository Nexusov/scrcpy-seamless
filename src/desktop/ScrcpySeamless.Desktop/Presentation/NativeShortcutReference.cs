using ScrcpySeamless.Core.Options;

namespace ScrcpySeamless.Desktop.Presentation;

/// <summary>One documented native mirror gesture; it never executes an action.</summary>
public sealed record NativeShortcutRow(string Action, string Gesture, string Condition)
{
    public bool HasCondition => Condition.Length > 0;
}

/// <summary>A compact group of native gestures for the focused mirror window.</summary>
public sealed record NativeShortcutGroup(string Title, IReadOnlyList<NativeShortcutRow> Rows);

/// <summary>Presentation reference checked against the bundled Seamless native input handler.</summary>
public sealed class NativeShortcutReference : ObservableViewModel
{
    private readonly PresentationText text;
    private sealed record ShortcutSpec(string Action, string Gesture, string? Condition = null);
    private sealed record GroupSpec(string Title, ShortcutSpec[] Rows);

    // Mouse gestures retain their independent native mouse-bind contract.
    private static readonly GroupSpec[] Source =
    [
        new("mouse",
        [
            new("mouseHome", "Middle-click", "defaultMouse"),
            new("mouseBack", "Right-click", "rightMouse"),
            new("mouseRecent", "Fourth mouse button", "defaultMouse"),
            new("mouseNotifications", "Fifth mouse button", "defaultMouse"),
            new("mouseSettings", "Double-click fifth mouse button", "defaultMouse"),
            new("pinch", "Ctrl+click and drag", "gesture"),
            new("tiltVertical", "Shift+click and drag", "gesture"),
            new("tiltHorizontal", "Ctrl+Shift+click and drag", "gesture"),
            new("installApk", "Drop an APK file", "fileDrop"),
            new("pushFile", "Drop a non-APK file", "fileDrop"),
        ]),
    ];

    /// <summary>Resolves native reference copy from Desktop-owned resources without starting adapters.</summary>
    public NativeShortcutReference(PresentationText text)
    {
        this.text = text;
        Groups = BuildGroups();
        text.Track(this);
    }

    internal override void RefreshLanguage()
    {
        Groups = BuildGroups();
        base.RefreshLanguage();
    }

    private IReadOnlyList<NativeShortcutGroup> BuildGroups()
    {
        IEnumerable<NativeShortcutGroup> keyboard = GeneratedNativeShortcutCatalog.Actions.GroupBy(action => action.Group)
            .Select(group => new NativeShortcutGroup(text.Get($"shortcuts.group.{group.Key}"),
                Array.AsReadOnly(group.Select(action => new NativeShortcutRow(text.Get($"shortcuts.action.{action.Id}"),
                    action.Tap == 2 ? text.Get("shortcuts.editor.doubleTap") : string.Join(" · ", action.DefaultGestures),
                    action.Condition.Length == 0 ? string.Empty : text.Get($"shortcuts.condition.{action.Condition}"))).ToArray())));
        return Array.AsReadOnly(keyboard.Concat(Source.Select(group =>
            new NativeShortcutGroup(text.Get($"shortcuts.group.{group.Title}"),
                Array.AsReadOnly(group.Rows.Select(row =>
                    new NativeShortcutRow(text.Get($"shortcuts.action.{row.Action}"), row.Gesture,
                        row.Condition is null ? string.Empty : text.Get($"shortcuts.condition.{row.Condition}")))
                    .ToArray()))))
            .ToArray());
    }

    public string Title => text.Get("shortcuts.title");
    public string Subtitle => text.Get("shortcuts.subtitle");
    public string ControlCenterTitle => text.Get("shortcuts.controlCenter.title");
    public string ControlCenterDescription => text.Get("shortcuts.controlCenter.description");
    public string EditControlCenterLabel => text.Get("shortcuts.controlCenter.edit");
    public string MirrorTitle => text.Get("shortcuts.mirror.title");
    public string MirrorDescription => text.Get("shortcuts.mirror.description");
    public string ModifierLegend => text.Get("shortcuts.modifier.legend");
    public string ModifierOptionLabel => text.Get("shortcuts.modifier.option");
    public string ReadOnlyNote => text.Get("shortcuts.readOnly");
    public IReadOnlyList<NativeShortcutGroup> Groups { get; private set; }
}
