using System.Text.RegularExpressions;
using System.Text.Json;
using ScrcpySeamless.Core.Options;

namespace ScrcpySeamless.Desktop.Presentation;

/// <summary>Resolves Desktop-owned UI and generated option text by stable resource key.</summary>
public sealed class PresentationText
{
    private const int SubscriberSweepInterval = 128;
    private const int MaxTranslationLength = 4096;
    private const string UiResource = "ScrcpySeamless.Desktop.Resources.Ui.en.json";
    private const string OptionResource = "ScrcpySeamless.Desktop.Resources.Options.GeneratedOptionResources.en.json";
    private static readonly IReadOnlyDictionary<string, string> English = LoadEnglish();
    private readonly List<WeakReference<ObservableViewModel>> subscribers = [];
    private IReadOnlyDictionary<string, string> values = English;

    public PresentationText(IReadOnlyDictionary<string, string>? replacements = null)
    {
        if (replacements is not null)
        {
            var resolved = new Dictionary<string, string>(English);

            foreach ((string key, string value) in replacements)
            {
                resolved[key] = value;
            }

            values = resolved;
        }
    }

    private static IReadOnlyDictionary<string, string> LoadEnglish()
    {
        Dictionary<string, string> resolved = new(StringComparer.Ordinal);
        LoadResource(UiResource, resolved);
        LoadResource(OptionResource, resolved);
        UseShortcutLabels(resolved);
        return resolved;
    }

    // Session and editor rows may disappear long before the shell does.
    internal void Track(ObservableViewModel target)
    {
        if (subscribers.Count % SubscriberSweepInterval == 0)
        {
            subscribers.RemoveAll(item => !item.TryGetTarget(out _));
        }

        subscribers.Add(new(target));
    }

    internal string ActiveLocale { get; private set; } = "en";

    internal void ApplyLanguage(string locale, IReadOnlyDictionary<string, string>? translations)
    {
        ActiveLocale = locale;
        values = translations ?? English;

        foreach (var subscription in subscribers.ToArray())
        {
            if (subscription.TryGetTarget(out var viewModel))
            {
                viewModel.RefreshLanguage();
            }
        }
    }

