using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Windows.Input;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Infrastructure.Configuration;

namespace ScrcpySeamless.Desktop.Presentation;

/// <summary>One selectable saved profile without implying current device availability.</summary>
public sealed record SavedProfileChoice(ProfileId Id, string Label);

/// <summary>A localized transport preference choice for saved profile policy.</summary>
public sealed class ProfileTransportChoice(TransportPreference value, PresentationText text, string key) : LocalizedChoice(text, key)
{
    public TransportPreference Value { get; } = value;
}

/// <summary>Edits saved profiles in a detached v2 draft or isolated preview memory.</summary>
public sealed class ProfilesViewModel : ObservableViewModel
{
    private readonly PresentationText text;
    private readonly ConfigurationEditSession? session;
    private DevicesViewModel? observedDevices;
    private ConfigurationWorkspaceViewModel? workspace;
    private readonly IReadOnlyList<DeviceProfile> previewBaseline;
    private readonly List<DeviceProfile> previewDraft;
    private SavedProfileChoice? selectedProfile;
    private DeviceProfile? selectedBaseline;
    private ProfileId? editingId;
    private DeviceId? editingDeviceId;
    private string alias = string.Empty;
    private string usbSerial = string.Empty;
    private string mdnsService = string.Empty;
    private string pairingEndpoint = string.Empty;
    private string connectionEndpoint = string.Empty;
    private ConnectionPreferences connection = new();
    private bool deleteConfirmationVisible;
    private string? validationMessage;
    private string? statusMessage;
    private bool showStatusByDevice;
    private bool isApplying;

    /// <summary>Creates an editor; without a session it operates only on isolated preview memory.</summary>
    public ProfilesViewModel(
        PresentationText text,
        ConfigurationEditSession? session = null,
        IReadOnlyList<DeviceProfile>? previewProfiles = null)
    {
        this.text = text;
        text.Track(this);
        this.session = session;
        previewBaseline = previewProfiles?.ToArray() ?? [];
        previewDraft = [.. previewBaseline];
        TransportChoices =
        [
            new(TransportPreference.Automatic, text, "profiles.transport.automatic"),
            new(TransportPreference.UsbOnly, text, "profiles.transport.usb"),
            new(TransportPreference.NetworkOnly, text, "profiles.transport.network"),
        ];
        Profiles = [];
        NewCommand = new ActionCommand(BeginNewProfile);
        UseObservedTransportCommand = new ActionCommand(() => TryUseSelectedTransport());
        SaveDraftCommand = new ActionCommand(SaveToDraft);
        CancelCommand = new ActionCommand(Cancel);
        DiscardProfilesCommand = new ActionCommand(DiscardProfileChanges);
        CancelEditorCommand = new ActionCommand(CancelEditorChanges);
        RequestDeleteCommand = new ActionCommand(RequestDelete);
        ConfirmDeleteCommand = new ActionCommand(ConfirmDelete);
        KeepCommand = new ActionCommand(() => DeleteConfirmationVisible = false);
        RefreshFromDraft();
    }

