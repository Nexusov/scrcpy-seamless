using System.Windows.Input;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Infrastructure.Configuration;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DevicesViewModel
{
    private bool enteringCode;
    private bool connectingStep;
    private bool savingPhone;
    private string? savePhoneError;
    private AsyncActionCommand? savePhoneCommand;
    private ICommand? enterCodeCommand;
    private ICommand? connectionStepCommand;
    private ICommand? pairingStepCommand;

    public string PairMethodLabel => text.Get("devices.flow.either");
    public string UseCodeLabel => text.Get("devices.flow.enterCode");
    public string SkipPairLabel => text.Get("devices.flow.skip");
    public string PairAgainLabel => text.Get("devices.flow.again");
    public string SavePhoneLabel => text.Get("devices.flow.save");
    public string SavePhoneHelp => text.Get(CanSavePhone ? "devices.flow.saveHelp" :
        SessionActions?.Configuration is { IsDirty: true } or { HasPendingProfileEdit: true }
            ? "devices.flow.unsaved" : "profiles.observedTransportHint");
    public string EditPhoneLabel => text.Get("devices.flow.edit");
    public string? SavePhoneError
    {
        get => savePhoneError;
        private set => SetProperty(ref savePhoneError, value);
    }

    private bool choosingPhone;

    public bool ChoosingPhone
    {
        get => choosingPhone;
        set
        {
            if (SetProperty(ref choosingPhone, value))
            {
                OnPropertyChanged(nameof(ShowDiscoveryCard));
            }
        }
    }

    public string SwitchPhoneLabel => text.Get("devices.flow.switchPhone");
    public string? LaunchLockedLabel => HasRunningMirror ? text.Get("devices.flow.launchLocked") : null;
    public bool ShowHeaderRefresh => IsLiveEnabled && IsWirelessSetupClosed && HasReadyDevice && !HasRunningMirror;
    public bool ShowSwitchPhone => ShowHeaderRefresh && ObservedDevices.Count > 1 && SessionActions?.ShowPhoneSummary == true;
    public bool ShowDiscoveryCard => IsLiveEnabled && !HasRunningMirror && (IsWirelessSetupOpen
        ? ConnectionVerified || DiscoveryState == LiveDiscoveryState.Error
        : !HasReadyDevice || SessionActions?.ShowPhoneSummary != true || ShowSwitchPhone && ChoosingPhone);
    public bool ShowConnectionStep => connectingStep;
    public bool ShowCodeEntry => enteringCode && !IsQrPairing;
    public bool ShowPairSuccess => connectingStep && PairingOutcome?.Paired == true;
    public string PairedLabel => text.Get("devices.flow.paired");
    public string ConnectionAdvice => text.Get(!IsDiscovering && ConnectionServices.Count == 0
        ? "devices.flow.manual" : "devices.live.connectionHelp");
    public bool ConnectionVerified => !IsConnecting && connectedEndpoint is not null &&
        connectedEndpoint == SelectedConnectionEndpoint && DiscoveryState == LiveDiscoveryState.Ready &&
        ObservedDevices.Any(row => row.Device is { State: AdbDeviceState.Device, TransportKind: AdbTransportKind.Network }
            && ObservedRoute(row.Device)?.Endpoint == connectedEndpoint);
    public bool InvalidConnection => IsManualConnection && !IsConnecting && ManualConnectionEndpoint.Length > 0 &&
        ResolveConnectionEndpoint() is null;
    public string? ConnectionFeedback
    {
        get
        {
            if (InvalidConnection)
            {
                return text.Get("devices.live.connectInvalid");
            }

            if (connectedEndpoint is null)
            {
                return ConnectionMessage;
            }

            if (!ConnectionVerified)
            {
                return text.Get(IsDiscovering ? "devices.live.loading" : "devices.flow.unverified");
            }

            bool selected = SelectedObservedDevice is { TransportKind: AdbTransportKind.Network } device &&
                ObservedRoute(device)?.Endpoint == connectedEndpoint;
            return selected ? ConnectionHint : text.Get("devices.flow.ready");
        }
    }

    public bool HasPairNotice => !IsPairing && !ShowConnectionStep && PairingMessage is not null;
    public bool HasConnectionNotice => InvalidConnection ||
        (!IsConnecting && !IsDiscovering && ConnectionMessage is not null && !ConnectionVerified);
    public string CollapsedWifiHint => ShowPairSuccess && connectedEndpoint is null
        ? $"{PairedLabel} {ConnectLabel}" : !ShowConnectionStep ? PairingMessage ?? WifiHint : WifiHint;

    private void ClearConnectionFeedback()
    {
        if (IsConnecting)
        {
            return;
        }

        connectedEndpoint = null;
        ConnectionMessage = null;
        OnPropertyChanged(nameof(ConnectedEndpointLabel));
    }

    public ICommand EnterCodeCommand => enterCodeCommand ??= new ActionCommand(() =>
    {
        enteringCode = true;
        OnPropertyChanged(nameof(ShowCodeEntry));
    });

    public ICommand ConnectionStepCommand => connectionStepCommand ??= new ActionCommand(() =>
    {
        if (!IsPairing && !IsConnecting)
        {
            if (ConnectionServices.Count == 0 && !IsDiscovering)
            {
                ShowManualConnection();
                return;
            }

            SetConnectionStep(true);
        }
    });

    public ICommand PairingStepCommand => pairingStepCommand ??= new ActionCommand(() =>
    {
        if (IsPairing || IsConnecting)
        {
            return;
        }

        ResetWirelessSetup();
    });

    private void ResetWirelessSetup()
    {
        PairingOutcome = null;
        PairingMessage = null;
        ManualConnectionEndpoint = string.Empty;
        SelectedConnectionService = null;
        UseDiscoveredConnection();
        ManualPairingEndpoint = string.Empty;
        PairingCode = string.Empty;
        enteringCode = false;
        UseDiscoveredPairing();
        ClearConnectionFeedback();
        SetConnectionStep(false);
    }

    private sealed record WifiSetup(PhoneSearch Search, bool SaveFirst);

    private WifiSetup? SetupContext() =>
        IsWirelessSetupOpen && ShowConnectionStep && !WatchUsb &&
        SessionActions is { HasOwnedSession: false, IsShuttingDown: false,
            Configuration: { IsDirty: false, HasPendingProfileEdit: false, IsBusy: false, RequiresReload: false } } entry
            ? new WifiSetup(CaptureSelection(entry), ShowGuidedSetup && entry.CanSaveFirstPhone) : null;

    private async Task ConfirmSetupAsync(WifiSetup? setup, long generation, NetworkEndpoint endpoint,
        CancellationToken cancellationToken)
    {
        long scan = discoveryGeneration + 1;
        await RefreshCoreAsync(cancellationToken, awaitPublication: true);

        if (setup is null || setup != SetupContext() || !CurrentConnection() ||
            connectionServicesFresh && ConnectionServices.Count(row => row.Service.Endpoint == endpoint) > 1 ||
            pairingServicesFresh && PairingServices.Any(row => row.Service.Endpoint == endpoint))
        {
            return;
        }

        var matches = ObservedDevices.Where(row => row.Device.TransportKind == AdbTransportKind.Network &&
            ObservedRoute(row.Device)?.Endpoint == endpoint).Take(2).ToArray();

        if (matches is not [var choice] || choice.Device.State != AdbDeviceState.Device)
        {
            return;
        }

        var entry = setup.Search.Entry;

        if (entry.Configuration.Draft?.Profiles is { Count: > 0 } profiles &&
            (UniqueWifiMatch(profiles, choice.Device) is not { } known || !HasWifiRoute(known)))
        {
            return;
        }

        SelectConnection(choice);

        if (setup.SaveFirst && CanSavePhone)
        {
            await SavePhoneAsync();
        }

        if (!CurrentConnection() || !ReferenceEquals(SessionActions, entry) ||
            SelectedDeviceChoice != choice || entry.SelectedLaunchProfile is null ||
            entry.SelectedLaunchProfile != UniqueWifiProfile(choice.Device) || !CanCloseWirelessSetup)
        {
            return;
        }

        ResetWirelessSetup();
        CloseWirelessSetup();

        bool CurrentConnection() => !cancellationToken.IsCancellationRequested && CanRefresh &&
            scan == discoveryGeneration && generation == connectionGeneration && connectedEndpoint == endpoint &&
            ConnectionVerified;
    }

    private void SetConnectionStep(bool value)
    {
        connectingStep = value;
        OnPropertyChanged(nameof(ShowConnectionStep));
        OnPropertyChanged(nameof(ShowPairSuccess));
        OnPropertyChanged(nameof(ShowCodeEntry));
        OnPropertyChanged(nameof(SelectedConnectionEndpoint));
        OnPropertyChanged(nameof(CanConnect));
    }

    private void RefreshSetup()
    {
        OnPropertyChanged(nameof(ShowDiscoveryCard));
        OnPropertyChanged(nameof(ShowHeaderRefresh));
        OnPropertyChanged(nameof(ShowSwitchPhone));
        OnPropertyChanged(nameof(LaunchLockedLabel));

        if (!ShowSwitchPhone)
        {
            ChoosingPhone = false;
        }

        OnPropertyChanged(nameof(ConnectionAdvice));
        OnPropertyChanged(nameof(CollapsedWifiHint));
        OnPropertyChanged(nameof(ConnectionFeedback));
        OnPropertyChanged(nameof(ConnectionVerified));
        OnPropertyChanged(nameof(HasPairNotice));
        OnPropertyChanged(nameof(HasConnectionNotice));
        OnPropertyChanged(nameof(ShowCodeEntry));
        OnPropertyChanged(nameof(ConnectLabel));
        OnPropertyChanged(nameof(CanSavePhone));
        OnPropertyChanged(nameof(SavePhoneHelp));
        savePhoneCommand?.NotifyCanExecuteChanged();
    }

    public bool CanSavePhone => !savingPhone && ShowProfileStep && CanRefresh &&
        SessionActions is { CanSaveFirstPhone: true } && SelectedObservedDevice is { } device &&
        (device.TransportKind == AdbTransportKind.Usb ||
         device.TransportKind == AdbTransportKind.Network && ObservedRoute(device) is not null);

    public ICommand SavePhoneCommand => savePhoneCommand ??= new AsyncActionCommand(
        SavePhoneAsync, () => CanSavePhone, _ => SavePhoneError = text.Get("devices.flow.failed"));

    internal async Task SavePhoneAsync()
    {
        if (!CanSavePhone || SessionActions is not { } entry || SelectedDeviceChoice is not { } choice)
        {
            return;
        }

        savingPhone = true;
        SavePhoneError = null;
        RefreshSetup();
        try
        {
            if (!await entry.SaveFirstPhoneAsync(choice))
            {
                SavePhoneError = text.Get("devices.flow.failed");
            }
        }
        catch (Exception)
        {
            SavePhoneError = text.Get("devices.flow.failed");
        }
        finally
        {
            savingPhone = false;
            RefreshSetup();
        }
    }
}

