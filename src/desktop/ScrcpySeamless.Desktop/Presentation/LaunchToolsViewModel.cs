using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Infrastructure.Adb;
using ScrcpySeamless.Infrastructure.Runtime;

namespace ScrcpySeamless.Desktop.Presentation;

internal sealed record LaunchSummary(string? AppName, int Preset, bool HasPlayback, bool Sound)
{
    internal static bool PlaysAudio(MirroringPreferences? preferences)
    {
        bool Enabled(string option) => preferences?.Options.GetValueOrDefault(option).ValueKind == JsonValueKind.True;
        return !Enabled("no-audio") && !Enabled("no-audio-playback") && !Enabled("no-playback");
    }
}

internal sealed record LaunchChoice(string? Package, bool Separate, int Preset, bool AppAudio = false,
    bool? Sound = null)
{
    internal string? AudioPackage => AppAudio ? Package : null;
    internal bool StartMuted => Preset == 2 || Sound == false;

    internal ConfigurationV2 Apply(ConfigurationV2 source)
    {
        Dictionary<string, JsonElement> options = new(source.Mirroring.Options);

        if (Package is not null)
        {
            options["start-app"] = JsonSerializer.SerializeToElement(Package);

            if (Separate)
            {
                options.TryAdd("new-display", JsonSerializer.SerializeToElement(""));
            }
            else
            {
                options.Remove("new-display");
                options.Remove("flex-display");
                options.Remove("vd-name");
            }
        }

        if (Sound == true || AudioPackage is not null)
        {
            options.Remove("no-audio");
            options.Remove("no-audio-playback");

            // --no-playback suppresses both outputs. Only re-enable audio.
            if (options.Remove("no-playback", out var playback) && playback.ValueKind == JsonValueKind.True)
            {
                options["no-video-playback"] = playback;
            }
        }

        if (AudioPackage is not null)
        {
            Set("audio-source", "playback");
            options["require-audio"] = JsonSerializer.SerializeToElement(true);
        }

        if (Preset == 1)
        {
            Set("max-fps", "60");
            Set("max-size", "1920");
            Set("video-buffer", "0");
        }

        if (Preset == 2)
        {
            Set("max-fps", "30");
        }

        if (Preset == 3)
        {
            options.Remove("max-size");
            options.Remove("max-fps");
            Set("video-bit-rate", "20M");
        }

        return new ConfigurationV2
        {
            SchemaVersion = source.SchemaVersion,
            Profiles = source.Profiles,
            Mirroring = new MirroringPreferences { Options = options, Reconnect = source.Mirroring.Reconnect },
        };

        void Set(string key, string value) => options[key] = JsonSerializer.SerializeToElement(value);
    }
}

public sealed class AppChoice(PhoneApp app, bool favorite) : IDisposable
{
    public string Name => app.Name;
    public string Package => app.Package;
    public bool Favorite { get; set; } = favorite;
    public string Label => Favorite ? $"★ {Name}" : Name;
    private WriteableBitmap? image;

    public WriteableBitmap? Icon
    {
        get
        {
            if (image is null && app.Pixels is { } pixels)
            {
                int width = PhoneApp.IconWidth;
                image = new(new PixelSize(width, width), new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Unpremul);
                using var buffer = image.Lock();

                for (int row = 0; row < width; ++row)
                {
                    Marshal.Copy(pixels, row * width * 4, buffer.Address + row * buffer.RowBytes, width * 4);
                }
            }

            return image;
        }
    }

    public void Dispose() => image?.Dispose();
}

public sealed partial class DevicesViewModel
{
    public bool HasLaunchTools => LaunchTools is not null;
    public bool ShowLaunchTools => LaunchTools is { } tools && IsWirelessSetupClosed &&
        (HasRunningMirror || HasReadyDevice && SessionActions?.ShowLaunchControls == true || tools.HasSelection);
    public LaunchToolsViewModel? LaunchTools { get; private set; }

    internal void AttachTools(PhoneTools tools, PresentationText labels, string directory)
    {
        LaunchTools = new(this, tools, labels, directory);
        LaunchTools.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(LaunchToolsViewModel.HasSelection) or nameof(LaunchToolsViewModel.Separate))
            {
                RefreshDoctor();
            }
        };
        PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(SelectedObservedDevice) or nameof(IsObservationStale))
            {
                LaunchTools.SelectionChanged();
            }

            if (change.PropertyName is nameof(ShowLaunchTools) or nameof(SessionActions))
            {
                LaunchTools.RefreshSummary();
            }
        };
    }

    internal Task RunPhoneTool(Func<Task> work) => TrackAdbOperation(work);
}

