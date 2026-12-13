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
    public string Label => Selected ? $"✓ {label}" : label;
    public string Description => Selected ? $"{selectedLabel} · {description}" : description;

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
    private IReadOnlyDictionary<ulong, string> networkIdentities = new Dictionary<ulong, string>();
    public IReadOnlyList<PhoneCard> PhoneCards { get; private set; } = [];
    public string RouteSnapshotLabel => text.Get("devices.live.snapshot");
    public bool HasRunningMirror => SessionActions?.HasOwnedSession == true;

    // The association lasts one scan. It never grants launch authority or changes a profile.
    private async Task<IReadOnlyDictionary<ulong, string>> ReadNetworkIdentitiesAsync(
        AdbResult<IReadOnlyList<AdbDevice>> result, CancellationToken token)
    {
        Dictionary<ulong, string> matches = [];

        if (result is not { IsSuccess: true, Value: { } rows } ||
            connectionGateway is not IAdbTransportIdentity reader ||
            !rows.Any(IsReadyUsb))
        {
            return matches;
        }

        var network = rows.Where(device => device is
            { State: AdbDeviceState.Device, TransportKind: AdbTransportKind.Network, TransportId: > 0 })
            .Take(MaxParallelIdentityChecks)
            .Where(device => rows.Count(other => other.TransportId == device.TransportId) == 1 &&
                rows.Count(other => other.Serial == device.Serial) == 1);
        var observations = await Task.WhenAll(network.Select(async device =>
        {
            ulong id = device.TransportId!.Value;
            var observation = await reader.ReadTransportSerialAsync(id, token);
            return (id, observation);
        }));

        foreach (var (id, observation) in observations)
        {
            if (observation is { IsSuccess: true, Value: { } serial } &&
                rows.Count(row => row.Serial == serial) == 1 &&
                rows.Any(row => IsReadyUsb(row) && row.Serial == serial))
            {
                matches.Add(id, serial);
            }
        }

        return matches;
    }

    private static bool IsReadyUsb(AdbDevice device) =>
        device is { State: AdbDeviceState.Device, TransportKind: AdbTransportKind.Usb } &&
        !string.IsNullOrWhiteSpace(device.Serial) &&
        !device.Serial.Equals("unknown", StringComparison.OrdinalIgnoreCase) && !device.Serial.Contains('?');

    private void UpdatePhoneCards()
    {
        var cards = new List<PhoneCard>();
        var linkedRoutes = ObservedDevices.Where(row =>
            row.Device.TransportId is { } id && networkIdentities.ContainsKey(id))
            .ToLookup(row => networkIdentities[row.Device.TransportId!.Value]);

        foreach (var row in ObservedDevices)
        {
            if (row.Device.TransportId is { } id && networkIdentities.ContainsKey(id))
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

        PhoneConnection Connection(ObservedDeviceChoice choice) =>
            new(choice, $"{RouteLabel(choice.Device)} · {StateLabel(choice.Device)}",
                DescribeObservedDevice(choice.Device), new ActionCommand(() => SelectConnection(choice)),
                text.Get("devices.live.selected")) { Selected = choice == SelectedDeviceChoice };
    }

    private void SelectConnection(ObservedDeviceChoice choice)
    {
        if (!IsLiveEnabled || DiscoveryState != LiveDiscoveryState.Ready ||
            !ObservedDevices.Any(current => ReferenceEquals(current, choice)))
        {
            return;
        }

        SelectedDeviceChoice = choice;

        if (SessionActions is { HasOwnedSession: false } entry &&
            UniqueUsbProfile(choice.Device) is { } profile)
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
                NetworkEndpoint.TryParse(network.Serial, out selected);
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
