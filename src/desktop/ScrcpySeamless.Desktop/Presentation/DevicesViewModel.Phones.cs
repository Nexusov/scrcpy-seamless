using System.Windows.Input;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Infrastructure.Adb;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed record PhoneCard(string Name, IReadOnlyList<PhoneConnection> Connections);

public sealed class PhoneConnection(ObservedDeviceChoice choice, string label, string description,
    ICommand select, string selectedLabel) : ObservableViewModel
{
    private bool selected;
    public ObservedDeviceChoice Choice => choice;
    public ICommand Select => select;
    public string Label => Selected ? $"✓ {selectedLabel}" : label;
    public string Description => $"{(Selected ? selectedLabel : label)} · {description}";

    public bool Selected
    {
        get => selected;
        internal set
        {
            if (SetProperty(ref selected, value))
            {
                OnPropertyChanged(nameof(Label));
                OnPropertyChanged(nameof(Description));
            }
        }
    }
}

public sealed partial class DevicesViewModel
{
    private const int MaxParallelIdentityChecks = 4;
    private sealed class ScanLinks
    {
        public Dictionary<ulong, string> Matches { get; } = [];
        public HashSet<(ulong NetworkTransportId, string UsbSelector)> Mismatches { get; } = [];

        public bool Conflicts(ulong id, string expected) =>
            Mismatches.Contains((id, expected)) || Matches.TryGetValue(id, out var owner) && owner != expected;
    }

    private ScanLinks networkIdentities = new();
    public IReadOnlyList<PhoneCard> PhoneCards { get; private set; } = [];
    public string RouteSnapshotLabel => text.Get("devices.live.snapshot");
    public bool HasRunningMirror => SessionActions?.HasOwnedSession == true;

    // Compare the same Android property on independent live transports. The ADB
    // selector itself is not a device property, and these links last one scan.
    private async Task<ScanLinks> ReadNetworkIdentitiesAsync(
        AdbResult<IReadOnlyList<AdbDevice>> result, CancellationToken token)
    {
        ScanLinks links = new();

        if (result is not { IsSuccess: true, Value: { } rows } ||
            connectionGateway is not IAdbTransportIdentity reader)
        {
            return links;
        }

        var candidates = rows.Where(device => IsReadyUsb(device) ||
            device is { State: AdbDeviceState.Device, TransportKind: AdbTransportKind.Network }).ToArray();

        if (!candidates.Any(IsReadyUsb) || candidates.All(IsReadyUsb) || candidates.Length > MaxParallelIdentityChecks ||
            candidates.Any(device => device.TransportId is not > 0 ||
                rows.Count(other => other.TransportId == device.TransportId) != 1 ||
                rows.Count(other => other.Serial == device.Serial) != 1))
        {
            return links;
        }

        var observations = await Task.WhenAll(candidates.Select(async device =>
        {
            var serial = await reader.ReadTransportSerialAsync(device.TransportId!.Value, token);
            return (device, serial);
        }));

        var known = observations.Where(item =>
            item.serial is { IsSuccess: true, Value: { } value } && KnownSerial(value)).ToArray();

        // A different phone need not have its own USB row. Keep only the
        // conflicting selector pairs, never the queried Android properties.
        foreach (var usb in known.Where(item => IsReadyUsb(item.device)))
        {
            foreach (var network in known.Where(item => !IsReadyUsb(item.device)))
            {
                if (network.serial.Value != usb.serial.Value)
                {
                    links.Mismatches.Add((network.device.TransportId!.Value, usb.device.Serial));
                }
            }
        }

        foreach (var group in known.GroupBy(item => item.serial.Value, StringComparer.Ordinal))
        {
            if (group.Count() == 2 && group.Count(item => IsReadyUsb(item.device)) == 1)
            {
                var usb = group.Single(item => IsReadyUsb(item.device)).device;
                var network = group.Single(item => !IsReadyUsb(item.device)).device;
                links.Matches.Add(network.TransportId!.Value, usb.Serial);
            }
        }

        return links;
    }

    private static bool KnownSerial(string serial) =>
        !string.IsNullOrWhiteSpace(serial) && serial.Any(character => character != '0') &&
        !serial.Equals("unknown", StringComparison.OrdinalIgnoreCase) && !serial.Contains('?');

    private static bool IsReadyUsb(AdbDevice device) =>
        device is { State: AdbDeviceState.Device, TransportKind: AdbTransportKind.Usb } &&
        KnownSerial(device.Serial);

