using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Desktop.Views;
using ScrcpySeamless.Infrastructure.Adb;
using ScrcpySeamless.Infrastructure.Configuration;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

/// <summary>Protects explicit device selection and secret-free pairing presentation.</summary>
public sealed class LiveDevicesTests
{
    [Fact]
    public async Task DoctorSeparatesWirelessDiscoveryFromAdbAndNeverPairsOrConnects()
    {
        FakeGateway gateway = new()
        {
            Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success(
                [new AdbDevice("synthetic-selector", AdbDeviceState.Unauthorized, "Test", AdbTransportKind.Usb)]),
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Error(AdbFailureKind.MdnsUnavailable),
        };
        var devices = CreateDevices(gateway);
        devices.DoctorOpen = true;
        Assert.Equal(0, gateway.DiscoveryCalls);
        await devices.RefreshAsync(TestContext.Current.CancellationToken);
        devices.SelectedDeviceChoice = Assert.Single(devices.ObservedDevices);
        Assert.Contains(devices.DoctorRows, row => row.Value.Contains("authorization", StringComparison.Ordinal));
        Assert.Contains(devices.DoctorRows, row => row.Value.Contains("mDNS is unavailable", StringComparison.Ordinal));
        Assert.DoesNotContain(devices.DoctorRows, row => row.Value.Contains("synthetic-selector", StringComparison.Ordinal));

        gateway.Devices = AdbResult<IReadOnlyList<AdbDevice>>.Error(AdbFailureKind.TimedOut);
        gateway.Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
            [new("private-pair", AdbServiceKind.Pairing, NetworkEndpoint.Parse("private.local:41000"))]);
        await devices.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Contains(devices.DoctorRows, row => row.Value.Contains("timed out", StringComparison.Ordinal));
        Assert.Contains(devices.DoctorRows, row => row.Value.Contains("Pairing service found", StringComparison.Ordinal));
        Assert.DoesNotContain(devices.DoctorRows, row => row.Value.Contains("private", StringComparison.Ordinal));
        Assert.Null(devices.SelectedObservedDevice);
        Assert.Equal(2, gateway.ServiceCalls);
        Assert.Equal(0, gateway.PairingCalls);
        Assert.Null(gateway.ConnectedEndpoint);
    }

    /// <summary>A USB-scoped transport ID can recover a route omitted from Windows long listings.</summary>
    [Fact]
    public async Task MissingUsbPathUsesScopedEvidenceBeforeExplicitProfileAssociation()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"seamless-association-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "configuration.v2.json");

        try
        {
            ConfigurationEditSession session = new(new VersionedConfigurationStore(path));
            await session.LoadAsync(TestContext.Current.CancellationToken);
            ProfilesViewModel profiles = new(new PresentationText(), session);
            profiles.BeginNewProfile();
            profiles.Alias = "Friendly phone";
            profiles.UsbSerial = "previous-usb";
            profiles.PairingEndpoint = "192.0.2.8:37123";
            profiles.ConnectionEndpoint = "192.0.2.8:5555";
            profiles.SelectedTransport = profiles.TransportChoices.Single(item => item.Value == TransportPreference.UsbOnly);
            Assert.True(profiles.TrySaveToDraft());
            Assert.Equal(ConfigurationSessionApplyStatus.Applied,
                (await profiles.ApplyAsync(TestContext.Current.CancellationToken))?.Status);
            byte[] committed = File.ReadAllBytes(path);

            // Sanitized grammar from a later Windows capture, not the original failing refresh.
            ScriptedDiscoveryRunner runner = new();
            DevicesViewModel devices = CreateDevices(new AdbGateway(runner));
            await devices.RefreshAsync(TestContext.Current.CancellationToken);
            devices.SelectedDeviceChoice = Assert.Single(devices.ObservedDevices,
                choice => choice.Device.Serial == "SYNTHETIC_USB");
            profiles.AttachObservedDevices(devices);

            Assert.Equal(AdbTransportKind.Usb, devices.SelectedObservedDevice?.TransportKind);
            Assert.Contains("USB · Available", devices.SelectedDeviceChoice.Label);
            Assert.True(profiles.TryUseSelectedTransport());
            Assert.Equal("SYNTHETIC_USB", profiles.UsbSerial);
            Assert.Equal("Friendly phone", profiles.Alias);
            Assert.Equal("192.0.2.8:37123", profiles.PairingEndpoint);
            Assert.Equal("192.0.2.8:5555", profiles.ConnectionEndpoint);
            Assert.Equal(TransportPreference.UsbOnly, profiles.SelectedTransport?.Value);
            Assert.Equal(committed, File.ReadAllBytes(path));
            Assert.Equal("previous-usb", Assert.Single(session.Draft!.Profiles).UsbIdentity?.Value);

            Assert.True(profiles.TrySaveToDraft());
            Assert.Equal(committed, File.ReadAllBytes(path));
            Assert.Equal(ConfigurationSessionApplyStatus.Applied,
                (await profiles.ApplyAsync(TestContext.Current.CancellationToken))?.Status);
            Assert.Equal("SYNTHETIC_USB", Assert.Single(session.Baseline!.Profiles).UsbIdentity?.Value);
            Assert.False(Assert.Single(session.Baseline.Profiles).Connection.AllowFallback);
            Assert.Equal(["mdns services", "mdns check", "devices -l", "-d transport-id",
                "devices -l", "-t 24 shell getprop ro.serialno", "-t 22 shell getprop ro.serialno"], runner.Calls);
            Assert.Equal(2, Assert.Single(devices.PhoneCards).Connections.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A late USB probe cannot replace a newer discovery selection.</summary>
    [Fact]
    public async Task SupersededUsbProbeCannotPublishIntoNewerDiscovery()
    {
        SupersededDiscoveryRunner runner = new();
        DevicesViewModel devices = CreateDevices(new AdbGateway(runner));

        Task firstRefresh = devices.RefreshAsync(TestContext.Current.CancellationToken);
        await runner.ProbeEntered.WaitAsync(TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken);
        Task secondRefresh = devices.RefreshAsync(TestContext.Current.CancellationToken);
        runner.CompleteProbe();
        await Task.WhenAll(firstRefresh, secondRefresh);

        ObservedDeviceChoice current = Assert.Single(devices.ObservedDevices);
        Assert.Equal("192.0.2.9:5555", current.Device.Serial);
        Assert.Equal(AdbTransportKind.Network, current.Device.TransportKind);
        Assert.Null(devices.SelectedObservedDevice);
    }

    /// <summary>A proven USB selector fills only the visible profile field until both save steps.</summary>
    [Fact]
    public async Task SelectedUsbTransportRequiresExplicitProfileDraftAndApply()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"seamless-association-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "configuration.v2.json");

        try
        {
            ConfigurationEditSession session = new(new VersionedConfigurationStore(path));
            await session.LoadAsync(TestContext.Current.CancellationToken);
            ProfilesViewModel profiles = new(new PresentationText(), session);
            profiles.BeginNewProfile();
            profiles.Alias = "Friendly phone";
            profiles.UsbSerial = "old-usb";
            Assert.True(profiles.TrySaveToDraft());
            Assert.Equal(ConfigurationSessionApplyStatus.Applied,
                (await profiles.ApplyAsync(TestContext.Current.CancellationToken))?.Status);
            byte[] committed = File.ReadAllBytes(path);

            FakeGateway gateway = new()
            {
                Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success(
                    [new AdbDevice("actual-usb", AdbDeviceState.Device, "Friendly phone", AdbTransportKind.Usb)]),
            };
            DevicesViewModel devices = CreateDevices(gateway);
            await devices.RefreshAsync(TestContext.Current.CancellationToken);
            devices.SelectedDeviceChoice = Assert.Single(devices.ObservedDevices);
            Assert.Contains("Friendly phone · USB · Available · USB serial: actual-usb", devices.SelectedDeviceChoice.Label);
            profiles.AttachObservedDevices(devices);

            Assert.True(profiles.TryUseSelectedTransport());
            Assert.Equal("actual-usb", profiles.UsbSerial);
            Assert.Equal("Friendly phone", profiles.Alias);
            Assert.Equal(string.Empty, profiles.ConnectionEndpoint);
            Assert.Equal(string.Empty, profiles.PairingEndpoint);
            Assert.True(profiles.HasUnstagedChanges);
            Assert.Equal("old-usb", Assert.Single(session.Draft!.Profiles).UsbIdentity?.Value);
            Assert.Equal(committed, File.ReadAllBytes(path));

            Assert.True(profiles.TrySaveToDraft());
            Assert.Equal(committed, File.ReadAllBytes(path));
            Assert.Equal(ConfigurationSessionApplyStatus.Applied,
                (await profiles.ApplyAsync(TestContext.Current.CancellationToken))?.Status);
            Assert.Equal("actual-usb", Assert.Single(session.Baseline!.Profiles).UsbIdentity?.Value);

            profiles.BeginNewProfile();
            Assert.True(profiles.TryUseSelectedTransport());
            Assert.Equal("actual-usb", profiles.UsbSerial);
            Assert.Single(session.Baseline.Profiles);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Multiple, unknown, stale and dirty choices cannot silently replace profile input.</summary>
    [Fact]
    public async Task NetworkAssociationRequiresFreshExplicitRouteAndCleanEditor()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"seamless-association-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        try
        {
            ConfigurationEditSession session = new(new VersionedConfigurationStore(
                Path.Combine(directory, "configuration.v2.json")));
            await session.LoadAsync(TestContext.Current.CancellationToken);
            ProfilesViewModel profiles = new(new PresentationText(), session);
            profiles.BeginNewProfile();
            profiles.Alias = "Friendly phone";
            profiles.UsbSerial = "saved-usb";
            profiles.PairingEndpoint = "192.0.2.8:37123";
            profiles.ConnectionEndpoint = "192.0.2.8:5555";
            Assert.True(profiles.TrySaveToDraft());
            Assert.Equal(ConfigurationSessionApplyStatus.Applied,
                (await profiles.ApplyAsync(TestContext.Current.CancellationToken))?.Status);

            FakeGateway gateway = new()
            {
                Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success(
                [
                    new AdbDevice("192.0.2.9:5555", AdbDeviceState.Device, "Friendly phone", AdbTransportKind.Network),
                    new AdbDevice("opaque-route", AdbDeviceState.Device, "Friendly phone", AdbTransportKind.Unknown),
                    new AdbDevice("adb-synthetic._adb-tls-connect._tcp", AdbDeviceState.Device,
                        "Friendly phone", AdbTransportKind.Network),
                ]),
            };
            DevicesViewModel devices = CreateDevices(gateway);
            await devices.RefreshAsync(TestContext.Current.CancellationToken);
            profiles.AttachObservedDevices(devices);

            Assert.False(profiles.TryUseSelectedTransport());
            Assert.Equal("192.0.2.8:5555", profiles.ConnectionEndpoint);
            devices.SelectedDeviceChoice = devices.ObservedDevices[1];
            Assert.False(profiles.TryUseSelectedTransport());
            devices.SelectedDeviceChoice = devices.ObservedDevices[2];
            Assert.False(profiles.TryUseSelectedTransport());
            Assert.Contains("connection host:port", profiles.StatusMessage);
            devices.SelectedDeviceChoice = devices.ObservedDevices[0];
            profiles.Alias = "Unstaged edit";
            Assert.False(profiles.TryUseSelectedTransport());
            Assert.Equal("Unstaged edit", profiles.Alias);
            Assert.Equal("192.0.2.8:5555", profiles.ConnectionEndpoint);

            profiles.CancelEditorChanges();
            Assert.True(profiles.TryUseSelectedTransport());
            Assert.Equal("192.0.2.9:5555", profiles.ConnectionEndpoint);
            Assert.Equal("saved-usb", profiles.UsbSerial);
            Assert.Equal("192.0.2.8:37123", profiles.PairingEndpoint);
            profiles.CancelEditorChanges();
            gateway.Devices = AdbResult<IReadOnlyList<AdbDevice>>.Error(AdbFailureKind.Unavailable);
            await devices.RefreshAsync(TestContext.Current.CancellationToken);
            Assert.False(profiles.TryUseSelectedTransport());
            Assert.Equal("192.0.2.8:5555", profiles.ConnectionEndpoint);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A manual connection endpoint works without mDNS or a new pairing operation.</summary>
    [Fact]
    public async Task ManualConnectKeepsProfilePersistenceExplicit()
    {
        FakeGateway gateway = new();
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.ShowManualConnection();
        devices.ManualConnectionEndpoint = "phone.local:38211";

        Assert.True(devices.CanConnect);
        await devices.ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal("phone.local:38211", gateway.ConnectedEndpoint?.ToString());
        Assert.Equal(0, gateway.PairingCalls);
        Assert.Contains("Save the endpoint", devices.ConnectionMessage);
        Assert.Contains("phone.local:38211", devices.ConnectedEndpointLabel);
        Assert.Empty(devices.ObservedDevices);
        Assert.False(devices.ConnectionVerified);
        Assert.True(devices.HasConnectionNotice);
        Assert.DoesNotContain("Connected", devices.ConnectionFeedback);
    }

    [Fact]
    public async Task StartingAnotherPhoneCannotReuseThePreviousConnection()
    {
        FakeGateway gateway = new();
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.ShowManualConnection();
        devices.ManualConnectionEndpoint = "phone.local:39001";
        devices.PairingStepCommand.Execute(null);
        devices.ShowManualPairing();
        devices.ManualPairingEndpoint = "other.local:38002";
        devices.PairingCode = "012345";
        await devices.PairAsync(TestContext.Current.CancellationToken);
        Assert.True(devices.ShowPairSuccess);
        Assert.Empty(devices.ManualConnectionEndpoint);
        Assert.Null(devices.SelectedConnectionEndpoint);
        Assert.False(devices.CanConnect);
        Assert.Null(gateway.ConnectedEndpoint);
        devices.CloseWirelessSetup();
        devices.OpenWirelessSetup();
        Assert.True(devices.ShowPairSuccess);
        devices.DisposeLive();
    }

    [Fact]
    public async Task VerifiedWifiFeedbackRequiresTheCurrentAddressAndLiveDevice()
    {
        FakeGateway gateway = new()
        {
            Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success(
                [new AdbDevice("192.0.2.7:39001", AdbDeviceState.Device, "Demo", AdbTransportKind.Network)]),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.ShowManualConnection();
        devices.ManualConnectionEndpoint = "192.0.2.7:39001";
        await devices.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.True(devices.ConnectionVerified);
        Assert.Contains("Select the connection", devices.ConnectionFeedback);
        gateway.Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success([]);
        await devices.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.False(devices.ConnectionVerified);
        Assert.True(devices.HasConnectionNotice);
        devices.ManualConnectionEndpoint = "192.0.2.7:39002";
        Assert.Null(devices.ConnectionFeedback);
    }

    /// <summary>Close cancellation prevents a late connect result from updating the workspace.</summary>
    [Fact]
    public async Task ShutdownCancelsManualConnectAndItsLatePublication()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGateway gateway = new()
        {
            ConnectAsyncOverride = async (_, cancellationToken) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return AdbResult<bool>.Success(true);
            },
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.ShowManualConnection();
        devices.ManualConnectionEndpoint = "phone.local:38211";
        Task connecting = devices.ConnectAsync(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(await devices.ShutdownLiveAsync(TestContext.Current.CancellationToken));
        await connecting;
        Assert.False(devices.IsLiveEnabled);
        Assert.Null(devices.ConnectedEndpointLabel);
    }

    /// <summary>Closing waits for a cancelled connection even when a replacement has completed.</summary>
    [Fact]
    public async Task ShutdownRetainsCancelledConnectAfterReplacementCompletes()
    {
        TaskCompletionSource<AdbResult<bool>> releaseFirst =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        FakeGateway gateway = new()
        {
            ConnectAsyncOverride = (_, _) => Interlocked.Increment(ref attempts) == 1
                ? releaseFirst.Task
                : Task.FromResult(AdbResult<bool>.Success(true)),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.ShowManualConnection();
        devices.ManualConnectionEndpoint = "phone.local:38211";

        Task first = devices.ConnectAsync(TestContext.Current.CancellationToken);
        devices.CancelConnect();
        Task replacement = devices.ConnectAsync(TestContext.Current.CancellationToken);
        await replacement.WaitAsync(TestContext.Current.CancellationToken);
        string? settledEndpointLabel = devices.ConnectedEndpointLabel;

        Task<bool> shutdown = devices.ShutdownLiveAsync(TestContext.Current.CancellationToken);
        try
        {
            Assert.False(shutdown.IsCompleted);
            Assert.False(devices.CanCloseWirelessSetup);
            Assert.Equal(settledEndpointLabel, devices.ConnectedEndpointLabel);
        }
        finally
        {
            releaseFirst.SetResult(AdbResult<bool>.Success(true));
        }

        await first.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(await shutdown.WaitAsync(TestContext.Current.CancellationToken));
        Assert.True(devices.CanCloseWirelessSetup);
        Assert.Equal(settledEndpointLabel, devices.ConnectedEndpointLabel);
        Assert.Equal(2, attempts);
    }

    /// <summary>Shutdown sees a connect whose gateway has not returned its asynchronous task yet.</summary>
    [Fact]
    public async Task ShutdownOwnsConnectDuringSynchronousGatewayEntry()
    {
        TaskCompletionSource gatewayEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseGateway = new();
        FakeGateway gateway = new()
        {
            ConnectAsyncOverride = (_, _) =>
            {
                gatewayEntered.SetResult();
                releaseGateway.Wait();
                return Task.FromResult(AdbResult<bool>.Success(true));
            },
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.ShowManualConnection();
        devices.ManualConnectionEndpoint = "phone.local:38211";
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Task connecting = Task.Run(() => devices.ConnectAsync(cancellationToken), cancellationToken);
        await gatewayEntered.Task.WaitAsync(cancellationToken);

        Task<bool> shutdown = devices.ShutdownLiveAsync(cancellationToken);
        try
        {
            Assert.False(shutdown.IsCompleted);
            Assert.False(devices.CanCloseWirelessSetup);
        }
        finally
        {
            releaseGateway.Set();
        }

        await connecting.WaitAsync(cancellationToken);
        Assert.True(await shutdown.WaitAsync(cancellationToken));
        Assert.Null(devices.ConnectedEndpointLabel);
    }

    /// <summary>Attaching live services is inert until a user asks for refresh.</summary>
    [Fact]
    public void AttachmentNeverDiscoversOrPairsImplicitly()
    {
        FakeGateway gateway = new();
        DevicesViewModel devices = CreateDevices(gateway);

        Assert.True(devices.IsLiveEnabled);
        Assert.Equal(LiveDiscoveryState.Initial, devices.DiscoveryState);
        Assert.Null(devices.SelectedObservedDevice);
        Assert.Equal(0, gateway.DiscoveryCalls);
        Assert.Equal(0, gateway.PairingCalls);
        Assert.Throws<InvalidOperationException>(() =>
            new DevicesViewModel(StaticDevicePresentationSource.Preview(new PresentationText()), new PresentationText())
                .AttachLiveServices(new AdbDiscoveryService(gateway), new AdbPairingService(gateway), action => action()));
    }

    /// <summary>Only entering wireless setup starts discovery, never pairing.</summary>
    [Fact]
    public void OpeningWirelessSetupStartsOneSnapshotWithoutPairing()
    {
        FakeGateway gateway = new();
        DevicesViewModel devices = CreateDevices(gateway);

        devices.OpenWirelessSetup();

        Assert.True(devices.IsWirelessSetupOpen);
        Assert.Equal(1, gateway.ServiceCalls);
        Assert.Equal(1, gateway.DiscoveryCalls);
        Assert.Equal(0, gateway.PairingCalls);
    }

    /// <summary>Observed transports remain distinct and multiple candidates never select themselves.</summary>
    [Fact]
    public async Task RefreshRequiresExplicitCandidateSelectionAndReportsDeviceStates()
    {
        FakeGateway gateway = new()
        {
            Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success(
            [
                new AdbDevice("usb-a", AdbDeviceState.Device, "Phone"),
                new AdbDevice("usb-b", AdbDeviceState.Unauthorized, null),
                new AdbDevice("usb-c", AdbDeviceState.Offline, null),
            ]),
        };
        DevicesViewModel devices = CreateDevices(gateway);

        await devices.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(LiveDiscoveryState.Ready, devices.DiscoveryState);
        Assert.Equal(3, devices.ObservedDevices.Count);
        Assert.Null(devices.SelectedObservedDevice);
        Assert.Contains(devices.ObservedDevices, choice => choice.Device.State == AdbDeviceState.Unauthorized);
        Assert.Contains(devices.ObservedDevices, choice => choice.Device.State == AdbDeviceState.Offline);
        devices.SelectedDeviceChoice = devices.ObservedDevices[0];
        Assert.Equal("usb-a", devices.SelectedObservedDevice?.Serial);

        gateway.Devices = AdbResult<IReadOnlyList<AdbDevice>>.Error(AdbFailureKind.Unavailable);
        await devices.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(LiveDiscoveryState.Error, devices.DiscoveryState);
        Assert.Equal(3, devices.ObservedDevices.Count);
        Assert.True(devices.IsObservationStale);
        Assert.Null(devices.SelectedObservedDevice);
    }

    /// <summary>A single fresh pairing advertisement becomes the visible target.</summary>
    [Fact]
    public async Task RefreshPreselectsOnePairingServiceWithoutChoosingAConnectService()
    {
        FakeGateway gateway = new()
        {
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
            [
                new AdbMdnsService("pair", AdbServiceKind.Pairing,
                    NetworkEndpoint.Parse("192.0.2.8:37123")),
                new AdbMdnsService("connect", AdbServiceKind.Connection,
                    NetworkEndpoint.Parse("192.0.2.8:39123")),
            ]),
        };
        DevicesViewModel devices = CreateDevices(gateway);

        devices.OpenWirelessSetup();

        Assert.Equal("192.0.2.8:37123", devices.SelectedPairingService?.Service.Endpoint.ToString());
        devices.PairingCode = "123456";
        Assert.True(devices.CanPair);
        Assert.Equal(1, gateway.ServiceCalls);
    }

    /// <summary>Successful empty pairing discovery stays distinct from a visible USB transport.</summary>
    [Fact]
    public void EmptyPairingDiscoveryExplainsTheManualFallback()
    {
        FakeGateway gateway = new()
        {
            Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success(
                [new AdbDevice("usb-a", AdbDeviceState.Device, "Phone")]),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.PairingCode = "123456";

        Assert.Equal(LiveDiscoveryState.Ready, devices.DiscoveryState);
        Assert.Contains("No pairing device found", devices.PairingDiscoveryStatusLabel);
        Assert.False(devices.CanPair);
        Assert.Contains("No pairing device found", devices.PairEligibilityMessage);
        Assert.False(devices.ShowPairCode);
        Assert.False(devices.ShowConnectionAction);

        devices.ShowManualPairing();
        Assert.True(devices.ShowPairCode);
        devices.ShowManualConnection();
        Assert.True(devices.ShowConnectionAction);
        devices.ManualPairingEndpoint = "192.0.2.8:37123";
        devices.PairingCode = "123456";
        Assert.True(devices.CanPair);
    }

    /// <summary>Two pairing targets require a choice; a connect-only row cannot be paired.</summary>
    [Fact]
    public async Task MultiplePairingCandidatesRequireAnExplicitTarget()
    {
        FakeGateway gateway = new()
        {
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
            [
                PairingService("pair-a", "192.0.2.8:37123"),
                PairingService("pair-b", "192.0.2.9:37124"),
                new AdbMdnsService("connect-only", AdbServiceKind.Connection,
                    NetworkEndpoint.Parse("192.0.2.10:39123")),
            ]),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.PairingCode = "123456";

        Assert.Equal(2, devices.PairingServices.Count);
        Assert.Null(devices.SelectedPairingService);
        Assert.False(devices.CanPair);
        Assert.Contains("Choose the device", devices.PairEligibilityMessage);
        devices.SelectedPairingService = devices.PairingServices[1];
        Assert.Equal(string.Empty, devices.PairingCode);
        devices.PairingCode = "123456";
        await devices.PairAsync(TestContext.Current.CancellationToken);

        Assert.Equal("192.0.2.9:37124", gateway.PairedEndpoint?.ToString());
        Assert.Null(gateway.ConnectedEndpoint);
    }

    /// <summary>A hidden manual address never overrides a visible discovered target.</summary>
    [Fact]
    public async Task ManualPairingRequiresAnExplicitSourceAndValidAddress()
    {
        FakeGateway gateway = new()
        {
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
                [PairingService("pair", "192.0.2.8:37123")]),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.ManualPairingEndpoint = "not-an-endpoint";
        devices.PairingCode = "123456";
        Assert.True(devices.CanPair);

        devices.ShowManualPairing();
        Assert.Equal(string.Empty, devices.PairingCode);
        devices.PairingCode = "123456";
        Assert.False(devices.CanPair);
        Assert.Contains("valid pairing address", devices.PairEligibilityMessage);
        devices.ManualPairingEndpoint = "192.0.2.9:37124";
        devices.PairingCode = "123456";
        await devices.PairAsync(TestContext.Current.CancellationToken);

        Assert.Equal("192.0.2.9:37124", gateway.PairedEndpoint?.ToString());
    }

    /// <summary>A disappeared service cannot silently reuse a code for a replacement target.</summary>
    [Fact]
    public async Task ReplacedPairingServiceClearsTheCodeAndRequiresSelection()
    {
        FakeGateway gateway = new()
        {
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
                [PairingService("pair-a", "192.0.2.8:37123")]),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.PairingCode = "123456";
        gateway.Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
            [PairingService("pair-b", "192.0.2.9:37124")]);

        await devices.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Null(devices.SelectedPairingService);
        Assert.Equal(string.Empty, devices.PairingCode);
        Assert.False(devices.CanPair);
        Assert.Contains("changed", devices.PairEligibilityMessage);
        devices.SelectedPairingService = Assert.Single(devices.PairingServices);
        Assert.Contains("six-digit code", devices.PairEligibilityMessage);
        Assert.Equal(0, gateway.PairingCalls);
    }

    /// <summary>A still-advertised selected target survives refresh with its code unchanged.</summary>
    [Fact]
    public async Task RefreshPreservesTheSamePairingTarget()
    {
        FakeGateway gateway = new()
        {
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
                [PairingService("pair-a", "192.0.2.8:37123")]),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        ObservedServiceChoice chosen = Assert.Single(devices.PairingServices);
        devices.PairingCode = "123456";

        await devices.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Same(chosen, devices.SelectedPairingService);
        Assert.Equal("123456", devices.PairingCode);
        Assert.True(devices.CanPair);
    }

    /// <summary>mDNS failure does not erase a valid USB observation or become an empty result.</summary>
    [Fact]
    public void PairingDiscoveryFailureRemainsDistinctFromTransportDiscovery()
    {
        FakeGateway gateway = new()
        {
            Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success(
                [new AdbDevice("usb-a", AdbDeviceState.Device, "Phone")]),
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Error(AdbFailureKind.TimedOut),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();

        Assert.Equal(LiveDiscoveryState.Ready, devices.DiscoveryState);
        Assert.Contains("discovery failed", devices.PairingDiscoveryStatusLabel);
        Assert.False(devices.CanPair);
        Assert.Equal(1, gateway.ServiceCalls);
    }

    /// <summary>An unavailable shared-server mDNS backend is not an empty phone result.</summary>
    [Fact]
    public void UnavailableMdnsExplainsManualPairingWithoutHidingUsb()
    {
        FakeGateway gateway = new()
        {
            Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success(
                [new AdbDevice("synthetic-usb", AdbDeviceState.Device, "Phone")]),
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Error(AdbFailureKind.MdnsUnavailable),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.PairingCode = "123456";

        Assert.Equal(LiveDiscoveryState.Ready, devices.DiscoveryState);
        Assert.Contains("shared server", devices.PairingDiscoveryStatusLabel);
        Assert.False(devices.CanPair);
        Assert.Contains("unavailable", devices.PairEligibilityMessage);
        devices.ShowManualPairing();
        devices.ManualPairingEndpoint = "192.0.2.8:37123";
        devices.PairingCode = "123456";
        Assert.True(devices.CanPair);
    }

    /// <summary>A superseded refresh settles before the next ADB snapshot begins.</summary>
    [Fact]
    public async Task SupersededRefreshWaitsForTheCancelledSnapshot()
    {
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGateway gateway = new();
        gateway.DeviceResults.Enqueue(async cancellationToken =>
        {
            firstStarted.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return AdbResult<IReadOnlyList<AdbDevice>>.Success(
                [new AdbDevice("stale", AdbDeviceState.Device, null)]);
        });
        gateway.DeviceResults.Enqueue(_ => Task.FromResult(AdbResult<IReadOnlyList<AdbDevice>>.Success(
            [new AdbDevice("latest", AdbDeviceState.Device, null)])));
        DevicesViewModel devices = CreateDevices(gateway);

        Task stale = devices.RefreshAsync(TestContext.Current.CancellationToken);
        await firstStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        await devices.RefreshAsync(TestContext.Current.CancellationToken);
        devices.SelectedDeviceChoice = Assert.Single(devices.ObservedDevices);
        await stale;

        Assert.Equal("latest", devices.SelectedObservedDevice?.Serial);
        Assert.Equal("latest", Assert.Single(devices.ObservedDevices).Device.Serial);
    }

    /// <summary>Pairing waits until a cancelled ADB discovery command has released its process slot.</summary>
    [Fact]
    public async Task PairingWaitsForCancellationResistantDiscovery()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<AdbResult<IReadOnlyList<AdbDevice>>> release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGateway gateway = new();
        gateway.DeviceResults.Enqueue(_ =>
        {
            started.SetResult();
            return release.Task;
        });
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        devices.CancelRefresh();
        devices.ShowManualPairing();
        devices.ManualPairingEndpoint = "192.0.2.8:37123";
        devices.PairingCode = "123456";

        Task pendingPair = devices.PairAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, gateway.PairingCalls);
        Assert.False(pendingPair.IsCompleted);
        release.SetResult(AdbResult<IReadOnlyList<AdbDevice>>.Success([]));
        await pendingPair.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, gateway.PairingCalls);
    }

    /// <summary>Shutdown waits for every old snapshot, not only the newest queued refresh.</summary>
    [Fact]
    public async Task ShutdownWaitsForSupersededCancellationResistantDiscovery()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<AdbResult<IReadOnlyList<AdbDevice>>> release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGateway gateway = new();
        gateway.DeviceResults.Enqueue(_ =>
        {
            started.SetResult();
            return release.Task;
        });
        DevicesViewModel devices = CreateDevices(gateway);
        Task first = devices.RefreshAsync(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        Task second = devices.RefreshAsync(TestContext.Current.CancellationToken);

        Task<bool> shutdown = devices.ShutdownLiveAsync(TestContext.Current.CancellationToken);
        await second.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(shutdown.IsCompleted);
        release.SetResult(AdbResult<IReadOnlyList<AdbDevice>>.Success([]));
        await first.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(await shutdown.WaitAsync(TestContext.Current.CancellationToken));
    }

    [AvaloniaTheory]
    [InlineData(420)]
    [InlineData(980)]
    public void PairingCodeStartsVisibleAndCanBeHiddenWithoutLosingDigits(int width)
    {
        var devices = CreateDevices(new FakeGateway());
        PrepareManualPairing(devices, "phone.local:37123");
        devices.PairingCode = "012345";
        var view = new DevicesView { DataContext = devices };
        var window = new Window { Width = width, Height = 680, Content = view };

        try
        {
            window.Show();
            window.UpdateLayout();
            var input = Assert.Single(view.GetVisualDescendants().OfType<TextBox>(),
                control => AutomationProperties.GetAutomationId(control) == "devices.pairingCode");
            Assert.True(input.RevealPassword);
            var toggle = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                control => AutomationProperties.GetAutomationId(control) == "devices.togglePairingCode");
            Assert.True(toggle.IsEffectivelyVisible);
            Assert.Equal("Hide pairing code", AutomationProperties.GetName(toggle));
            Assert.True(toggle.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Assert.False(input.RevealPassword);
            Assert.Equal("Show pairing code", AutomationProperties.GetName(toggle));
            devices.CloseWirelessSetup();
            devices.OpenWirelessSetup();
            Assert.False(input.RevealPassword);
            Assert.Equal("012345", input.Text);
            Assert.True(devices.CanPair);
            Assert.True(toggle.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Assert.True(input.RevealPassword);
            Assert.Equal("012345", input.Text);
        }
        finally
        {
            window.Close();
            devices.DisposeLive();
        }
    }

    [Fact]
    public void ReopeningSetupKeepsManualDraftWhenAnUnrelatedServiceDisappears()
    {
        FakeGateway gateway = new()
        {
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
                [PairingService("pair-a", "192.0.2.8:37123")]),
        };
        var devices = CreateDevices(gateway);
        PrepareManualPairing(devices, "phone.local:37123");
        devices.ShowManualConnection();
        devices.ManualConnectionEndpoint = "phone.local:39123";
        devices.CloseWirelessSetup();
        Assert.False(devices.CanPair);
        Assert.False(devices.CanConnect);
        Assert.Null(devices.SelectedConnectionEndpoint);

        gateway.Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success([]);
        devices.OpenWirelessSetup();
        Assert.True(devices.IsManualPairing);
        Assert.True(devices.IsManualConnection);
        Assert.Equal("phone.local:37123", devices.ManualPairingEndpoint);
        Assert.Equal("phone.local:39123", devices.ManualConnectionEndpoint);
        Assert.Equal("123456", devices.PairingCode);
        Assert.True(devices.CanPair);
        Assert.True(devices.CanConnect);
        devices.DisposeLive();
        Assert.Empty(devices.PairingCode);
    }

    [Fact]
    public void ReopeningSetupRetainsCodeOnlyForTheSameAdvertisedService()
    {
        FakeGateway gateway = new()
        {
            Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
                [PairingService("pair-a", "192.0.2.8:37123")]),
        };
        var devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        devices.PairingCode = "012345";
        devices.CloseWirelessSetup();
        devices.OpenWirelessSetup();
        Assert.Equal("012345", devices.PairingCode);
        Assert.True(devices.CanPair);

        devices.CloseWirelessSetup();
        gateway.Services = AdbResult<IReadOnlyList<AdbMdnsService>>.Success(
            [PairingService("pair-b", "192.0.2.9:37124")]);
        devices.OpenWirelessSetup();
        Assert.Empty(devices.PairingCode);
        Assert.False(devices.CanPair);
        devices.DisposeLive();
    }

    /// <summary>Closing setup cannot cancel a separate transport refresh or hide an active pair.</summary>
    [Fact]
    public async Task ClosingWirelessSetupKeepsOtherOperationsVisibleAndOwned()
    {
        TaskCompletionSource<AdbResult<IReadOnlyList<AdbDevice>>> release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGateway gateway = new();
        DevicesViewModel devices = CreateDevices(gateway);
        devices.OpenWirelessSetup();
        gateway.DeviceResults.Enqueue(_ => release.Task);
        Task refresh = devices.RefreshAsync(TestContext.Current.CancellationToken);

        devices.CloseWirelessSetup();

        Assert.False(devices.IsWirelessSetupOpen);
        Assert.True(devices.IsDiscovering);
        release.SetResult(AdbResult<IReadOnlyList<AdbDevice>>.Success([]));
        await refresh.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(LiveDiscoveryState.Empty, devices.DiscoveryState);

        devices.OpenWirelessSetup();
        devices.ShowManualPairing();
        devices.ManualPairingEndpoint = "192.0.2.8:37123";
        devices.PairingCode = "123456";
        TaskCompletionSource<AdbResult<bool>> pairRelease =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.PairAsyncOverride = (_, _, _) => pairRelease.Task;
        Task pair = devices.PairAsync(TestContext.Current.CancellationToken);
        devices.CloseWirelessSetup();

        Assert.True(devices.IsWirelessSetupOpen);
        Assert.False(devices.CanCloseWirelessSetup);
        pairRelease.SetResult(AdbResult<bool>.Success(true));
        await pair.WaitAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Pairing stays separate from even an explicitly entered connection endpoint.</summary>
    [Fact]
    public async Task PairingSuccessDoesNotConnectOrSaveAutomatically()
    {
        FakeGateway gateway = new()
        {
            PairingResult = AdbResult<bool>.Success(true),
            ConnectionResult = AdbResult<bool>.Error(AdbFailureKind.ConnectionRejected),
        };
        DevicesViewModel devices = CreateDevices(gateway);
        PrepareManualPairing(devices, "phone.local:37123");
        devices.ShowManualConnection();
        devices.ManualConnectionEndpoint = "phone.local:39123";

        await devices.PairAsync(TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, devices.PairingCode);
        Assert.True(devices.PairingOutcome?.Paired);
        Assert.Null(devices.PairingOutcome?.ConnectedEndpoint);
        Assert.True(devices.ShowConnectionStep);
        Assert.True(devices.ShowPairSuccess);
        Assert.Contains("Wireless debugging", devices.ConnectionAdvice);
        Assert.Contains("Phone paired", devices.PairingMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(devices.ConnectLabel, devices.PairingMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("No profile was saved", devices.PairingMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("123456", devices.PairingMessage);
        Assert.Equal("phone.local:37123", gateway.PairedEndpoint?.ToString());
        Assert.Null(gateway.ConnectedEndpoint);
    }

    [AvaloniaTheory]
    [InlineData(420)]
    [InlineData(980)]
    public void ReopeningEmptyAddressStepOffersQrAgain(int width)
    {
        var devices = CreateDevices(new FakeGateway());
        var view = new DevicesView { DataContext = devices };
        var window = new Window { Width = width, Height = 680, Content = view };

        try
        {
            window.Show();
            devices.OpenWirelessSetup();
            devices.ConnectionStepCommand.Execute(null);
            Assert.True(devices.IsManualConnection && devices.ShowConnectionStep);
            devices.CloseWirelessSetup();
            Assert.True(devices.IsWirelessSetupClosed);
            devices.OpenWirelessSetupCommand.Execute(null);
            window.UpdateLayout();

            var qr = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                control => AutomationProperties.GetAutomationId(control) == "devices.pairQr");
            Assert.True(qr.IsEffectivelyVisible);
            Assert.True(qr.Focus());
            Assert.False(devices.IsPairing);
        }
        finally
        {
            window.Close();
            devices.DisposeLive();
        }
    }

    [Fact]
    public void AlreadyPairedStepExplainsMissingAddressAndDoesNotUseHiddenInput()
    {
        var devices = CreateDevices(new FakeGateway());
        devices.OpenWirelessSetup();
        Assert.False(devices.ShowConnectionStep);
        Assert.False(devices.ShowCodeEntry);
        devices.ConnectionStepCommand.Execute(null);
        Assert.True(devices.ShowConnectionStep);
        Assert.False(devices.ShowPairSuccess);
        Assert.True(devices.IsManualConnection);
        devices.ManualConnectionEndpoint = "phone.local:wrong";
        Assert.False(devices.CanConnect);
        Assert.True(devices.HasConnectionNotice);
        Assert.Contains("port", devices.ConnectionFeedback);
        devices.ManualConnectionEndpoint = "phone.local:39123";
        Assert.True(devices.CanConnect);
        Assert.False(devices.HasConnectionNotice);
        devices.CloseWirelessSetup();
        devices.OpenWirelessSetup();
        Assert.True(devices.ShowConnectionStep);
        Assert.Equal("phone.local:39123", devices.SelectedConnectionEndpoint?.ToString());
        devices.PairingStepCommand.Execute(null);
        Assert.Null(devices.SelectedConnectionEndpoint);
        Assert.False(devices.CanConnect);
        Assert.False(devices.ShowConnectionStep);
        devices.EnterCodeCommand.Execute(null);
        Assert.True(devices.ShowCodeEntry);
        devices.DisposeLive();
    }

    /// <summary>A successful connection shows its endpoint but never claims profile persistence.</summary>
    [Fact]
    public async Task SuccessfulConnectionOffersEndpointForExplicitProfileEdit()
    {
        FakeGateway gateway = new();
        DevicesViewModel devices = CreateDevices(gateway);
        PrepareManualPairing(devices, "phone.local:37123");
        devices.ShowManualConnection();
        devices.ManualConnectionEndpoint = "phone.local:39123";

        await devices.PairAsync(TestContext.Current.CancellationToken);
        await devices.RefreshAsync(TestContext.Current.CancellationToken);
        await devices.ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Null(devices.PairingOutcome?.ConnectedEndpoint);
        Assert.Contains("phone.local:39123", devices.ConnectedEndpointLabel);
        Assert.Contains("Profiles editor", devices.ConnectedEndpointLabel);
        Assert.Contains("Save the endpoint", devices.ConnectionMessage);
        Assert.True(gateway.DiscoveryCalls >= 1);
    }

    /// <summary>Late pairing completion after cancellation cannot replace the current status.</summary>
    [Fact]
    public async Task CancelledPairingDoesNotPublishLateSuccess()
    {
        TaskCompletionSource<AdbResult<bool>> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGateway gateway = new() { PairAsyncOverride = (_, _, _) => completion.Task };
        DevicesViewModel devices = CreateDevices(gateway);
        PrepareManualPairing(devices, "phone.local:37123");

        Task pending = devices.PairAsync(TestContext.Current.CancellationToken);
        devices.CancelPair();
        completion.SetResult(AdbResult<bool>.Success(true));
        await pending;

        Assert.Null(devices.PairingOutcome);
        Assert.Contains("cancelled", devices.PairingMessage);
        Assert.Equal(string.Empty, devices.PairingCode);
    }

    /// <summary>A rejected duplicate cannot replace a cancelled pairing task during shutdown.</summary>
    [Fact]
    public async Task ShutdownRetainsCancelledPairAfterRejectedDuplicate()
    {
        TaskCompletionSource<AdbResult<bool>> releasePair =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGateway gateway = new() { PairAsyncOverride = (_, _, _) => releasePair.Task };
        DevicesViewModel devices = CreateDevices(gateway);
        PrepareManualPairing(devices, "phone.local:37123");

        Task first = devices.PairAsync(TestContext.Current.CancellationToken);
        devices.CancelPair();
        Task rejectedDuplicate = devices.PairAsync(TestContext.Current.CancellationToken);
        await rejectedDuplicate.WaitAsync(TestContext.Current.CancellationToken);

        Task<bool> shutdown = devices.ShutdownLiveAsync(TestContext.Current.CancellationToken);
        try
        {
            Assert.False(shutdown.IsCompleted);
            Assert.Null(devices.PairingOutcome);
        }
        finally
        {
            releasePair.SetResult(AdbResult<bool>.Success(true));
        }

        await first.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(await shutdown.WaitAsync(TestContext.Current.CancellationToken));
        Assert.Null(devices.PairingOutcome);
        Assert.Equal(1, gateway.PairingCalls);
    }

    /// <summary>Shutdown sees a pair whose gateway has not returned its asynchronous task yet.</summary>
    [Fact]
    public async Task ShutdownOwnsPairDuringSynchronousGatewayEntry()
    {
        TaskCompletionSource gatewayEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseGateway = new();
        FakeGateway gateway = new()
        {
            PairAsyncOverride = (_, _, _) =>
            {
                gatewayEntered.SetResult();
                releaseGateway.Wait();
                return Task.FromResult(AdbResult<bool>.Success(true));
            },
        };
        DevicesViewModel devices = CreateDevices(gateway);
        PrepareManualPairing(devices, "phone.local:37123");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Task pairing = Task.Run(() => devices.PairAsync(cancellationToken), cancellationToken);
        await gatewayEntered.Task.WaitAsync(cancellationToken);

        Task<bool> shutdown = devices.ShutdownLiveAsync(cancellationToken);
        try
        {
            Assert.False(shutdown.IsCompleted);
            Assert.False(devices.CanCloseWirelessSetup);
        }
        finally
        {
            releaseGateway.Set();
        }

        await pairing.WaitAsync(cancellationToken);
        Assert.True(await shutdown.WaitAsync(cancellationToken));
        Assert.Null(devices.PairingOutcome);
    }

    /// <summary>A faulted owned publication makes shutdown fail without throwing into window close.</summary>
    [Fact]
    public async Task ShutdownReportsFaultedPairOperationAsFailure()
    {
        TaskCompletionSource<AdbResult<bool>> releasePair =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGateway gateway = new() { PairAsyncOverride = (_, _, _) => releasePair.Task };
        bool rejectPublication = false;
        DevicesViewModel devices = CreateDevices(gateway, action =>
        {
            if (rejectPublication)
            {
                throw new InvalidOperationException("Synthetic dispatcher failure.");
            }

            action();
        });
        PrepareManualPairing(devices, "phone.local:37123");
        Task pairing = devices.PairAsync(TestContext.Current.CancellationToken);
        rejectPublication = true;

        Task<bool> shutdown = devices.ShutdownLiveAsync(TestContext.Current.CancellationToken);
        releasePair.SetResult(AdbResult<bool>.Success(true));

        await Assert.ThrowsAsync<InvalidOperationException>(() => pairing);
        Assert.False(await shutdown.WaitAsync(TestContext.Current.CancellationToken));
        Assert.False(devices.IsLiveEnabled);
    }

    /// <summary>Shutdown cancels the active direct ADB command and waits for its settlement.</summary>
    [Fact]
    public async Task ShutdownCancelsAndAwaitsOwnedPairing()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGateway gateway = new()
        {
            PairAsyncOverride = async (_, _, cancellationToken) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return AdbResult<bool>.Success(true);
            },
        };
        DevicesViewModel devices = CreateDevices(gateway);
        PrepareManualPairing(devices, "phone.local:37123");
        Task pending = devices.PairAsync(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);

        bool settled = await devices.ShutdownLiveAsync(TestContext.Current.CancellationToken);
        await pending;

        Assert.True(settled);
        Assert.False(devices.IsLiveEnabled);
        Assert.Null(devices.PairingOutcome);
        Assert.Equal(string.Empty, devices.PairingCode);
    }

    /// <summary>Queued UI publications after shutdown cannot revive observations or pairing status.</summary>
    [Fact]
    public async Task ShutdownInvalidatesQueuedDeviceAndPairingResults()
    {
        Queue<Action> queuedPublications = new();
        FakeGateway gateway = new()
        {
            Devices = AdbResult<IReadOnlyList<AdbDevice>>.Success(
                [new AdbDevice("usb-a", AdbDeviceState.Device, null)]),
        };
        DevicesViewModel devices = CreateDevices(gateway, action => queuedPublications.Enqueue(action));
        await devices.RefreshAsync(TestContext.Current.CancellationToken);
        PrepareManualPairing(devices, "phone.local:37123");
        await devices.PairAsync(TestContext.Current.CancellationToken);

        Assert.True(await devices.ShutdownLiveAsync(TestContext.Current.CancellationToken));
        while (queuedPublications.TryDequeue(out Action? publication))
        {
            publication();
        }

        Assert.Empty(devices.ObservedDevices);
        Assert.Null(devices.PairingOutcome);
        Assert.Null(devices.SelectedObservedDevice);
        Assert.Equal(string.Empty, devices.PairingCode);
    }

    /// <summary>Opens explicit wireless setup and chooses a synthetic manual target.</summary>
    private static void PrepareManualPairing(DevicesViewModel devices, string endpoint)
    {
        devices.OpenWirelessSetup();
        devices.ShowManualPairing();
        devices.ManualPairingEndpoint = endpoint;
        devices.PairingCode = "123456";
    }

    /// <summary>Creates a synthetic pairing advertisement with no real device identity.</summary>
    private static AdbMdnsService PairingService(string name, string endpoint) =>
        new(name, AdbServiceKind.Pairing, NetworkEndpoint.Parse(endpoint));

    /// <summary>Constructs a normal view model with fake ADB and an immediate test dispatcher.</summary>
    private static DevicesViewModel CreateDevices(IAdbGateway gateway, Action<Action>? dispatcher = null)
    {
        DevicesViewModel devices = new(StaticDevicePresentationSource.Empty(),
            new PresentationText());
        devices.AttachLiveServices(new AdbDiscoveryService(gateway), new AdbPairingService(gateway),
            dispatcher ?? (action => action()), gateway);
        return devices;
    }

    /// <summary>Models the observed no-devpath listing without executing bundled ADB.</summary>
    private sealed class ScriptedDiscoveryRunner : IAdbProcessRunner
    {
        public List<string> Calls { get; } = [];

        public Task<AdbProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout,
            CancellationToken cancellationToken, string? standardInput = null)
        {
            string command = string.Join(' ', arguments);
            Calls.Add(command);
            AdbProcessResult response = command switch
            {
                "mdns services" => new(0, "List of discovered mdns services\n", string.Empty, false),
                "mdns check" => new(0, "mdns daemon version [Openscreen discovery 0.0.0]\n", string.Empty, false),
                "devices -l" => new(0, """
                    List of devices attached
                    SYNTHETIC_USB device product:synthetic model:Friendly_Phone device:synthetic transport_id:24
                    192.0.2.8:5555 device product:synthetic model:Friendly_Phone device:synthetic transport_id:22
                    """, string.Empty, false),
                "-d transport-id" => new(0, "24\n", string.Empty, false),
                "-t 24 shell getprop ro.serialno" or "-t 22 shell getprop ro.serialno" => new(0, "SYNTHETIC_USB\n", string.Empty, false),
                _ => throw new InvalidOperationException($"Unexpected synthetic ADB command: {command}"),
            };
            return Task.FromResult(response);
        }
    }

    /// <summary>Holds an old USB probe until a newer refresh owns the UI generation.</summary>
    private sealed class SupersededDiscoveryRunner : IAdbProcessRunner
    {
        private readonly TaskCompletionSource<AdbProcessResult> pendingProbe =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource probeEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int listingCalls;

        public Task ProbeEntered => probeEntered.Task;

        public void CompleteProbe() => pendingProbe.SetResult(new AdbProcessResult(
            0, "24\n", string.Empty, false));

        public Task<AdbProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout,
            CancellationToken cancellationToken, string? standardInput = null)
        {
            string command = string.Join(' ', arguments);

            if (command == "mdns services")
            {
                return Task.FromResult(new AdbProcessResult(0,
                    "List of discovered mdns services\n", string.Empty, false));
            }

            if (command == "mdns check")
            {
                return Task.FromResult(new AdbProcessResult(0,
                    "mdns daemon version [Openscreen discovery 0.0.0]\n", string.Empty, false));
            }

            if (command == "devices -l")
            {
                int call = Interlocked.Increment(ref listingCalls);
                string listing = call <= 2
                    ? "List of devices attached\nOLD_USB device model:Phone transport_id:24\n"
                    : "List of devices attached\n192.0.2.9:5555 device model:Phone transport_id:25\n";
                return Task.FromResult(new AdbProcessResult(0, listing, string.Empty, false));
            }

            if (command == "-d transport-id")
            {
                probeEntered.SetResult();
                return pendingProbe.Task;
            }

            throw new InvalidOperationException($"Unexpected synthetic ADB command: {command}");
        }
    }

    /// <summary>Provides deterministic ADB responses without a daemon or phone.</summary>
    private sealed class FakeGateway : IAdbGateway
    {
        public Queue<Func<CancellationToken, Task<AdbResult<IReadOnlyList<AdbDevice>>>>> DeviceResults { get; } = new();
        public AdbResult<IReadOnlyList<AdbDevice>> Devices { get; set; } =
            AdbResult<IReadOnlyList<AdbDevice>>.Success([]);
        public AdbResult<IReadOnlyList<AdbMdnsService>> Services { get; set; } =
            AdbResult<IReadOnlyList<AdbMdnsService>>.Success([]);
        public AdbResult<bool> PairingResult { get; set; } = AdbResult<bool>.Success(true);
        public AdbResult<bool> ConnectionResult { get; set; } = AdbResult<bool>.Success(true);
        public Func<NetworkEndpoint, string, CancellationToken, Task<AdbResult<bool>>>? PairAsyncOverride { get; set; }
        public Func<NetworkEndpoint, CancellationToken, Task<AdbResult<bool>>>? ConnectAsyncOverride { get; set; }
        public int DiscoveryCalls { get; private set; }
        public int ServiceCalls { get; private set; }
        public int PairingCalls { get; private set; }
        public NetworkEndpoint? PairedEndpoint { get; private set; }
        public NetworkEndpoint? ConnectedEndpoint { get; private set; }

        public Task<AdbResult<IReadOnlyList<AdbDevice>>> GetDevicesAsync(CancellationToken cancellationToken)
        {
            DiscoveryCalls++;
            return DeviceResults.Count == 0 ? Task.FromResult(Devices) : DeviceResults.Dequeue()(cancellationToken);
        }

        public Task<AdbResult<IReadOnlyList<AdbMdnsService>>> GetServicesAsync(CancellationToken cancellationToken)
        {
            ServiceCalls++;
            return Task.FromResult(Services);
        }

        public Task<AdbResult<bool>> PairAsync(NetworkEndpoint pairingEndpoint, string pairingCode,
            CancellationToken cancellationToken)
        {
            PairingCalls++;
            PairedEndpoint = pairingEndpoint;
            return PairAsyncOverride?.Invoke(pairingEndpoint, pairingCode, cancellationToken)
                ?? Task.FromResult(PairingResult);
        }

        public Task<AdbResult<bool>> ConnectAsync(NetworkEndpoint connectionEndpoint,
            CancellationToken cancellationToken)
        {
            ConnectedEndpoint = connectionEndpoint;
            return ConnectAsyncOverride?.Invoke(connectionEndpoint, cancellationToken)
                ?? Task.FromResult(ConnectionResult);
        }

        public Task<AdbResult<string>> GetDeviceSerialPropertyAsync(NetworkEndpoint connectionEndpoint,
            CancellationToken cancellationToken) => Task.FromResult(AdbResult<string>.Success("observed-serial"));
    }
}
