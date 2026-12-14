using System.Windows.Input;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Configuration;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DevicesViewModel
{
    private sealed record PhoneSearch(DeviceSessionViewModel Entry, string? Revision,
        ObservedDeviceChoice? Device, SavedProfileChoice? Profile);
    private PhoneSearch? automaticSelection;
    private bool reconnecting;
    private ICommand? enterAddressCommand;

    public bool ShowAddressShortcut => IsWirelessSetupClosed && !HasRunningMirror &&
        DiscoveryState == LiveDiscoveryState.Empty;
    public string EnterAddressLabel => text.Get("devices.flow.address");
    public ICommand EnterAddressCommand => enterAddressCommand ??= new ActionCommand(() =>
    {
        if (ShowAddressShortcut && CanRefresh)
        {
            OpenWirelessSetup();
            ShowManualConnection();
        }
    });

    internal Task FindDevicesAsync() =>
        TrackAdbOperation(() => RefreshCoreAsync(default, SearchContext()));

    // Keep an explicit selection, pending edits and the setup wizard authoritative.
    private PhoneSearch? SearchContext()
    {
        if (IsWirelessSetupOpen || WatchUsb || !IsLiveEnabled || LaunchTools?.HasSelection == true ||
            SessionActions is not { IsShuttingDown: false, HasOwnedSession: false,
                Configuration: { IsDirty: false, HasPendingProfileEdit: false, IsBusy: false, RequiresReload: false,
                    Status: ConfigurationWorkspaceStatus.Ready or ConfigurationWorkspaceStatus.Missing } } entry)
        {
            return null;
        }

        var current = CaptureSelection(entry);
        return current is { Device: null, Profile: null } || current == automaticSelection ? current : null;
    }

    private PhoneSearch CaptureSelection(DeviceSessionViewModel entry) =>
        new(entry, entry.Configuration.Revision, SelectedDeviceChoice, entry.SelectedLaunchProfile);

    private static bool HasWifiRoute(DeviceProfile profile) =>
        profile.Connection.PreferredTransport != TransportPreference.UsbOnly &&
        (profile.ConnectionEndpoint is not null || profile.MdnsIdentity is not null);

    private static NetworkEndpoint? SavedEndpoint(PhoneSearch search,
        AdbResult<IReadOnlyList<AdbMdnsService>> services)
    {
        if (search.Entry.Configuration.Draft?.Profiles is not { Count: > 0 } profiles)
        {
            return null;
        }

        var advertised = services.IsSuccess ? services.Value ?? [] : [];
        // With several saved phones only a unique saved service can select a target.
        var matches = profiles.Where(HasWifiRoute)
            .Select(profile => (Profile: profile, Endpoint: profile.MdnsIdentity is { } name
                ? ServiceRoute(name, advertised)?.Endpoint
                : profiles.Count == 1 ? profile.ConnectionEndpoint : null))
            .Where(item => item.Endpoint is not null).Take(2).ToArray();

        if (matches is not [(var saved, { } endpoint)] ||
            profiles.Any(other => other.PairingEndpoint == endpoint ||
                other != saved && other.ConnectionEndpoint == endpoint) ||
            advertised.Count(service => service.Endpoint == endpoint) > 1 ||
            advertised.Any(service => service.Endpoint == endpoint && service.Kind == AdbServiceKind.Pairing))
        {
            return null;
        }

        return endpoint;
    }

    private void SelectSinglePhone(DeviceSessionViewModel entry, NetworkEndpoint? requested)
    {
        entry.SelectedLaunchProfile = null;
        SelectedDeviceChoice = null;
        automaticSelection = null;

        if (PhoneCards is not [var phone])
        {
            return;
        }

        var ready = phone.Connections.Select(connection => connection.Choice)
            .Where(choice => IsReadyUsb(choice.Device) ||
                choice.Device is { State: AdbDeviceState.Device, TransportKind: AdbTransportKind.Network } &&
                ObservedRoute(choice.Device) is not null).ToArray();

        if (ready.Length == 0 || requested is not null &&
            !ready.Any(row => row.Device.TransportKind == AdbTransportKind.Network &&
                ObservedRoute(row.Device)?.Endpoint == requested))
        {
            return;
        }

        // Two rows share a card only after independent live identity checks.
        var usb = ready.FirstOrDefault(choice => IsReadyUsb(choice.Device));
        var network = ready.FirstOrDefault(choice => choice.Device.TransportKind == AdbTransportKind.Network);
        var selected = usb ?? ready[0];

        if (usb is not null && network is not null && entry.Configuration.Draft is { } draft)
        {
            var matches = draft.Profiles.Where(profile => profile.UsbIdentity?.Value == usb.Device.Serial ||
                MatchesWifi(profile, network.Device)).Take(2).ToArray();

            if (matches is [var match] && (match.UsbIdentity is null ||
                match.Connection.PreferredTransport is TransportPreference.NetworkOnly or TransportPreference.Network))
            {
                selected = network;
            }
        }

        SelectConnection(selected);
        automaticSelection = CaptureSelection(entry);
    }

    private bool MatchesWifi(DeviceProfile profile, AdbDevice device)
    {
        if (ObservedRoute(device) is not { } observed || observed.Endpoint == profile.PairingEndpoint)
        {
            return false;
        }

        if (profile.MdnsIdentity is { } name)
        {
            if (ServiceRoute(name) is { } current)
            {
                return current.Matches(device);
            }

            if (observed.Service is not null || connectionServicesFresh && ConnectionServices.Any(row =>
                name.MatchesConnectionInstance(row.Service.InstanceName) || row.Service.Endpoint == observed.Endpoint))
            {
                return false;
            }
        }

        return profile.ConnectionEndpoint == observed.Endpoint && (!connectionServicesFresh ||
            ConnectionServices.Count(row => row.Service.Endpoint == observed.Endpoint) <= 1);
    }

    private DeviceProfile? UniqueWifiMatch(IEnumerable<DeviceProfile> profiles, AdbDevice device)
    {
        var matches = profiles.Where(profile => MatchesWifi(profile, device)).Take(2).ToArray();
        return matches is [var match] ? match : null;
    }

    private SavedProfileChoice? UniqueWifiProfile(AdbDevice device)
    {
        if (device is not { State: AdbDeviceState.Device, TransportKind: AdbTransportKind.Network } ||
            SessionActions?.Configuration is not { IsDirty: false, HasPendingProfileEdit: false, Draft: { } draft })
        {
            return null;
        }

        return UniqueWifiMatch(draft.Profiles, device) is { } match && TryResolveWifi(match, device, out _)
            ? SessionActions.ProfileChoices.FirstOrDefault(row => row.Id == match.Id) : null;
    }
}