public sealed partial class DeviceSessionViewModel
{
    internal bool CanSaveFirstPhone => !IsShuttingDown && !HasOwnedSession && profiles.CanEdit &&
        profiles.HasNoProfiles && !profiles.IsEditing && !configuration.IsDirty && !configuration.HasPendingProfileEdit;

    internal async Task<bool> SaveFirstPhoneAsync(ObservedDeviceChoice choice)
    {
        if (!CanSaveFirstPhone || !ReferenceEquals(devices.SelectedDeviceChoice, choice))
        {
            return false;
        }

        profiles.BeginNewProfile();
        if (!profiles.TryUseSelectedTransport())
        {
            profiles.CancelEditorChanges();
            return false;
        }

        if (choice.Device.TransportKind == AdbTransportKind.Network && devices.SelectedServiceForSave() is { } service)
        {
            profiles.MdnsService = service.Value;
        }

        if (choice.Device.Model is { Length: > 0 and <= 128 } model &&
            !string.IsNullOrWhiteSpace(model) && !model.Any(char.IsControl))
        {
            profiles.Alias = model;
        }

        var result = await profiles.ApplyAsync();
        if (result?.Status != ConfigurationSessionApplyStatus.Applied)
        {
            return false;
        }

        if (ReferenceEquals(devices.SessionActions, this) && ReferenceEquals(devices.SelectedDeviceChoice, choice) &&
            !HasOwnedSession && !IsShuttingDown && SelectedLaunchProfile is null && ProfileChoices.Count == 1)
        {
            SelectedLaunchProfile = ProfileChoices[0];
        }

        return true;
    }
}
