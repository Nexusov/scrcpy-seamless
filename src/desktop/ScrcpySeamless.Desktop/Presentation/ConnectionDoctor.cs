using System.ComponentModel;
using ScrcpySeamless.Core.Adb;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DevicesViewModel
{
    private bool doctorOpen;
    private AdbFailureKind deviceFailure;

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
            previous.PropertyChanged -= DoctorStateChanged;
            previous.Configuration.PropertyChanged -= DoctorStateChanged;
        }

        SessionActions = actions;

        if (actions is not null)
        {
            actions.PropertyChanged += DoctorStateChanged;
            actions.Configuration.PropertyChanged += DoctorStateChanged;
        }

        OnPropertyChanged(nameof(SessionActions));
        OnPropertyChanged(nameof(HasSessionActions));
    }

    private void DoctorStateChanged(object? sender, PropertyChangedEventArgs change)
    {
        if (change.PropertyName == nameof(IsLiveEnabled))
        {
            OnPropertyChanged(nameof(ShowGuidedSetup));
        }

        if (change.PropertyName is nameof(SelectedObservedDevice) or nameof(SelectedConnectionEndpoint)
            or nameof(PairingDiscoveryStatusLabel) or nameof(PairingMessage) or nameof(ConnectionMessage)
            or nameof(IsLiveEnabled) or nameof(SessionActions) or nameof(DeviceSessionViewModel.SelectedLaunchProfile)
            or nameof(DeviceSessionViewModel.HasOwnedSession)
            or nameof(ConfigurationWorkspaceViewModel.Draft)
            or nameof(ConfigurationWorkspaceViewModel.HasPendingProfileEdit) or nameof(ConfigurationWorkspaceViewModel.IsBusy))
        {
            RefreshDoctor();
        }
    }

    private void RefreshDoctor()
    {
        SessionActions?.RefreshMirrorAction();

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
            return new(launch.Target is not null, text.Get(launch.GuidanceKey), launch.Target is null);
        }
    }

    internal void RefreshMirrorAction() => OnPropertyChanged(nameof(MirrorAction));
}