    internal static bool TryReadPack(byte[] bytes, string locale, out IReadOnlyDictionary<string, string>? messages)
    {
        messages = null;

        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 3 });
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3 ||
                !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out int number) || number != 1 ||
                !root.TryGetProperty("locale", out var id) || id.ValueKind != JsonValueKind.String ||
                id.GetString() != locale || !root.TryGetProperty("messages", out var content) ||
                content.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            Dictionary<string, string> translated = new(StringComparer.Ordinal);

            foreach (var entry in content.EnumerateObject())
            {
                if (!English.TryGetValue(entry.Name, out string? original) || entry.Value.ValueKind != JsonValueKind.String ||
                    entry.Value.GetString() is not { } value || string.IsNullOrWhiteSpace(value) || value.Length > MaxTranslationLength ||
                    value.Any(c => char.IsControl(c) && c is not ('\n' or '\t' or '\r')) ||
                    !Fields(original).SequenceEqual(Fields(value)) || !translated.TryAdd(entry.Name, value))
                {
                    return false;
                }
            }

            if (!translated.Keys.Any(key => key.StartsWith("options.vd-name.", StringComparison.Ordinal)))
            {
                AddVirtualDisplayName(locale, translated);
            }

            // Older pinned packs lack complete groups. Never repair partial downloads.
            if (!CompleteGroup("tools.", "LaunchTools") || !CompleteGroup("panel.", "MirrorControls") ||
                !CompleteGroup("linux.", "LinuxDesktop") ||
                !CompleteGroup("launchUi.", "LaunchUi") ||
                !CompleteGroup("devices.live.codeVisibility.", "PairingVisibility") ||
                !CompleteGroup("devices.flow.", "WifiGuide") ||
                !CompleteGroup("profiles.transport.manual", "TransportModes",
                    ["profiles.transport", "profiles.transport.automatic", "profiles.transport.usb",
                     "profiles.transport.network", "doctor.single", "doctor.matched"]))
            {
                return false;
            }

            bool CompleteGroup(string prefix, string resource, string[]? replacedKeys = null)
            {
                if (translated.Keys.Any(key => key.StartsWith(prefix, StringComparison.Ordinal)))
                {
                    return true;
                }

                using var additions = ReadResource($"ScrcpySeamless.Desktop.Resources.Options.{resource}.json");

                if (!additions.RootElement.TryGetProperty(locale, out var fields))
                {
                    return false;
                }

                // Former transport preferences are now modes. Require the complete old set before replacing it.
                foreach (string key in replacedKeys ?? [])
                {
                    if (!translated.Remove(key))
                    {
                        return false;
                    }
                }

                foreach (var field in fields.EnumerateObject())
                {
                    if (!translated.TryAdd(field.Name, field.Value.GetString()!))
                    {
                        return false;
                    }
                }

                return true;
            }

            if (translated.Count != English.Count || translated["app.title"] != English["app.title"])
            {
                return false;
            }

            UseShortcutLabels(translated);
            messages = translated;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }

        static IEnumerable<string> Fields(string value) =>
            Regex.Matches(value, @"\{[^{}]*\}|[{}]").Select(match => match.Value).Order(StringComparer.Ordinal);
    }

    // Pinned packs and generated help still use the logical modifier token.
    private static void UseShortcutLabels(Dictionary<string, string> messages)
    {
        foreach (string key in messages.Keys)
        {
            if (key.StartsWith("shortcuts.", StringComparison.Ordinal) ||
                key is "panel.hide" or "settings.option.shortcut-mod.title" or "options.keyboard.description"
                    or "options.legacy-paste.description" or "options.print-fps.description")
            {
                messages[key] = messages[key].Replace("MOD", "ALT", StringComparison.Ordinal);
            }
        }
    }

    internal string DefaultShortcut(NativeShortcutDefinition action) => action.Tap == 2
        ? Get("shortcuts.editor.doubleTap")
        : string.Join(" · ", action.DefaultGestures).Replace("MOD+", "ALT+", StringComparison.Ordinal);

    /// <summary>Returns the requested presentation string or fails for a missing key.</summary>
    public string Get(string key)
    {
        if (OperatingSystem.IsLinux())
        {
            key = key switch
            {
                "releaseCheck.installUnavailable" => "linux.installUnavailable",
                "devices.machine.focusApplied" => "linux.focusApplied",
                "tools.ocrFailed" => "linux.noText",
                _ => key,
            };
        }

        return values.TryGetValue(key, out string? value)
            ? value
            : throw new KeyNotFoundException($"Missing Desktop text resource: {key}");
    }

    internal IReadOnlyDictionary<string, string> PanelLabels() => values
        .Where(pair => pair.Key.StartsWith("panel.", StringComparison.Ordinal))
        .ToDictionary(pair => pair.Key["panel.".Length..], pair => pair.Value);

    internal string GetOrDefault(string key, string fallback) => values.GetValueOrDefault(key, fallback);

    // The pinned v1 packs predate --vd-name. A partial set of keys must still fail validation.
    private static void AddVirtualDisplayName(string locale, Dictionary<string, string> destination)
    {
        using var names = ReadResource("ScrcpySeamless.Desktop.Resources.Options.VirtualDisplayName.json");

        if (names.RootElement.TryGetProperty(locale, out var fields))
        {
            foreach (var field in fields.EnumerateObject())
            {
                destination.Add($"options.vd-name.{field.Name}", field.Value.GetString()
                    ?? throw new InvalidOperationException($"Missing display name text for {locale}."));
            }
        }
    }

    private static JsonDocument ReadResource(string name)
    {
        using Stream stream = typeof(PresentationText).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded resource: {name}");
        return JsonDocument.Parse(stream);
    }

    /// <summary>Loads one embedded flat JSON resource without changing generated files.</summary>
    private static void LoadResource(string name, Dictionary<string, string> destination)
    {
        using JsonDocument document = ReadResource(name);

        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            destination.Add(property.Name, property.Value.GetString()
                ?? throw new InvalidOperationException($"Resource {property.Name} is not text."));
        }
    }
}

public class LocalizedChoice : ObservableViewModel
{
    private readonly PresentationText text;
    private readonly string key;

    internal LocalizedChoice(PresentationText text, string key)
    {
        this.text = text;
        this.key = key;
        text.Track(this);
    }

    public string Label => text.Get(key);
}