    private void UpdatePhoneCards()
    {
        var cards = new List<PhoneCard>();
        var linkedRoutes = ObservedDevices.Where(row =>
            row.Device.TransportId is { } id && networkIdentities.Matches.ContainsKey(id))
            .ToLookup(row => networkIdentities.Matches[row.Device.TransportId!.Value]);

        foreach (var row in ObservedDevices)
        {
            if (row.Device.TransportId is { } id && networkIdentities.Matches.ContainsKey(id))
            {
                continue;
            }

            var routes = new List<PhoneConnection> { Connection(row) };
            routes.AddRange(linkedRoutes[row.Device.Serial].Select(Connection));
            string name = row.Device.Model ?? text.Get("devices.live.unknownModel");
            cards.Add(new PhoneCard(name, routes));
        }

        // Same-model phones must be distinguishable without a pointer hover.
        var duplicateNames = cards.GroupBy(card => card.Name)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        PhoneCards = cards.Select(card => duplicateNames.Contains(card.Name)
            ? card with { Name = $"{card.Name} · {card.Connections[0].Choice.Device.Serial}" }
            : card).ToArray();
        OnPropertyChanged(nameof(PhoneCards));

        PhoneConnection Connection(ObservedDeviceChoice choice)
        {
            var device = choice.Device;
            string route = device.TransportKind == AdbTransportKind.Network
                ? text.Get("devices.flow.wifi") : RouteLabel(device);
            string state = StateLabel(device);
            bool ready = device.State == AdbDeviceState.Device;
            string label = ready ? string.Format(text.Get("devices.flow.choose"), route) : $"{route} · {state}";
            string selected = ready ? string.Format(text.Get("devices.flow.selected"), route) : label;
            return new(choice, label, DescribeObservedDevice(device), new ActionCommand(() => SelectConnection(choice)),
                selected) { Selected = choice == SelectedDeviceChoice };
        }
    }

    private void SelectConnection(ObservedDeviceChoice choice)
    {
        if (!IsLiveEnabled || DiscoveryState != LiveDiscoveryState.Ready ||
            !ObservedDevices.Any(current => ReferenceEquals(current, choice)))
        {
            return;
        }

        automaticSelection = null;
        ChoosingPhone = false;
        SelectedDeviceChoice = choice;

        if (SessionActions is { HasOwnedSession: false } entry &&
            (UniqueUsbProfile(choice.Device) ?? UniqueWifiProfile(choice.Device)) is { } profile)
        {
            entry.SelectedLaunchProfile = profile;
        }
    }

    private SavedProfileChoice? UniqueUsbProfile(AdbDevice device)
    {
        if (!IsReadyUsb(device) || ObservedDevices.Count(row => row.Device.Serial == device.Serial) != 1 ||
            SessionActions?.Configuration is not { IsDirty: false, HasPendingProfileEdit: false, Draft: { } draft })
        {
            return null;
        }

        var matches = draft.Profiles.Where(profile => profile.UsbIdentity?.Value == device.Serial).Take(2).ToArray();
        return matches.Length == 1 ? SessionActions.ProfileChoices.FirstOrDefault(row => row.Id == matches[0].Id) : null;
    }

    public string? BackupHint => SessionActions?.MirrorAction is { Enabled: true } action ? action.Hint : null;
    public bool ShowBackupHint => BackupHint is not null;
    public string ConnectionDetailsLabel => text.Get("devices.connectionDetails");
    public string ReviewProfileLabel => text.Get("devices.live.reviewProfile");
    private ICommand? reviewProfileCommand;
    public ICommand ReviewProfileCommand => reviewProfileCommand ??= new ActionCommand(() =>
    {
        SessionActions?.SelectProfileForReview();
        SetupProfilesCommand?.Execute(null);
    });

    public bool ShowAddressComparison => AddressComparison is not null;
    public string? AddressComparison
    {
        get
        {
            if (SessionActions is not { SelectedLaunchProfile: { } selection, HasOwnedSession: false } session ||
                session.Configuration is not { IsDirty: false, HasPendingProfileEdit: false, Draft: { } draft } ||
                !session.ProfileChoices.Contains(selection))
            {
                return null;
            }

            var selected = SelectedConnectionEndpoint;

            if (selected is null && SelectedObservedDevice is { TransportKind: AdbTransportKind.Network } network)
            {
                selected = ObservedRoute(network)?.Endpoint;
            }

            DeviceProfile? profile = draft.Profiles.FirstOrDefault(item => item.Id == selection.Id);

            if (selected is null || profile is null || profile.ConnectionEndpoint == selected)
            {
                return null;
            }

            return $"{text.Get("devices.live.savedWifi")} · {profile.ConnectionEndpoint?.ToString() ?? "—"}\n" +
                $"{text.Get("devices.live.selectedWifi")} · {selected}";
        }
    }

    private void RefreshPhoneActions()
    {
        OnPropertyChanged(nameof(HasRunningMirror));
        OnPropertyChanged(nameof(BackupHint));
        OnPropertyChanged(nameof(ShowBackupHint));
        OnPropertyChanged(nameof(AddressComparison));
        OnPropertyChanged(nameof(ShowAddressComparison));
        RefreshUsbWatch();
    }

    internal override void RefreshLanguage()
    {
        UpdatePhoneCards();
        base.RefreshLanguage();
    }
}

public sealed partial class DeviceSessionViewModel
{
    internal void SelectProfileForReview()
    {
        if (!profiles.HasUnstagedChanges && SelectedLaunchProfile is { } profile && ProfileChoices.Contains(profile))
        {
            profiles.SelectedProfile = profile;
        }
    }
}
