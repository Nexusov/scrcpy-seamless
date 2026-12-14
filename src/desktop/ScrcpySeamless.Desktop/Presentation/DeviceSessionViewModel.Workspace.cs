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

    public string ReadyLabel => text.Get("devices.flow.launchReady");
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

    private bool ReserveLaunch(NativeStartRequest request, string profileLabel, string? model)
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
        }

        ownershipRegistry?.Remove(expected);
        OnPropertyChanged(nameof(HasOwnedSession));
    }
}