    public string Title => text.Get("profiles.title");
    public string Subtitle => text.Get("profiles.subtitle");
    public string ListLabel => text.Get("profiles.list");
    public string EmptyLabel => text.Get("profiles.empty");
    public string AddLabel => text.Get("profiles.add");
    public string AliasLabel => text.Get("profiles.alias");
    public string UsbLabel => text.Get("profiles.usb");
    public string MdnsLabel => text.Get("profiles.mdns");
    public string PairingLabel => text.Get("profiles.pairing");
    public string ConnectionLabel => text.Get("profiles.connection");
    public string TransportLabel => text.Get("profiles.transport");
    public string ManualTransportLabel => text.Get("profiles.transport.manual");
    public string TransportHint => text.Get(SelectedTransport?.Value switch
    {
        TransportPreference.UsbOnly => "profiles.transport.usbHint",
        TransportPreference.NetworkOnly => "profiles.transport.networkHint",
        TransportPreference.Automatic => "profiles.transport.autoHint",
        _ => "profiles.transport.manualHint",
    });
    public string SaveDraftLabel => text.Get("profiles.saveDraft");
    public string ApplyLabel => text.Get("profiles.apply");
    public string CancelLabel => text.Get("profiles.cancel");
    public string DiscardProfilesLabel => text.Get("profiles.discardAll");
    public string DeleteLabel => text.Get("profiles.delete");
    public string ConfirmDeleteLabel => text.Get("profiles.confirmDelete");
    public string KeepLabel => text.Get("profiles.keep");
    public string PreviewLabel => text.Get("profiles.preview");
    public string UseObservedTransportLabel => text.Get("profiles.useObservedTransport");
    public string ObservedTransportHint => showStatusByDevice && StatusMessage is not null
        ? StatusMessage : text.Get("profiles.observedTransportHint");
    public string DetailsLabel => text.Get("profiles.details");
    public string ProfileIdLabel => text.Get("profiles.id");
    public string AddressHint => text.Get("profiles.addressHint");
    public string MissingConnectionHint => text.Get("profiles.missingConnection");
    public string SaveScope => text.Get("profiles.saveScope");
    public ObservableCollection<SavedProfileChoice> Profiles { get; }
    public IReadOnlyList<ProfileTransportChoice> TransportChoices { get; }
    public ICommand NewCommand { get; }
    public ICommand UseObservedTransportCommand { get; }
    public ICommand SaveDraftCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand DiscardProfilesCommand { get; }
    public ICommand CancelEditorCommand { get; }
    public ICommand RequestDeleteCommand { get; }
    public ICommand ConfirmDeleteCommand { get; }
    public ICommand KeepCommand { get; }
    public bool IsPreview => session is null;
    public ConfigurationWorkspaceViewModel? Workspace => workspace;
    public string ReconnectLabel => text.Get("profiles.reconnect");
    public bool HasObservedTransportSource => observedDevices is not null;
    public bool CanEdit => session is null || session.Draft is not null && !session.IsBusy &&
        !session.RequiresReload && (workspace?.CanEdit ?? true);
    public bool IsEditing => editingId.HasValue;
    public bool HasNoProfiles => Profiles.Count == 0;
    public bool ShowEmptyHint => HasNoProfiles && !IsEditing;
    public bool NeedsConnection => IsEditing && !IsPreview && !HasValidation &&
        UsbSerial.Length == 0 && ConnectionEndpoint.Length == 0 && MdnsService.Length == 0;
    public bool ShowSaveScope => !IsPreview && IsDirty;
    public bool ShowFooterStatus => !showStatusByDevice && StatusMessage is not null;
    public bool HasValidation => ValidationMessage is not null;
    public bool CanSaveDraft => CanEdit && IsEditing && !HasValidation && HasUnstagedChanges && !isApplying;
    public bool CanApply => CanEdit && !IsPreview && !HasValidation && IsDirty && !isApplying;
    public bool CanCancel => CanEdit && IsDirty && !isApplying;
    public bool CanDiscardProfiles => CanEdit && !isApplying && session is not null &&
        (HasUnstagedChanges || session.HasProfileChanges);
    public bool CanDelete => CanEdit && selectedBaseline is not null && !isApplying;
    public bool HasUnstagedChanges => IsEditing && !EditorMatchesSelectedBaseline();
    public bool IsDirty => HasUnstagedChanges || (session?.IsDirty ??
        !previewDraft.SequenceEqual(previewBaseline));
    public string? EditingId => editingId?.ToString();

    /// <summary>Offers fresh Devices observations to the normal editor without starting discovery.</summary>
    public void AttachObservedDevices(DevicesViewModel source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (IsPreview || observedDevices is not null)
        {
            throw new InvalidOperationException("Only one live transport source may be attached to a normal profile editor.");
        }

        observedDevices = source;
        OnPropertyChanged(nameof(HasObservedTransportSource));
    }

    /// <summary>Copies the selected route into its matching visible draft fields.</summary>
    public bool TryUseSelectedTransport()
    {
        if (!CanEdit || !IsEditing || observedDevices is null)
        {
            StatusMessage = text.Get("profiles.associationUnavailable");
            return false;
        }

        if (HasUnstagedChanges && !IsPristineNewEditor())
        {
            SetDeviceStatus("profiles.associationUnstaged");
            return false;
        }

        AdbDevice? selectedDevice = observedDevices.SelectedObservedDevice;

        if (selectedDevice is null || selectedDevice.State != AdbDeviceState.Device)
        {
            SetDeviceStatus("profiles.associationSelectFresh");
            return false;
        }

        if (selectedDevice.TransportKind == AdbTransportKind.Usb)
        {
            UsbSerial = selectedDevice.Serial;
            SetDeviceStatus(HasUnstagedChanges ? "profiles.associationUsbDraft" : "profiles.associationUnchanged");
            return true;
        }

        if (selectedDevice.TransportKind == AdbTransportKind.Network)
        {
            if (observedDevices.ObservedRoute(selectedDevice) is not { } route)
            {
                SetDeviceStatus("profiles.associationNetworkNeedsEndpoint");
                return false;
            }

            ConnectionEndpoint = route.Endpoint.ToString();

            if (route.Service is { } service)
            {
                MdnsService = service.Value;
            }

            SetDeviceStatus(HasUnstagedChanges ? "profiles.associationNetworkDraft" : "profiles.associationUnchanged");
            return true;
        }

        SetDeviceStatus("profiles.associationUnknownRoute");
        return false;
    }

