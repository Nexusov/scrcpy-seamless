using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Configuration;

namespace ScrcpySeamless.Desktop.Presentation;

internal sealed record CurrentWifiRoute(NetworkEndpoint Endpoint, MdnsServiceName? Service)
{
    internal bool Matches(AdbDevice device) =>
        Service?.MatchesConnectionSelector(device.Serial) == true ||
        NetworkEndpoint.TryParse(device.Serial, out var address) && address == Endpoint;

    internal ConfigurationV2 ForLaunch(ConfigurationV2 source, DeviceProfile profile)
    {
        DeviceProfile current = new()
        {
            Id = profile.Id,
            DeviceIdentity = profile.DeviceIdentity,
            UsbIdentity = profile.UsbIdentity,
            MdnsIdentity = Service,
            PairingEndpoint = profile.PairingEndpoint,
            ConnectionEndpoint = Endpoint,
            Alias = profile.Alias,
            Connection = profile.Connection,
        };

        return new ConfigurationV2
        {
            SchemaVersion = source.SchemaVersion,
            Profiles = source.Profiles.Select(item => item == profile ? current : item).ToList(),
            Mirroring = source.Mirroring,
        };
    }
}

public sealed partial class DevicesViewModel
{
    internal long ScanRevision => discoveryGeneration;

    // A missing observation keeps the saved route. A contradiction blocks
    // launch, so the native resolver cannot reuse the conflicting service.
    internal bool TryResolveWifi(DeviceProfile profile, AdbDevice selected, out CurrentWifiRoute? route)
    {
        route = null;
        bool usb = selected.TransportKind == AdbTransportKind.Usb;

        if (profile is { ConnectionEndpoint: null, MdnsIdentity: null } ||
            selected.TransportKind == AdbTransportKind.Unknown ||
            (usb && (!profile.Connection.AllowFallback || profile.UsbIdentity?.Value != selected.Serial)))
        {
            return true;
        }

        if (selected != SelectedObservedDevice || ObservedDevices.Count(row => row.Device.Serial == selected.Serial) != 1)
        {
            return false;
        }

        var linked = ObservedDevices.Select(row => row.Device).FirstOrDefault(device =>
            device.TransportId is { } id && networkIdentities.Matches.TryGetValue(id, out string? serial) &&
            serial == profile.UsbIdentity?.Value);

        if (!usb && linked is not null && linked != selected)
        {
            return false;
        }

        if (profile.MdnsIdentity is { } service)
        {
            route = ServiceRoute(service);

            if (route is null && connectionServicesFresh &&
                ConnectionServices.Any(item => service.MatchesConnectionInstance(item.Service.InstanceName)))
            {
                return false;
            }
        }

        // An absent advertisement does not invalidate a verified direct route.
        // Never replace a saved service with a different service by inference.
        if (route is null && linked is not null &&
            (profile.MdnsIdentity is null || NetworkEndpoint.TryParse(linked.Serial, out _)))
        {
            route = ObservedRoute(linked);
        }

        // A service selector can also name an already saved direct endpoint.
        // Only the exact address from a unique current advertisement qualifies.
        if (!usb && profile.MdnsIdentity is null && route is null &&
            ObservedRoute(selected) is { Service: not null } advertised &&
            advertised.Endpoint == profile.ConnectionEndpoint)
        {
            route = advertised;
        }

        // Even when this phone has no fresh Wi-Fi link, its saved address may
        // now be in use by a different phone in the same scan.
        if (profile.UsbIdentity is { } owner && HasDifferentUsbOwner(owner,
            route?.Endpoint ?? profile.ConnectionEndpoint, route?.Service ?? profile.MdnsIdentity))
        {
            return false;
        }

        if (route is null)
        {
            return true;
        }

        CurrentWifiRoute current = route;

        if (current.Endpoint == profile.PairingEndpoint ||
            (!usb && !current.Matches(selected)) ||
            (linked is not null && !current.Matches(linked)))
        {
            return false;
        }

        // An advertised name cannot overrule contradictory live transports.
        bool usbPresent = profile.UsbIdentity is { } expected &&
            ObservedDevices.Any(row => IsReadyUsb(row.Device) && row.Device.Serial == expected.Value);
        return !usbPresent || !ObservedDevices.Any(row => row.Device.TransportKind == AdbTransportKind.Network &&
            current.Matches(row.Device) && row.Device != linked);
    }

    private bool HasDifferentUsbOwner(UsbSerial expected, NetworkEndpoint? endpoint, MdnsServiceName? service)
    {
        foreach (var row in ObservedDevices)
        {
            var device = row.Device;

            if (device.TransportId is not { } id || !networkIdentities.Conflicts(id, expected.Value))
            {
                continue;
            }

            if (service?.MatchesConnectionSelector(device.Serial) == true ||
                (endpoint is not null && ObservedRoute(device)?.Endpoint == endpoint))
            {
                return true;
            }
        }

        return false;
    }

    private CurrentWifiRoute? ServiceRoute(MdnsServiceName name) =>
        connectionServicesFresh ? ServiceRoute(name, ConnectionServices.Select(choice => choice.Service)) : null;

    private static CurrentWifiRoute? ServiceRoute(MdnsServiceName name, IEnumerable<AdbMdnsService> services)
    {
        var matches = services
            .Where(item => item.Kind == AdbServiceKind.Connection && name.MatchesConnectionInstance(item.InstanceName))
            .Take(2).ToArray();

        if (matches.Length != 1 ||
            services.Count(item => item.Kind == AdbServiceKind.Connection && item.Endpoint == matches[0].Endpoint) != 1)
        {
            return null;
        }

        return new CurrentWifiRoute(matches[0].Endpoint, name);
    }

    // ADB may represent a connection made through the chosen service as a direct address.
    internal MdnsServiceName? SelectedServiceForSave()
    {
        if (!ConnectionVerified || IsManualConnection || SelectedConnectionService is not { } choice ||
            SelectedObservedDevice is not { } device || !NetworkEndpoint.TryParse(device.Serial, out var address) ||
            address != choice.Service.Endpoint || string.IsNullOrWhiteSpace(choice.Service.InstanceName) ||
            choice.Service.InstanceName.Any(char.IsControl))
        {
            return null;
        }

        var name = new MdnsServiceName(choice.Service.InstanceName);
        return ServiceRoute(name)?.Endpoint == address ? name : null;
    }

    internal CurrentWifiRoute? ObservedRoute(AdbDevice device)
    {
        if (NetworkEndpoint.TryParse(device.Serial, out var address))
        {
            return new CurrentWifiRoute(address, null);
        }

        if (string.IsNullOrWhiteSpace(device.Serial) || device.Serial.Any(char.IsControl))
        {
            return null;
        }

        var name = new MdnsServiceName(device.Serial);
        return name.MatchesConnectionSelector(device.Serial) ? ServiceRoute(name) : null;
    }
}
