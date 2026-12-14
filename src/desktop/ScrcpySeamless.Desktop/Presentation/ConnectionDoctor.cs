using System.Collections.Specialized;
using System.ComponentModel;
using ScrcpySeamless.Core.Adb;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DevicesViewModel
{
    private bool doctorOpen;
    private AdbFailureKind deviceFailure;

    public bool ShowNewSession => ShowGuidedSetup && SessionActions is null or { HasOwnedSession: true };
    private bool ShowSelection => IsWirelessSetupClosed || ConnectionVerified;
    public bool ShowProfileStep => ShowSelection && ShowGuidedSetup && HasReadyDevice &&
        SessionActions is { HasOwnedSession: false, ProfileChoices.Count: 0 };
    public bool ShowSessionPanel => SessionActions is { } entry &&
        (entry.HasOwnedSession || ShowSelection &&
            (entry.HasStatus || entry.CanCopySessionEvidence || HasReadyDevice && entry.ShowLaunchControls));
    public bool HasReadyDevice => SelectedObservedDevice?.State == AdbDeviceState.Device;
    public bool ShowSetupAction => IsLiveEnabled && IsWirelessSetupClosed && !(HasRunningMirror && ShowNewSession);
    public bool ShowWifiInstructions => IsLiveEnabled && (IsWirelessSetupOpen || ShowWifiIntroduction);
    public bool ShowWifiIntroduction => IsWirelessSetupClosed &&
        (IsPairing || !HasRunningMirror && (!HasReadyDevice || PairingMessage is not null || ShowConnectionStep));

    public string ConnectionHint => text.Get(DiscoveryState switch
    {
        LiveDiscoveryState.Initial => "devices.flow.first",
        LiveDiscoveryState.Loading when reconnecting => "devices.flow.reconnecting",
        LiveDiscoveryState.Empty when SessionActions?.Configuration.Draft?.Profiles.Any(HasWifiRoute) == true
            => "devices.flow.missing",
        LiveDiscoveryState.Ready when SelectedObservedDevice is null && ObservedDevices.Count > 1
            => "devices.live.multiple",
        LiveDiscoveryState.Ready when HasReadyDevice && SessionActions?.MirrorAction.Enabled == true
            => "devices.flow.start",
        LiveDiscoveryState.Ready when HasReadyDevice && SessionActions is { ProfileChoices.Count: > 0, SelectedLaunchProfile: null }
            => "devices.flow.chooseProfile",
        LiveDiscoveryState.Ready when HasReadyDevice => "devices.live.ready",
        _ => DeviceGuidanceKey(),
    });

    public string DoctorTitle => text.Get("doctor.title");
    public string DoctorHint => text.Get("doctor.hint");
    public bool DoctorOpen
    {
        get => doctorOpen;
        set
        {
            if (SetProperty(ref doctorOpen, value))
            {
                OnPropertyChanged(nameof(DoctorRows));
            }
        }
    }

    // Only the selected entry contributes profile evidence. Do not retain removed entries.
    private void BindDoctor(DeviceSessionViewModel? actions)
    {
        if (SessionActions is { } previous)
        {
            previous.ProfileChoices.CollectionChanged -= ProfileChoicesChanged;
            previous.PropertyChanged -= DoctorStateChanged;
            previous.Configuration.PropertyChanged -= DoctorStateChanged;
        }

        SessionActions = actions;

        if (actions is not null)
        {
            actions.ProfileChoices.CollectionChanged += ProfileChoicesChanged;
            actions.PropertyChanged += DoctorStateChanged;
            actions.Configuration.PropertyChanged += DoctorStateChanged;
        }

        OnPropertyChanged(nameof(SessionActions));
        OnPropertyChanged(nameof(HasSessionActions));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void ProfileChoicesChanged(object? sender, NotifyCollectionChangedEventArgs change) => RefreshDoctor();

    private void DoctorStateChanged(object? sender, PropertyChangedEventArgs change)
    {
        if (change.PropertyName is nameof(HasObservedDevices) or nameof(DiscoveryState))
        {
            OnPropertyChanged(nameof(LiveDiscoveryTitle));
        }

        if (change.PropertyName is nameof(SelectedObservedDevice) or nameof(DiscoveryState))
        {
            OnPropertyChanged(nameof(HasReadyDevice));
            SavePhoneError = null;
        }

        if (change.PropertyName == nameof(IsLiveEnabled))
        {
            OnPropertyChanged(nameof(ShowGuidedSetup));
        }

        if (change.PropertyName is nameof(SelectedObservedDevice) or nameof(SelectedConnectionEndpoint)
            or nameof(DiscoveryState) or nameof(IsQrPairing) or nameof(CanRefresh) or nameof(IsConnecting)
            or nameof(ConfigurationWorkspaceViewModel.IsDirty) or nameof(ConfigurationWorkspaceViewModel.CanEdit)
            or nameof(PairingDiscoveryStatusLabel) or nameof(PairingMessage) or nameof(ConnectionMessage)
            or nameof(IsWirelessSetupOpen) or nameof(IsLiveEnabled) or nameof(SessionActions) or nameof(DeviceSessionViewModel.SelectedLaunchProfile)
            or nameof(DeviceSessionViewModel.HasOwnedSession) or nameof(DeviceSessionViewModel.HasStatus)
            or nameof(ConfigurationWorkspaceViewModel.Draft)
            or nameof(ConfigurationWorkspaceViewModel.HasPendingProfileEdit) or nameof(ConfigurationWorkspaceViewModel.IsBusy))
        {
            RefreshDoctor();
        }
    }

    private void RefreshDoctor()
    {
        OnPropertyChanged(nameof(ShowNewSession));
        OnPropertyChanged(nameof(ShowProfileStep));
        OnPropertyChanged(nameof(ShowSessionPanel));
        OnPropertyChanged(nameof(ShowLaunchTools));
        SessionActions?.RefreshMirrorAction();
        OnPropertyChanged(nameof(ConnectionHint));
        OnPropertyChanged(nameof(ShowAddressShortcut));
        OnPropertyChanged(nameof(ShowWifiIntroduction));
        OnPropertyChanged(nameof(ShowWifiInstructions));
        OnPropertyChanged(nameof(ShowSetupAction));
        OnPropertyChanged(nameof(LiveDiscoveryTitle));
        OnPropertyChanged(nameof(OpenWirelessSetupLabel));
        RefreshSetup();
        RefreshPhoneActions();

        if (doctorOpen)
        {
            OnPropertyChanged(nameof(DoctorRows));
        }
    }

    public IReadOnlyList<StatusMetric> DoctorRows
    {
        get
        {
            if (!DoctorOpen)
            {
                return [];
            }

            StatusMetric Row(string key, string value) => new($"doctor.{key}", text.Get($"doctor.{key}"), value);

            if (!IsLiveEnabled)
            {
                return [Row("runtime", text.Get(SessionActions?.RuntimeGuidanceKey ?? "doctor.noRuntime"))];
            }

            List<StatusMetric> rows =
            [
                Row("runtime", text.Get("doctor.loaded")),
                Row("adb", text.Get(DeviceGuidanceKey())),
                Row("wireless", text.Get(WirelessGuidanceKey())),
                Row("pair", PairingMessage ?? text.Get(PairingServices.Count > 0 && pairingServicesFresh
                    ? "doctor.pairFound" : "doctor.pairUnknown")),
                Row("connect", ConnectionMessage ?? text.Get(ConnectionServices.Count > 0 && connectionServicesFresh
                    ? "doctor.connectFound" : "doctor.connectUnknown")),
            ];

            if (SessionActions is { } session)
            {
                rows.Add(Row("launch", session.MirrorAction.Hint));
            }

            return rows;
        }
    }

    private string DeviceGuidanceKey() => DiscoveryState switch
    {
        LiveDiscoveryState.Initial => "doctor.initial",
        LiveDiscoveryState.Loading => "devices.live.loading",
        LiveDiscoveryState.Cancelled => "devices.live.cancelled",
        LiveDiscoveryState.Empty => "doctor.empty",
        LiveDiscoveryState.Error when deviceFailure == AdbFailureKind.TimedOut => "doctor.timeout",
        LiveDiscoveryState.Error when deviceFailure == AdbFailureKind.Unavailable => "doctor.adbMissing",
        LiveDiscoveryState.Error => "doctor.failed",
        _ => (SelectedObservedDevice ?? (ObservedDevices.Count == 1 ? ObservedDevices[0].Device : null))?.State switch
        {
            AdbDeviceState.Unauthorized => "doctor.unauthorized",
            AdbDeviceState.Offline => "doctor.offline",
            AdbDeviceState.Other => "doctor.other",
            _ when SelectedObservedDevice is null => "doctor.select",
            _ => "doctor.authorized",
        },
    };

    private string WirelessGuidanceKey() => pairingDiscoveryState switch
    {
        LiveDiscoveryState.Initial => "doctor.initial",
        LiveDiscoveryState.Loading => "devices.live.loading",
        LiveDiscoveryState.Cancelled => "devices.live.cancelled",
        LiveDiscoveryState.Unavailable => "doctor.mdnsUnavailable",
        LiveDiscoveryState.Error => "doctor.mdnsFailed",
        _ when PairingServices.Count + ConnectionServices.Count == 0 => "doctor.mdnsEmpty",
        _ => "doctor.mdnsFound",
    };
}

public sealed partial class DeviceSessionViewModel
{
    internal ConfigurationWorkspaceViewModel Configuration => configuration;

    public sealed record MirrorActionState(bool Enabled, string Hint, bool ShowHint);

    public MirrorActionState MirrorAction
    {
        get
        {
            if (LaunchOccupied)
            {
                return new(false, text.Get("doctor.owned"), false);
            }

            var selection = CaptureLaunchTarget();
            if (selection.Target is not { } target)
            {
                return new(false, text.Get(selection.GuidanceKey), host is not null);
            }

            var launch = PrepareLaunch(target, configuration.Draft);
            return new(launch.Target is not null, launch.Target is null ? text.Get(launch.GuidanceKey) : launch.Message(text),
                launch.Target is null);
        }
    }

    public bool ShowLaunchControls => !HasOwnedSession && host is not null && ProfileChoices.Count > 0;
    public bool ShowProfilePicker => ProfileChoices.Count != 1 || SelectedLaunchProfile is null ||
        !ProfileChoices.Contains(SelectedLaunchProfile);

    internal void RefreshMirrorAction()
    {
        OnPropertyChanged(nameof(MirrorAction));
        OnPropertyChanged(nameof(ShowLaunchControls));
        OnPropertyChanged(nameof(ShowProfilePicker));
        OnPropertyChanged(nameof(MirrorStepLabel));
        RefreshPhoneSummary();
    }
}
