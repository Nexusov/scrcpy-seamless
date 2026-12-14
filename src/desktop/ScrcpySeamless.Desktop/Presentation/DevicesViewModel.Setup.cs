using System.Windows.Input;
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

    public bool ShowHeaderRefresh => IsLiveEnabled && IsWirelessSetupClosed && HasReadyDevice;
    public bool ShowDiscoveryCard => IsLiveEnabled && (IsWirelessSetupOpen
        ? HasObservedDevices || HasRunningMirror || DiscoveryState == LiveDiscoveryState.Error
        : !HasReadyDevice || ObservedDevices.Count != 1 || SessionActions?.ShowPhoneSummary != true);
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
    });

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
        OnPropertyChanged(nameof(ConnectionAdvice));
        OnPropertyChanged(nameof(CollapsedWifiHint));
        OnPropertyChanged(nameof(ConnectionFeedback));
        OnPropertyChanged(nameof(ConnectionVerified));
        OnPropertyChanged(nameof(HasPairNotice));
        OnPropertyChanged(nameof(HasConnectionNotice));
        OnPropertyChanged(nameof(ShowCodeEntry));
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
