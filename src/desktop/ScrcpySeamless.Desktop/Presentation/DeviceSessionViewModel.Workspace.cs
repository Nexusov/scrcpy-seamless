using System.Windows.Input;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Application.Activation;
using ScrcpySeamless.Core.Application.NativeHost;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DeviceSessionViewModel
{
    private ControlCenterSessions? ownershipRegistry;
    private SessionId? reservedSession;
    private string? capturedProfileLabel;
    private string? capturedModel;

    public string PhoneTitle
    {
        get
        {
            lock (gate)
            {
                return reservedSession is not null ? SessionLabel : SelectedLaunchProfile?.Label ?? ProfileLabel;
            }
        }
    }

    public string ReadyLabel => ShowUsbBadge || ShowWifiBadge
        ? string.Format(text.Get("devices.flow.connectedVia"), text.Get(ShowUsbBadge ? "devices.usb" : "devices.flow.wifi"))
        : text.Get("devices.flow.launchReady");

    public string PrimaryLabel => HasOwnedSession ? StopLabel : StartLabel;
    public string PrimaryAutomationId => HasOwnedSession ? "devices.stop" : "devices.mirror";
    public ICommand PrimaryCommand => HasOwnedSession ? StopCommand : MirrorCommand;
    public bool CanUsePrimary => HasOwnedSession ? CanStop : MirrorAction.Enabled;
    public bool ShowPrimary => HasOwnedSession || ShowLaunchControls;

    public bool ShowProfileSelection => ShowLaunchControls && (ShowProfilePicker || !ShowPhoneSummary);
    public bool IsPhoneReady => !HasOwnedSession || ShowLiveVideo;
    public bool ShowLiveVideo => HasOwnedSession && presentingVideo;
    public string PhoneState => !HasOwnedSession ? ReadyLabel
        : ShowLiveVideo ? text.Get("devices.flow.mirroring") : Status;
    public bool ShowConnectionDetails => HasOwnedSession ? KnownChannels.Count > 0 : devices.ShowBackupHint;
    public bool ShowIdleStatus => HasStatus && !HasOwnedSession;

    public bool ShowPhoneSummary => HasOwnedSession || MirrorAction.Enabled;
    public bool ShowUsbBadge => !HasOwnedSession && devices.SelectedObservedDevice?.TransportKind == AdbTransportKind.Usb;
    public bool ShowWifiBadge => !HasOwnedSession && devices.SelectedObservedDevice?.TransportKind == AdbTransportKind.Network;

    public string? PhoneSubtitle
    {
        get
        {
            // Discovery describes the next launch, not the live route after a handover.
            lock (gate)
            {
                if (reservedSession is not null)
                {
                    return capturedModel;
                }
            }

            if (HasOwnedSession)
            {
                return null;
            }

            var model = devices.SelectedObservedDevice?.Model;
            string? route = ShowUsbBadge ? text.Get("devices.usb") : ShowWifiBadge ? text.Get("devices.flow.wifi") : null;

            if (string.IsNullOrWhiteSpace(model))
            {
                return route;
            }

            return route is null ? model : $"{model} · {route}";
        }
    }

    internal void RefreshPhoneSummary()
    {
        OnPropertyChanged(nameof(PrimaryLabel));
        OnPropertyChanged(nameof(PrimaryAutomationId));
        OnPropertyChanged(nameof(PrimaryCommand));
        OnPropertyChanged(nameof(CanUsePrimary));
        OnPropertyChanged(nameof(ShowPrimary));
        OnPropertyChanged(nameof(ShowProfileSelection));
        OnPropertyChanged(nameof(IsPhoneReady));
        OnPropertyChanged(nameof(PhoneState));
        OnPropertyChanged(nameof(ShowConnectionDetails));
        OnPropertyChanged(nameof(ShowIdleStatus));
        OnPropertyChanged(nameof(ShowLiveVideo));
        OnPropertyChanged(nameof(PhoneTitle));
        OnPropertyChanged(nameof(PhoneSubtitle));
        OnPropertyChanged(nameof(ShowPhoneSummary));
        OnPropertyChanged(nameof(ShowUsbBadge));
        OnPropertyChanged(nameof(ShowWifiBadge));
    }

    public string SessionLabel => capturedProfileLabel ?? SelectedLaunchProfile?.Label ?? text.Get("sessions.newEntry");

    internal INativeSession? PreviewSource
    {
        get
        {
            lock (gate)
            {
                return stopping || shuttingDown ? null : session;
            }
        }
    }

    internal void AttachOwnershipRegistry(ControlCenterSessions registry)
    {
        if (ownershipRegistry is not null || HasOwnedSession)
        {
            throw new InvalidOperationException("Session ownership must be attached before launch.");
        }

        ownershipRegistry = registry;
    }

    internal LaunchSummary? ActiveLaunch { get; private set; }

    private bool ReserveLaunch(NativeStartRequest request, string profileLabel, string? model, LaunchChoice? choice)
    {
        if (ownershipRegistry?.TryAdd(request.SessionId, request.ProfileId) == false)
        {
            return false;
        }

        lock (gate)
        {
            reservedSession = request.SessionId;
            capturedProfileLabel = profileLabel;
            capturedModel = model;
            bool playback = LaunchSummary.PlaysAudio(request.Mirroring);
            ActiveLaunch = new(choice?.Package is null ? null : devices.LaunchTools?.Chosen?.Name,
                choice?.Preset ?? 0, playback, playback && !request.StartMuted);
        }

        OnPropertyChanged(nameof(SessionLabel));
        OnPropertyChanged(nameof(HasOwnedSession));
        return true;
    }

    private void ReleaseLaunch(SessionId expected)
    {
        lock (gate)
        {
            if (reservedSession != expected)
            {
                return;
            }

            reservedSession = null;
            ActiveLaunch = null;
            PlaybackChangeFailed = false;
        }

        ownershipRegistry?.Remove(expected);
        OnPropertyChanged(nameof(HasOwnedSession));
    }
}
