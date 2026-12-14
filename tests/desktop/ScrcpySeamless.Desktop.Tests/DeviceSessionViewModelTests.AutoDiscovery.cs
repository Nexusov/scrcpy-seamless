using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.Adb;
using ScrcpySeamless.Infrastructure.Configuration;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed partial class DeviceSessionViewModelTests
{
    [AvaloniaFact]
    public async Task AutoDiscoverySelectsOneReadyPhoneAndItsProfileWithoutStarting()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        runner.Rows = "phone.local:40001 device model:Test transport_id:12\n";
        devices.RefreshCommand.Execute(null);
        Assert.Equal("phone.local:40001", devices.SelectedObservedDevice?.Serial);
        Assert.Equal(Assert.Single(composition.Profiles.Profiles), devices.SessionActions!.SelectedLaunchProfile);
        Assert.True(devices.SessionActions.MirrorAction.Enabled);
        Assert.Empty(runner.Connections);
        Assert.Null(host.Request);
    }

    [AvaloniaFact]
    public async Task AutoDiscoveryConnectsOnceAtTheFreshServicePortAndRechecksBeforeLaunch()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, "demo-svc");
        var devices = composition.Devices;
        runner.Rows = "";
        runner.Services = "demo-svc _adb-tls-pairing._tcp phone.local:41234\n" +
            "demo-svc _adb-tls-connect._tcp. phone.local:45322\n";
        runner.ConnectedRows = CardRunner.Wireless;
        devices.RefreshCommand.Execute(null);
        Assert.Equal("phone.local:45322", Assert.Single(runner.Connections));
        Assert.True(devices.SessionActions!.MirrorAction.Enabled);
        Assert.Null(host.Request);
        await devices.SessionActions.MirrorAsync();
        Assert.Equal("phone.local:45322", host.Request!.SelectedAdbSerial);
        Assert.Equal("phone.local:40001", Assert.Single(composition.Configuration.Draft!.Profiles).ConnectionEndpoint?.ToString());
        Assert.True(await devices.SessionActions.StopAsync());
    }

    [AvaloniaFact]
    public async Task AutoDiscoveryRunsWhenPrimaryOpensAndLeavesMirrorKeyboardAccessible()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, initialScan: false);
        var devices = composition.Devices;
        var window = new MainWindow(composition.Shell);
        window.AttachNormalComposition(composition);
        Assert.Equal(LiveDiscoveryState.Initial, devices.DiscoveryState);
        window.Show();
        try
        {
            Assert.Equal(AdbTransportKind.Usb, devices.SelectedObservedDevice?.TransportKind);
            Assert.False(devices.IsWirelessSetupOpen);
            Assert.False(devices.ShowWifiIntroduction);
            Assert.False(devices.SessionActions!.ShowProfilePicker);
            Assert.True(devices.ShowSessionPanel);
            window.UpdateLayout();
            var start = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button =>
                Avalonia.Automation.AutomationProperties.GetAutomationId(button) == "devices.mirror");
            Assert.True(start.IsEffectivelyVisible && start.IsEffectivelyEnabled);
            Assert.True(start.Focus(Avalonia.Input.NavigationMethod.Tab));
            Assert.Equal(1, runner.IdentityReads);
            Assert.Empty(runner.Connections);
            Assert.Null(host.Request);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("other.local:40001 device transport_id:33\n")]
    public async Task AutoDiscoveryNeverTrustsConnectAloneOrRetriesAnUnverifiedPhone(string? afterConnect)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        runner.Rows = "";
        runner.ConnectedRows = afterConnect;
        devices.ScanOnlyCommand.Execute(null);
        Assert.Empty(runner.Connections);
        await devices.FindDevicesAsync();
        Assert.Equal("phone.local:40001", Assert.Single(runner.Connections));
        Assert.Null(devices.SelectedObservedDevice);
        Assert.False(devices.SessionActions!.MirrorAction.Enabled);
        Assert.Null(host.Request);

        if (string.IsNullOrEmpty(afterConnect))
        {
            Assert.True(devices.ShowAddressShortcut);
            Assert.Contains("Wireless debugging", devices.ConnectionHint);
            devices.EnterAddressCommand.Execute(null);
            Assert.True(devices.IsWirelessSetupOpen && devices.ShowConnectionStep && devices.IsManualConnection);
            devices.RefreshCommand.Execute(null);
            Assert.Single(runner.Connections);
        }
    }

    [AvaloniaTheory]
    [InlineData("demo-svc", "wrong _adb-tls-connect._tcp phone.local:45001\n")]
    [InlineData("demo-svc", "demo-svc _adb-tls-pairing._tcp phone.local:45322\n")]
    [InlineData("demo-svc", "demo-svc _adb-tls-connect._tcp phone.local:45322\ndemo-svc _adb-tls-connect._tcp phone.local:45323\n")]
    [InlineData(null, "one _adb-tls-connect._tcp phone.local:40001\ntwo _adb-tls-connect._tcp phone.local:40001\n")]
    [InlineData(null, "demo-svc _adb-tls-pairing._tcp phone.local:40001\n")]
    public async Task AutoDiscoverySkipsUnprovenOrAmbiguousServices(string? service, string services)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, service);
        runner.Rows = "";
        runner.Services = services;
        await composition.Devices.FindDevicesAsync();
        Assert.Empty(runner.Connections);
        Assert.Null(composition.Devices.SelectedObservedDevice);
        Assert.Null(host.Request);
    }

    [AvaloniaFact]
    public async Task AutoDiscoveryAcceptsServiceSelectorAtExactSavedEndpointForOneLaunch()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        runner.Rows = "demo-svc._adb-tls-connect._tcp device transport_id:12\n";
        runner.Services = "demo-svc _adb-tls-connect._tcp phone.local:40001\n";
        await composition.Devices.FindDevicesAsync();
        var actions = composition.Devices.SessionActions!;
        Assert.True(actions.MirrorAction.Enabled);
        await actions.MirrorAsync();
        Assert.Equal("demo-svc._adb-tls-connect._tcp", host.Request!.SelectedAdbSerial);
        Assert.Null(Assert.Single(composition.Configuration.Draft!.Profiles).MdnsIdentity);
        Assert.True(await actions.StopAsync());
    }

    [AvaloniaFact]
    public async Task AutoDiscoveryRechecksAutomaticSelectionsButPreservesExplicitRoute()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        runner.Rows = CardRunner.Wireless.Replace("45322", "40001", StringComparison.Ordinal);
        await devices.FindDevicesAsync();
        Assert.Equal(AdbTransportKind.Network, devices.SelectedObservedDevice?.TransportKind);
        runner.ConnectedRows = runner.Rows;
        runner.Rows = "";
        await devices.FindDevicesAsync();
        Assert.Single(runner.Connections);
        Assert.True(devices.SessionActions!.MirrorAction.Enabled);
        runner.Rows = CardRunner.Usb + runner.ConnectedRows;
        await devices.FindDevicesAsync();
        Assert.Equal(AdbTransportKind.Usb, devices.SelectedObservedDevice?.TransportKind);
        devices.PhoneCards.Single().Connections[1].Select.Execute(null);
        await devices.FindDevicesAsync();
        Assert.Equal(AdbTransportKind.Network, devices.SelectedObservedDevice?.TransportKind);
        Assert.Null(host.Request);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutoDiscoveryKeepsSeparatePhonesAndRequiresUnambiguousProfile(bool duplicate)
    {
        using Fixture fixture = new();
        var second = new DeviceProfile { Id = ProfileId.New(), Alias = "Another phone",
            ConnectionEndpoint = NetworkEndpoint.Parse(duplicate ? "phone.local:40001" : "other.local:44444") };
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, second: second);
        var devices = composition.Devices;
        runner.Rows = "phone.local:40001 device model:Test transport_id:12\nother.local:44444 device model:Test transport_id:13\n";
        await devices.FindDevicesAsync();
        Assert.Equal(2, devices.PhoneCards.Count);
        Assert.Null(devices.SelectedObservedDevice);
        devices.PhoneCards[0].Connections[0].Select.Execute(null);
        var entry = devices.SessionActions!;
        Assert.Equal(!duplicate, entry.MirrorAction.Enabled);
        Assert.True(entry.ShowProfilePicker);

        if (duplicate)
        {
            Assert.Null(entry.SelectedLaunchProfile);
        }
        else
        {
            Assert.NotEqual(second.Id, entry.SelectedLaunchProfile?.Id);
            devices.PhoneCards[1].Connections[0].Select.Execute(null);
            Assert.Equal(second.Id, entry.SelectedLaunchProfile?.Id);
        }

        Assert.Empty(runner.Connections);
        Assert.Null(host.Request);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutoDiscoveryWithSeveralProfilesUsesOnlyOneConfirmedService(bool bothPresent)
    {
        using Fixture fixture = new();
        var second = new DeviceProfile { Id = ProfileId.New(), MdnsIdentity = new MdnsServiceName("second"),
            ConnectionEndpoint = NetworkEndpoint.Parse("other.local:44444") };
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, "demo-svc", second: second);
        runner.Rows = "";
        runner.Services = "second _adb-tls-connect._tcp other.local:45555\n" +
            (bothPresent ? "demo-svc _adb-tls-connect._tcp phone.local:45322\n" : "");
        runner.ConnectedRows = "other.local:45555 device transport_id:13\n";
        await composition.Devices.FindDevicesAsync();
        var entry = composition.Devices.SessionActions!;
        Assert.Null(host.Request);

        if (bothPresent)
        {
            Assert.Empty(runner.Connections);
            Assert.Null(entry.SelectedLaunchProfile);
            return;
        }

        Assert.Equal("other.local:45555", Assert.Single(runner.Connections));
        Assert.Equal(second.Id, entry.SelectedLaunchProfile?.Id);
        Assert.True(entry.MirrorAction.Enabled);
    }

    [AvaloniaFact]
    public async Task AutoDiscoverySavesOnlyTheChosenServiceAfterExplicitFirstProfileSave()
    {
        using Fixture fixture = new();
        var composition = fixture.CreateComposition("absent-runtime");
        await composition.InitializeAsync(TestContext.Current.CancellationToken);
        var devices = composition.Devices;
        CardRunner runner = new()
        {
            Services = "demo-svc _adb-tls-connect._tcp phone.local:45322\n",
            Rows = "",
            ConnectedRows = CardRunner.Wireless,
        };
        AdbGateway gateway = new(runner);
        devices.AttachLiveServices(new AdbDiscoveryService(gateway), new AdbPairingService(gateway), action => action(), gateway);
        composition.Profiles.AttachObservedDevices(devices);
        await devices.FindDevicesAsync();
        Assert.Empty(runner.Connections);
        devices.OpenWirelessSetup();
        devices.ConnectionStepCommand.Execute(null);
        devices.SelectedConnectionService = Assert.Single(devices.ConnectionServices);
        await devices.ConnectAsync();
        devices.PhoneCards.Single().Connections.Single().Select.Execute(null);
        Assert.True(devices.ConnectionVerified);
        Assert.False(File.Exists(composition.DataPaths.ConfigurationFile));
        await devices.SavePhoneAsync();
        Assert.Null(devices.SavePhoneError);
        Assert.Equal("demo-svc", Assert.Single(composition.Configuration.Draft!.Profiles).MdnsIdentity?.Value);
        Assert.True(await composition.ShutdownLiveAsync());
    }

    [AvaloniaFact]
    public async Task AutoDiscoveryCancellationDoesNotSelectALateObservation()
    {
        using Fixture fixture = new();
        var composition = fixture.CreateComposition("absent-runtime");
        await composition.InitializeAsync(TestContext.Current.CancellationToken);
        var devices = composition.Devices;
        fixture.Gateway.Transport = AdbTransportKind.Usb;
        fixture.Gateway.ServicesRelease = new();
        fixture.Gateway.ServicesEntered = new();
        devices.AttachLiveServices(new AdbDiscoveryService(fixture.Gateway),
            new AdbPairingService(fixture.Gateway), action => action(), fixture.Gateway);
        var pending = devices.FindDevicesAsync();
        await fixture.Gateway.ServicesEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        devices.CancelRefresh();
        fixture.Gateway.ServicesRelease.SetResult();
        await pending;
        Assert.Equal(LiveDiscoveryState.Cancelled, devices.DiscoveryState);
        Assert.Null(devices.SelectedDeviceChoice);
        Assert.Empty(devices.PhoneCards);
        Assert.True(await composition.ShutdownLiveAsync());
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutoDiscoveryRespectsUsbOnlyAndPendingEdits(bool usbOnly)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var profiles = composition.Profiles;
        profiles.SelectedProfile = Assert.Single(profiles.Profiles);

        if (usbOnly)
        {
            profiles.SelectedTransport = profiles.TransportChoices.Single(item => item.Value == TransportPreference.UsbOnly);
            Assert.Equal(ConfigurationSessionApplyStatus.Applied,
                (await profiles.ApplyAsync(TestContext.Current.CancellationToken))?.Status);
        }
        else
        {
            profiles.Alias = "Unfinished edit";
        }

        runner.Rows = "";
        await composition.Devices.FindDevicesAsync();
        Assert.Empty(runner.Connections);
        Assert.Null(host.Request);
        Assert.Equal(!usbOnly, profiles.HasUnstagedChanges);
    }
}