    /// <summary>Routes group Apply and Cancel through the owner that synchronizes options and profiles.</summary>
    public void AttachWorkspace(ConfigurationWorkspaceViewModel configuration)
    {
        workspace = configuration;
        configuration.AttachProfileEditor(this);
        configuration.PropertyChanged += OnWorkspaceChanged;
        NotifyActionState();
    }

    /// <summary>Refreshes profile action availability when the shared authority changes.</summary>
    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(ConfigurationWorkspaceViewModel.IsDirty) && session?.IsDirty == true)
        {
            StatusMessage = null;
        }

        if (eventArgs.PropertyName is nameof(ConfigurationWorkspaceViewModel.CanEdit) or
            nameof(ConfigurationWorkspaceViewModel.Status) or nameof(ConfigurationWorkspaceViewModel.IsDirty))
        {
            NotifyActionState();
        }
    }

    public SavedProfileChoice? SelectedProfile
    {
        get => selectedProfile;
        set
        {
            if (!CanEdit)
            {
                return;
            }

            if (selectedProfile == value)
            {
                return;
            }

            if (HasUnstagedChanges)
            {
                StatusMessage = text.Get("profiles.saveOrCancelFirst");
                OnPropertyChanged();
                return;
            }

            SetProperty(ref selectedProfile, value);
            LoadEditor(value is null ? null : CurrentProfiles().FirstOrDefault(profile => profile.Id == value.Id));
        }
    }

    public string Alias { get => alias; set => ChangeText(ref alias, value); }
    public string UsbSerial { get => usbSerial; set => ChangeText(ref usbSerial, value); }
    public string MdnsService { get => mdnsService; set => ChangeText(ref mdnsService, value); }
    public string PairingEndpoint { get => pairingEndpoint; set => ChangeText(ref pairingEndpoint, value); }
    public string ConnectionEndpoint { get => connectionEndpoint; set => ChangeText(ref connectionEndpoint, value); }

    // A legacy manual profile keeps its explicit row selection until a mode is chosen.
    public ProfileTransportChoice? SelectedTransport
    {
        get => connection.AllowFallback ? TransportChoices[0] :
            TransportChoices.FirstOrDefault(choice => choice.Value != TransportPreference.Automatic &&
                choice.Value == connection.PreferredTransport);
        set
        {
            if (!CanEdit || value is null || value == SelectedTransport || !TransportChoices.Contains(value))
            {
                return;
            }

            connection = new ConnectionPreferences
            {
                PreferredTransport = value.Value,
                AllowFallback = value.Value == TransportPreference.Automatic,
            };
            OnPropertyChanged();
            OnPropertyChanged(nameof(TransportHint));
            ValidateEditor();
        }
    }

    public bool DeleteConfirmationVisible
    {
        get => deleteConfirmationVisible;
        private set => SetProperty(ref deleteConfirmationVisible, value);
    }

    public string? ValidationMessage
    {
        get => validationMessage;
        private set
        {
            if (SetProperty(ref validationMessage, value))
            {
                OnPropertyChanged(nameof(HasValidation));
            }
        }
    }

    public string? StatusMessage
    {
        get => statusMessage;
        private set => UpdateStatus(value, byDevice: false);
    }

    private void SetDeviceStatus(string key) => UpdateStatus(text.Get(key), byDevice: true);

    private void UpdateStatus(string? value, bool byDevice)
    {
        if (value == statusMessage && showStatusByDevice == byDevice)
        {
            return;
        }

        showStatusByDevice = byDevice;
        SetProperty(ref statusMessage, value, nameof(StatusMessage));
        OnPropertyChanged(nameof(ObservedTransportHint));
        OnPropertyChanged(nameof(ShowFooterStatus));
    }

    /// <summary>Refreshes the list after the owner loads or applies the canonical session.</summary>
    public void RefreshFromDraft()
    {
        ProfileId? previousId = editingId;
        Profiles.Clear();

        foreach (DeviceProfile profile in CurrentProfiles())
        {
            Profiles.Add(new SavedProfileChoice(profile.Id, LabelFor(profile)));
        }

        OnPropertyChanged(nameof(HasNoProfiles));
        SavedProfileChoice? next = Profiles.FirstOrDefault(profile => profile.Id == previousId) ?? Profiles.FirstOrDefault();
        selectedProfile = next;
        OnPropertyChanged(nameof(SelectedProfile));
        LoadEditor(next is null ? null : CurrentProfiles().First(profile => profile.Id == next.Id));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanEdit));
    }

    /// <summary>Stages a new stable profile identity without reading devices or writing files.</summary>
    public void BeginNewProfile()
    {
        if (!CanEdit)
        {
            return;
        }

        if (HasUnstagedChanges)
        {
            StatusMessage = text.Get("profiles.saveOrCancelFirst");
            return;
        }

        selectedProfile = null;
        OnPropertyChanged(nameof(SelectedProfile));
        selectedBaseline = null;
        editingId = ProfileId.New();
        editingDeviceId = DeviceId.New();
        LoadFields(null);
        StatusMessage = null;
        ValidateEditor();
    }

    /// <summary>Stages the current editor from a button without writing persistent state.</summary>
    public void SaveToDraft() => TrySaveToDraft();

    /// <summary>Copies a valid editor into the detached draft and reports whether staging succeeded.</summary>
    public bool TrySaveToDraft()
    {
        if (!CanEdit)
        {
            return false;
        }

        if (!TryBuildProfile(out DeviceProfile? profile, out string? error))
        {
            ValidationMessage = error;
            return false;
        }

        if (!CanSaveDraft)
        {
            return !HasUnstagedChanges;
        }

        if (session is null)
        {
            int index = previewDraft.FindIndex(existing => existing.Id == profile.Id);

            if (index < 0)
            {
                previewDraft.Add(profile);
            }
            else
            {
                previewDraft[index] = profile;
            }
        }
        else
        {
            session.UpsertProfile(profile);
            workspace?.OnProfileDraftChanged();
        }

        RefreshFromDraft();
        StatusMessage = IsPreview ? null : text.Get("profiles.staged");
        return true;
    }

    /// <summary>Applies the shared valid v2 draft through the revision-aware session.</summary>
    public async Task<ConfigurationSessionApplyResult?> ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApply)
        {
            return null;
        }

        if (HasUnstagedChanges && !TrySaveToDraft())
        {
            return null;
        }

        isApplying = true;
        NotifyActionState();

        try
        {
            ConfigurationSessionApplyResult result = workspace is null
                ? await session!.ApplyAsync(cancellationToken)
                : await workspace.ApplyAsync(cancellationToken);
            if (result.Status == ConfigurationSessionApplyStatus.Applied)
            {
                RefreshFromDraft();
            }

            StatusMessage = text.Get(result.Status switch
            {
                ConfigurationSessionApplyStatus.Applied => "profiles.applied",
                ConfigurationSessionApplyStatus.RevisionConflict => "profiles.conflict",
                ConfigurationSessionApplyStatus.Invalid => "profiles.invalidDraft",
                ConfigurationSessionApplyStatus.NoChanges => "profiles.noChanges",
                _ => "profiles.applyFailed",
            });

            return result;
        }
        finally
        {
            isApplying = false;
            NotifyActionState();
        }
    }

    /// <summary>Discards unstaged editor input and the detached session draft.</summary>
    public void Cancel()
    {
        if (!CanEdit)
        {
            return;
        }

        if (session is null)
        {
            previewDraft.Clear();
            previewDraft.AddRange(previewBaseline);
        }
        else
        {
            if (workspace is null)
            {
                session.CancelChanges();
            }
            else
            {
                workspace.CancelChanges();
            }
        }

        DeleteConfirmationVisible = false;
        RefreshFromDraft();
        StatusMessage = text.Get("profiles.cancelled");
    }

    private void DiscardProfileChanges()
    {
        if (!CanDiscardProfiles)
        {
            return;
        }

        session!.CancelProfileChanges();
        RefreshFromDraft();
        workspace?.OnProfileDraftChanged();
        StatusMessage = text.Get("profiles.discardedAll");
    }

    /// <summary>Discards only visible editor input while retaining other staged draft edits.</summary>
    public void CancelEditorChanges()
    {
        if (!CanEdit)
        {
            return;
        }

        if (selectedBaseline is null)
        {
            RefreshFromDraft();
            return;
        }

        LoadEditor(selectedBaseline);
        StatusMessage = text.Get("profiles.editorCancelled");
    }

    /// <summary>Requires a second explicit action before deleting a saved profile.</summary>
    private void RequestDelete()
    {
        if (HasUnstagedChanges)
        {
            StatusMessage = text.Get("profiles.saveOrCancelFirst");
            return;
        }

        if (CanDelete)
        {
            DeleteConfirmationVisible = true;
        }
    }

    /// <summary>Stages deletion without touching persisted configuration until Apply.</summary>
    private void ConfirmDelete()
    {
        if (!DeleteConfirmationVisible || !CanDelete || selectedBaseline is null || HasUnstagedChanges)
        {
            return;
        }

        if (session is null)
        {
            previewDraft.RemoveAll(profile => profile.Id == selectedBaseline.Id);
        }
        else
        {
            session.DeleteProfile(selectedBaseline.Id);
            workspace?.OnProfileDraftChanged();
        }

        DeleteConfirmationVisible = false;
        selectedBaseline = null;
        editingId = null;
        RefreshFromDraft();
        StatusMessage = IsPreview ? null : text.Get("profiles.deletedDraft");
    }

    /// <summary>Copies a selected profile into editable text fields without changing the draft.</summary>
    private void LoadEditor(DeviceProfile? profile)
    {
        selectedBaseline = profile;
        editingId = profile?.Id;
        editingDeviceId = profile?.DeviceIdentity;
        DeleteConfirmationVisible = false;
        LoadFields(profile);
        ValidateEditor();
    }

    /// <summary>Loads each visible field while retaining canonical endpoint formatting.</summary>
    private void LoadFields(DeviceProfile? profile)
    {
        alias = profile?.Alias ?? string.Empty;
        usbSerial = profile?.UsbIdentity?.Value ?? string.Empty;
        mdnsService = profile?.MdnsIdentity?.Value ?? string.Empty;
        pairingEndpoint = profile?.PairingEndpoint?.ToString() ?? string.Empty;
        connectionEndpoint = profile?.ConnectionEndpoint?.ToString() ?? string.Empty;
        connection = profile?.Connection ?? new ConnectionPreferences();
        OnPropertyChanged(nameof(Alias));
        OnPropertyChanged(nameof(UsbSerial));
        OnPropertyChanged(nameof(MdnsService));
        OnPropertyChanged(nameof(PairingEndpoint));
        OnPropertyChanged(nameof(ConnectionEndpoint));
        OnPropertyChanged(nameof(SelectedTransport));
        OnPropertyChanged(nameof(TransportHint));
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(EditingId));
        OnPropertyChanged(nameof(ShowEmptyHint));
    }

    /// <summary>Validates visible raw input before constructing a profile for staging.</summary>
    private bool TryBuildProfile([NotNullWhen(true)] out DeviceProfile? profile, out string? error)
    {
        profile = null;
        error = null;

        if (!editingId.HasValue)
        {
            return false;
        }

        bool invalidAlias = alias.Length > 128 || (alias.Length > 0 &&
            (string.IsNullOrWhiteSpace(alias) || alias.Any(char.IsControl)));
        bool invalidUsb = usbSerial.Length > 0 &&
            (string.IsNullOrWhiteSpace(usbSerial) || usbSerial.Any(char.IsControl));
        bool invalidMdns = mdnsService.Length > 0 &&
            (string.IsNullOrWhiteSpace(mdnsService) || mdnsService.Any(char.IsControl));

        if (invalidAlias || invalidUsb || invalidMdns)
        {
            error = text.Get(invalidAlias ? "profiles.validation.alias"
                : invalidUsb ? "profiles.validation.usb" : "profiles.validation.mdns");
            return false;
        }

        if (pairingEndpoint.Length > 0 && !NetworkEndpoint.TryParse(pairingEndpoint, out _))
        {
            error = text.Get("profiles.validation.pairing");
            return false;
        }

        if (connectionEndpoint.Length > 0 && !NetworkEndpoint.TryParse(connectionEndpoint, out _))
        {
            error = text.Get("profiles.validation.connection");
            return false;
        }

        profile = new DeviceProfile
        {
            Id = editingId.Value,
            DeviceIdentity = editingDeviceId,
            Alias = alias.Length == 0 ? null : alias,
            UsbIdentity = usbSerial.Length == 0 ? null : new UsbSerial(usbSerial),
            MdnsIdentity = mdnsService.Length == 0 ? null : new MdnsServiceName(mdnsService),
            PairingEndpoint = pairingEndpoint.Length == 0 ? null : NetworkEndpoint.Parse(pairingEndpoint),
            ConnectionEndpoint = connectionEndpoint.Length == 0 ? null : NetworkEndpoint.Parse(connectionEndpoint),
            Connection = connection,
        };

        if (profile.Validate("Profile").Count != 0)
        {
            error = text.Get(profile switch
            {
                { Connection.PreferredTransport: TransportPreference.UsbOnly, UsbIdentity: null } =>
                    "profiles.transport.missingUsb",
                _ when !profile.HasRequiredRoute() => "profiles.transport.missingNetwork",
                _ when profile.PairingEndpoint is not null && profile.PairingEndpoint == profile.ConnectionEndpoint =>
                    "profiles.validation.sameAddress",
                _ => "profiles.validation.profile",
            });
            profile = null;
            return false;
        }

        return true;
    }

    /// <summary>Updates one editor field without discarding invalid raw input.</summary>
    private void ChangeText(ref string field, string? value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!CanEdit)
        {
            return;
        }

        if (SetProperty(ref field, value ?? string.Empty, name))
        {
            ValidateEditor();
        }
    }

    /// <summary>Refreshes semantic validation and action availability after each edit.</summary>
    private void ValidateEditor()
    {
        StatusMessage = null;
        TryBuildProfile(out _, out string? error);
        ValidationMessage = error;

        if (HasUnstagedChanges)
        {
            DeleteConfirmationVisible = false;
        }

        NotifyActionState();
    }

    /// <summary>Notifies bindings whose state depends on the current editor or session.</summary>
    private void NotifyActionState()
    {
        OnPropertyChanged(nameof(HasUnstagedChanges));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(ShowSaveScope));
        OnPropertyChanged(nameof(NeedsConnection));
        OnPropertyChanged(nameof(CanSaveDraft));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanDiscardProfiles));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanEdit));
    }

    /// <summary>Returns the detached session profiles or the isolated preview profiles.</summary>
    private IReadOnlyList<DeviceProfile> CurrentProfiles() => session?.Draft?.Profiles ?? previewDraft;

    /// <summary>Presents a saved label without claiming a live connection.</summary>
    private string LabelFor(DeviceProfile profile) => profile.Alias ??
        profile.UsbIdentity?.Value ?? profile.MdnsIdentity?.Value ??
        profile.ConnectionEndpoint?.ToString() ?? profile.Id.ToString();

    /// <summary>Lets a new empty editor acquire its first selector without replacing entered text.</summary>
    private bool IsPristineNewEditor() => selectedBaseline is null && editingId.HasValue &&
        alias.Length == 0 && usbSerial.Length == 0 && mdnsService.Length == 0 &&
        pairingEndpoint.Length == 0 && connectionEndpoint.Length == 0 &&
        connection.PreferredTransport == TransportPreference.Automatic && connection.AllowFallback;

    /// <summary>Compares visible fields to the staged profile before switching selection.</summary>
    private bool EditorMatchesSelectedBaseline() => selectedBaseline is not null &&
        alias == (selectedBaseline.Alias ?? string.Empty) &&
        usbSerial == (selectedBaseline.UsbIdentity?.Value ?? string.Empty) &&
        mdnsService == (selectedBaseline.MdnsIdentity?.Value ?? string.Empty) &&
        pairingEndpoint == (selectedBaseline.PairingEndpoint?.ToString() ?? string.Empty) &&
        connectionEndpoint == (selectedBaseline.ConnectionEndpoint?.ToString() ?? string.Empty) &&
        connection.PreferredTransport == selectedBaseline.Connection.PreferredTransport &&
        connection.AllowFallback == selectedBaseline.Connection.AllowFallback;
}