public sealed class LaunchModeChoice(PresentationText labels, string name)
    : LocalizedChoice(labels, $"launchUi.{name}")
{
    public LocalizedChoice Hint { get; } = new(labels, $"launchUi.{name}Hint");
}

public sealed class LaunchToolsViewModel : ObservableViewModel
{
    private readonly DevicesViewModel owner;
    private readonly PhoneTools phone;
    private readonly PresentationText text;
    private readonly string favoritesPath;
    private readonly HashSet<string> favorites = new(StringComparer.Ordinal);
    private IReadOnlyList<AppChoice> apps = [];
    private AdbDevice? device;
    private AppChoice? chosen;
    private int preset;
    private bool separate;
    private bool appAudio;
    private bool? soundOverride;
    private string query = "";
    private string? notice;
    private CancellationTokenSource? active;
    private bool closed;

    internal LaunchToolsViewModel(DevicesViewModel owner, PhoneTools phone, PresentationText text, string directory)
    {
        this.owner = owner;
        this.phone = phone;
        this.text = text;
        text.Track(this);
        Modes = [new(text, "default"), new(text, "games"), new(text, "presentation"), new(text, "quality")];
        favoritesPath = Path.Combine(directory, "favorite-apps.txt");
        try
        {
            if (new FileInfo(favoritesPath) is { Exists: true, Length: <= 65536 })
            {
                favorites.UnionWith(File.ReadLines(favoritesPath).Take(256));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notice = "tools.failed";
        }

        Load = new AsyncActionCommand(() => RunAsync(LoadAsync), () => CanLoad, _ => Notify("tools.failed"));
        Clear = new ActionCommand(() =>
        {
            SelectScreen();
            Preset = 0;
            soundOverride = null;
            RefreshSummary();
            OnPropertyChanged(nameof(HasSelection));
        });
        Star = new ActionCommand(ToggleFavorite);
    }

    public bool CanLoad => !closed && active is null && !owner.IsObservationStale &&
        owner.SelectedObservedDevice is { State: AdbDeviceState.Device, TransportId: > 0 };
    public bool HasSelection => Chosen is not null || Preset > 0 || AppAudio || soundOverride.HasValue;
    internal LaunchChoice? Selection => HasSelection
        ? new(Chosen?.Package, Separate, Preset, AppAudio, soundOverride)
        : null;
    private LaunchSummary? Active => owner.SessionActions?.ActiveLaunch;
    private bool RequestedSound => soundOverride ?? DefaultSound;
    private bool DefaultSound => Preset != 2 &&
        (AppAudio || LaunchSummary.PlaysAudio(owner.SessionActions?.Configuration.Draft?.Mirroring));
    public IReadOnlyList<LaunchModeChoice> Modes { get; }
    public string ModeLabel => text.Get("launchUi.mode");
    public string SessionHint => text.Get("launchUi.session");
    public string SourceLabel => text.Get("launchUi.source");
    public string ScreenLabel => text.Get("launchUi.screen");
    private string? DisplayedAppName => Active is { } current ? current.AppName : Chosen?.Name;
    public string TargetLabel => DisplayedAppName ?? ScreenLabel;
    public bool ShowScreenIcon => DisplayedAppName is null;
    public bool ShowRunningAppIcon => Active?.AppName is not null;
    public string PresetLabel => Modes[Active?.Preset ?? Preset].Label;
    public string SourceSummary => $"{SourceLabel} — {TargetLabel}";
    public string ModeSummary => $"{ModeLabel} — {PresetLabel}";
    public string SoundLabel => text.Get("devices.audio");
    public string ChooseLabel => text.Get(HasApp ? "launchUi.change" : "launchUi.choose");
    public string NoMatchesLabel => text.Get("launchUi.noMatches");
    public string ClipboardLabel => text.Get("shortcuts.group.clipboard");
    public string LoadLabel => text.Get("tools.load");
    public string SearchLabel => text.Get("launchUi.search");
    public string SeparateLabel => text.Get("tools.separate");
    public string AudioLabel => text.Get("tools.audioOnly");
    public string AudioHint => text.Get("tools.audioHint");
    public string FavoriteLabel => text.Get("tools.favorite");
    public string ResetLabel => text.Get("launchUi.reset");
    public string SendLabel => text.Get("tools.send");
    public bool CanRecognizeText => OperatingSystem.IsLinux() || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
    public string OcrLabel => text.Get("tools.ocr");
    public string Status => notice is null ? "" : text.Get(notice);
    public bool HasApps => apps.Count > 0;
    public bool HasApp => Chosen is not null;
    public bool ShowAppOptions => HasApp && !owner.HasRunningMirror;
    public bool Busy => active is not null;
    public AsyncActionCommand Load { get; }
    public ActionCommand Clear { get; }
    public ActionCommand Star { get; }

    internal void RefreshSummary()
    {
        OnPropertyChanged(nameof(TargetLabel));
        OnPropertyChanged(nameof(ShowScreenIcon));
        OnPropertyChanged(nameof(ShowRunningAppIcon));
        OnPropertyChanged(nameof(PresetLabel));
        OnPropertyChanged(nameof(SourceSummary));
        OnPropertyChanged(nameof(ModeSummary));
        OnPropertyChanged(nameof(Sound));
        OnPropertyChanged(nameof(CanChangeSound));
        OnPropertyChanged(nameof(SoundError));
        OnPropertyChanged(nameof(CanConfigureLaunch));
        OnPropertyChanged(nameof(CanChooseApp));
        OnPropertyChanged(nameof(ShowAppOptions));
    }

    public void SelectScreen()
    {
        Chosen = null;
        Separate = false;
        AppAudio = false;
        Query = "";
    }

    public IReadOnlyList<AppChoice> Matches => apps.Where(app =>
        app.Name.Contains(Query, StringComparison.OrdinalIgnoreCase) || app.Package.Contains(Query, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(app => app.Favorite).ToArray();

    public string Query
    {
        get => query;
        set
        {
            if (SetProperty(ref query, value ?? ""))
            {
                OnPropertyChanged(nameof(Matches));
            }
        }
    }

    public AppChoice? Chosen
    {
        get => chosen;
        set
        {
            if ((value is null || apps.Contains(value)) && SetProperty(ref chosen, value))
            {
                OnPropertyChanged(nameof(TargetLabel));
                OnPropertyChanged(nameof(ShowScreenIcon));
                OnPropertyChanged(nameof(SourceSummary));
                OnPropertyChanged(nameof(ChooseLabel));
                OnPropertyChanged(nameof(HasApp));
                OnPropertyChanged(nameof(ShowAppOptions));
                OnPropertyChanged(nameof(IsFavorite));
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public int Preset
    {
        get => preset;
        set
        {
            if (value is >= 0 and <= 3 && SetProperty(ref preset, value))
            {
                if (preset == 2 && soundOverride == true)
                {
                    soundOverride = null;
                }

                OnPropertyChanged(nameof(PresetLabel));
                OnPropertyChanged(nameof(ModeSummary));
                OnPropertyChanged(nameof(Sound));
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool CanChooseApp => CanConfigureLaunch && CanLoad;
    public bool CanConfigureLaunch => !owner.HasRunningMirror;
    public bool CanChangeSound => CanConfigureLaunch || owner.SessionActions?.CanChangePlayback == true;
    public string? SoundError => owner.SessionActions?.PlaybackChangeFailed == true
        ? text.Get("launchUi.soundFailed") : null;
    public string SoundHint => text.Get("launchUi.localAudio");

    public bool Sound
    {
        get => Active?.Sound ?? RequestedSound;
        set
        {
            if (owner.SessionActions is { HasOwnedSession: true } current)
            {
                _ = current.SetPlaybackSoundAsync(value);
                return;
            }

            if (value == Sound)
            {
                return;
            }

            if (value && Preset == 2)
            {
                Preset = 0;
            }

            soundOverride = value == DefaultSound ? null : value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    public bool AppAudio
    {
        get => appAudio;
        set
        {
            if (SetProperty(ref appAudio, value))
            {
                if (value)
                {
                    Sound = true;
                }

                OnPropertyChanged(nameof(Sound));
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool Separate
    {
        get => separate;
        set => SetProperty(ref separate, value);
    }

    public bool IsFavorite => Chosen?.Favorite == true;

    internal void SelectionChanged()
    {
        if (device != owner.SelectedObservedDevice)
        {
            active?.Cancel();
            device = owner.SelectedObservedDevice;
            // Keep the audio restriction until explicit reset, even across a refresh.
            Chosen = null;
            Separate = false;
            Query = "";
            Notify(null);
            Replace([]);
        }

        UpdateAvailability();
    }

    internal void Close()
    {
        closed = true;
        active?.Cancel();
        Replace([]);
    }

    internal void Notify(string? key)
    {
        notice = key;
        OnPropertyChanged(nameof(Status));
    }

    private void UpdateAvailability()
    {
        Load.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanLoad));
        OnPropertyChanged(nameof(CanChooseApp));
        OnPropertyChanged(nameof(Busy));
    }

    private void Replace(IReadOnlyList<AppChoice> next)
    {
        var old = apps;
        apps = next;
        OnPropertyChanged(nameof(Matches));
        OnPropertyChanged(nameof(HasApps));

        foreach (var item in old)
        {
            item.Dispose();
        }
    }

    private void ToggleFavorite()
    {
        if (Chosen is not { } item)
        {
            return;
        }

        var next = new HashSet<string>(favorites);
        if (!next.Remove(item.Package))
        {
            next.Add(item.Package);
        }

        try
        {
            if (next.Count > 256)
            {
                throw new IOException();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(favoritesPath)!);
            string temp = favoritesPath + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };

            if (OperatingSystem.IsLinux())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var writer = new StreamWriter(temp, options))
            {
                foreach (string package in next)
                {
                    writer.WriteLine(package);
                }
            }

            File.Move(temp, favoritesPath, true);
            favorites.Clear();
            favorites.UnionWith(next);
            item.Favorite = next.Contains(item.Package);
            OnPropertyChanged(nameof(Matches));
            OnPropertyChanged(nameof(IsFavorite));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify("tools.failed");
        }
    }

    private async Task LoadAsync(AdbDevice selected, CancellationToken token)
    {
        var results = await phone.ReadAppsAsync(selected, token);
        token.ThrowIfCancellationRequested();
        Chosen = null;
        Replace(results.Select(app => new AppChoice(app, favorites.Contains(app.Package))).ToArray());
        Notify(results.Count == 0 ? "tools.empty" : null);
    }

    internal Task UseImageAsync(bool recognize, Func<Task<byte[]?>> read, Action<string> display) =>
        RunAsync(async (selected, token) =>
        {
            byte[]? png = await read();
            token.ThrowIfCancellationRequested();

            if (png is null)
            {
                Notify("tools.image");
                return;
            }

            if (!recognize)
            {
                await phone.SendImageAsync(selected, png, token);
                token.ThrowIfCancellationRequested();
                Notify("tools.sent");
                return;
            }

            string result;
#if WINDOWS
            try
            {
                result = await WindowsTextRecognition.ReadAsync(png, token);
            }
            catch (COMException)
            {
                Notify("tools.ocrFailed");
                return;
            }
#else
            try
            {
                result = await LinuxTextRecognition.ReadAsync(png, text.ActiveLocale, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is IOException or InvalidDataException or UnauthorizedAccessException or
                System.ComponentModel.Win32Exception or OperationCanceledException or JsonException or
                KeyNotFoundException or InvalidOperationException or System.Text.DecoderFallbackException)
            {
                Notify("linux.ocrFailed");
                return;
            }
#endif

            token.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(result))
            {
                Notify("tools.ocrFailed");
                return;
            }

            display(result);
        });

    private async Task RunAsync(Func<AdbDevice, CancellationToken, Task> work)
    {
        if (!CanLoad || owner.SelectedObservedDevice is not { } selected)
        {
            return;
        }

        device = selected;
        using var operation = new CancellationTokenSource();
        active = operation;
        UpdateAvailability();
        Notify(null);

        try
        {
            await owner.RunPhoneTool(() => work(selected, operation.Token));
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            Notify(null);
        }
        catch (Exception)
        {
            Notify(operation.IsCancellationRequested ? null : "tools.failed");
        }
        finally
        {
            active = null;
            UpdateAvailability();
        }
    }
}
