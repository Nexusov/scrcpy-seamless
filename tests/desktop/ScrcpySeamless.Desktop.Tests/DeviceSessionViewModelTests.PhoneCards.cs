using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.Adb;
using ScrcpySeamless.Infrastructure.Configuration;
using ScrcpySeamless.Infrastructure.Runtime;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed partial class DeviceSessionViewModelTests
{
    private sealed class CardRunner : IAdbProcessRunner
    {
        public const string Usb = "demo-one device usb:1 model:Test transport_id:5\n";
        public const string Wireless = "phone.local:45322 device model:Test transport_id:12\n";
        public string Rows { get; set; } = Usb + Wireless;
        public string SerialReply { get; set; } = "demo-one\n";
        public int IdentityReads { get; private set; }

        public Task<AdbProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout,
            CancellationToken cancellationToken, string? standardInput = null)
        {
            string output = arguments switch
            {
                ["mdns", "services"] => "List of discovered mdns services\n",
                ["mdns", "check"] => "ERROR: mdns daemon unavailable\n",
                ["devices", "-l"] => "List of devices attached\n" + Rows,
                ["-t", "12", "shell", "getprop", "ro.serialno"] => ReadIdentity(),
                _ => throw new InvalidOperationException("Unexpected operation in phone card test."),
            };
            return Task.FromResult(new AdbProcessResult(0, output, string.Empty, false));
        }

        private string ReadIdentity()
        {
            ++IdentityReads;
            return SerialReply;
        }
    }

    private static async Task<(NormalDesktopComposition Composition, CardRunner Runner, FakeHost Host)>
        CreatePhoneCardsAsync(Fixture fixture)
    {
        var composition = fixture.CreateComposition();
        VersionedConfigurationStore store = new(composition.DataPaths.ConfigurationFile);
        ConfigurationV2 saved = new()
        {
            Profiles = [new DeviceProfile { Id = ProfileId.New(), UsbIdentity = new UsbSerial("demo-one"),
                ConnectionEndpoint = NetworkEndpoint.Parse("phone.local:40001"), Alias = "Test phone" }],
        };
        Assert.Equal(ConfigurationCommitStatus.Committed, store.Commit(null, saved, CancellationToken.None).Status);
        await composition.InitializeAsync(CancellationToken.None);
        CardRunner runner = new();
        AdbGateway gateway = new(runner);
        FakeHost host = new();
        var devices = composition.Devices;
        devices.AttachLiveServices(new AdbDiscoveryService(gateway), new AdbPairingService(gateway), action => action(), gateway);
        devices.AttachSessionActions(new DeviceSessionViewModel(devices, composition.Profiles, composition.Configuration,
            store, new RuntimeBundleResult(null, RuntimeBundleStatus.Ready, null), host, action => action()));
        await devices.RefreshAsync();
        return (composition, runner, host);
    }

    [AvaloniaFact]
    public async Task PhoneCardsJoinVerifiedTransportOnlyForCurrentScan()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        Assert.Null(devices.SelectedObservedDevice);
        Assert.Equal(1, runner.IdentityReads);
        var routes = Assert.Single(devices.PhoneCards).Connections;
        Assert.Equal(2, routes.Count);
        routes[0].Select.Execute(null);
        Assert.Equal(AdbTransportKind.Usb, devices.SelectedObservedDevice?.TransportKind);
        Assert.True(routes[0].Selected);
        Assert.True(devices.ShowWatchUsb);
        Assert.True(devices.ShowBackupHint);
        Assert.False(devices.ShowAddressComparison);
        routes[1].Select.Execute(null);
        Assert.False(routes[0].Selected);
        Assert.True(routes[1].Selected);
        Assert.False(devices.ShowWatchUsb);
        Assert.True(devices.ShowAddressComparison);
        Assert.Contains("phone.local:45322", devices.AddressComparison);
        Assert.Contains("phone.local:40001", devices.AddressComparison);
        Assert.False(composition.HasDirtyGroups);
        runner.SerialReply = "different";
        await devices.RefreshAsync();
        Assert.Equal(2, devices.PhoneCards.Count);
        Assert.NotEqual(devices.PhoneCards[0].Name, devices.PhoneCards[1].Name);
        routes[0].Select.Execute(null);
        Assert.Equal(AdbTransportKind.Network, devices.SelectedObservedDevice?.TransportKind);
        runner.SerialReply = "demo-one";
        runner.Rows += CardRunner.Usb;
        await devices.RefreshAsync();
        Assert.Equal(3, devices.PhoneCards.Count);
        Assert.False(devices.ShowWatchUsb);
        Assert.Equal(0, host.Starts);
    }

    [AvaloniaFact]
    public async Task PhoneCardsWatchOnlyOneExplicitUsbReattachment()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        devices.PhoneCards[0].Connections[0].Select.Execute(null);
        Assert.False(devices.WatchUsb);
        devices.WatchUsb = true;

        try
        {
            Assert.True(devices.WatchUsb);
            await devices.CheckWatchedUsbAsync();
            Assert.Equal(0, host.Starts);
            runner.Rows = CardRunner.Wireless;
            await devices.CheckWatchedUsbAsync();
            Assert.Null(devices.SelectedObservedDevice);
            Assert.True(devices.WatchUsb);
            Assert.Equal(0, host.Starts);
            runner.Rows = CardRunner.Usb + CardRunner.Wireless;
            await devices.CheckWatchedUsbAsync();
            Assert.False(devices.WatchUsb);
            await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal("demo-one", host.Request!.SelectedAdbSerial);
            await devices.RefreshAsync();
            Assert.Equal(1, host.Starts);
            Assert.True(await devices.SessionActions!.StopAsync());
        }
        finally
        {
            await devices.ShutdownLiveAsync();
        }
    }

    [AvaloniaFact]
    public async Task PhoneCardsPresetDisarmsUsbAndReevaluatesLaunchReadiness()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        devices.AttachTools(new PhoneTools(runner, "unused"), new PresentationText(), fixture.Directory);
        devices.PhoneCards[0].Connections[0].Select.Execute(null);
        devices.WatchUsb = true;

        try
        {
            Assert.True(devices.WatchUsb);
            var entry = devices.SessionActions!;
            Assert.PropertyChanged(entry, nameof(entry.MirrorAction), () => devices.LaunchTools!.Preset = 1);
            Assert.False(devices.WatchUsb);
            Assert.False(devices.ShowWatchUsb);
            Assert.PropertyChanged(entry, nameof(entry.MirrorAction), () => devices.LaunchTools!.Clear.Execute(null));
            Assert.True(devices.ShowWatchUsb);
            Assert.False(devices.WatchUsb);
            Assert.False(composition.HasDirtyGroups);
            Assert.Equal(0, host.Starts);
        }
        finally
        {
            await devices.ShutdownLiveAsync();
        }
    }

    [AvaloniaTheory]
    [InlineData(800, 510)]
    [InlineData(1280, 800)]
    public async Task PhoneCardsExposeKeyboardSelectionAndCancelOnEdit(int width, int height)
    {
        using Fixture fixture = new();
        var (composition, _, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        var window = new MainWindow(composition.Shell) { Width = width, Height = height };
        window.Show();
        try
        {
            var routes = window.GetVisualDescendants().OfType<Button>()
                .Where(control => control.DataContext is PhoneConnection).ToArray();
            Assert.Equal(2, routes.Length);
            Assert.True(routes[0].Focus());
            Assert.InRange(routes[0].Bounds.Width, 30, width);
            routes[0].Command!.Execute(null);
            window.UpdateLayout();
            Assert.True(routes[0].IsFocused);
            devices.WatchUsb = true;
            Assert.True(devices.WatchUsb);
            composition.Configuration.Reconnect = !composition.Configuration.Reconnect;
            Assert.False(devices.WatchUsb);
            Assert.Equal(0, host.Starts);
        }
        finally
        {
            await devices.ShutdownLiveAsync();
            window.Close();
        }
    }
}
