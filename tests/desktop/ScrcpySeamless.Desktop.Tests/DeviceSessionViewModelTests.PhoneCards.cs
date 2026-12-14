using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Application.NativeHost;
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
        public string Services { get; set; } = "";
        public List<string> Connections { get; } = [];
        public string? ConnectedRows { get; set; }
        public string UsbProperty { get; set; } = "demo-one\n";
        public string SerialReply { get; set; } = "demo-one\n";
        public int IdentityReads { get; private set; }

        public Task<AdbProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout,
            CancellationToken cancellationToken, string? standardInput = null)
        {
            string output = arguments switch
            {
                ["mdns", "services"] => "List of discovered mdns services\n" + Services,
                ["mdns", "check"] => "ERROR: mdns daemon unavailable\n",
                ["devices", "-l"] => "List of devices attached\n" + Rows,
                ["connect", var endpoint] => Connect(endpoint),
                ["-t", "6", "shell", "getprop", "ro.serialno"] => "second-device",
                ["-t", "5", "shell", "getprop", "ro.serialno"] => UsbProperty,
                ["-t", "13", "shell", "getprop", "ro.serialno"] => SerialReply,
                ["-t", "12", "shell", "getprop", "ro.serialno"] => ReadIdentity(),
                _ => throw new InvalidOperationException("Unexpected operation in phone card test."),
            };
            return Task.FromResult(new AdbProcessResult(0, output, string.Empty, false));
        }

        private string Connect(string endpoint)
        {
            Connections.Add(endpoint);

            if (ConnectedRows is null)
            {
                return "failed to connect\n";
            }

            Rows = ConnectedRows;
            return $"connected to {endpoint}\n";
        }

        private string ReadIdentity()
        {
            ++IdentityReads;
            return SerialReply;
        }
    }

    private static async Task<(NormalDesktopComposition Composition, CardRunner Runner, FakeHost Host)>
        CreatePhoneCardsAsync(Fixture fixture, string? service = null, bool initialScan = true,
            DeviceProfile? second = null)
    {
        var composition = fixture.CreateComposition();
        VersionedConfigurationStore store = new(composition.DataPaths.ConfigurationFile);
        ConfigurationV2 saved = new()
        {
            Profiles = [new DeviceProfile { Id = ProfileId.New(), UsbIdentity = new UsbSerial("demo-one"),
                MdnsIdentity = service is null ? null : new MdnsServiceName(service),
                ConnectionEndpoint = NetworkEndpoint.Parse("phone.local:40001"), Alias = "Test phone" }],
        };
        if (second is not null)
        {
            saved.Profiles.Add(second);
        }

        Assert.Equal(ConfigurationCommitStatus.Committed, store.Commit(null, saved, CancellationToken.None).Status);
        await composition.InitializeAsync(CancellationToken.None);
        CardRunner runner = new();
        AdbGateway gateway = new(runner);
        FakeHost host = new();
        var devices = composition.Devices;
        devices.AttachLiveServices(new AdbDiscoveryService(gateway), new AdbPairingService(gateway), action => action(), gateway);
        devices.AttachSessionActions(new DeviceSessionViewModel(devices, composition.Profiles, composition.Configuration,
            store, new RuntimeBundleResult(null, RuntimeBundleStatus.Ready, null), host, action => action()));
        if (initialScan)
        {
            await devices.RefreshAsync();
        }

        return (composition, runner, host);
    }

    [AvaloniaFact]
    public async Task SingleReadyPhoneKeepsRefreshAndUsbOptionsAccessibleWithoutDuplicatingDiscovery()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        runner.Rows = CardRunner.Usb;
        devices.RefreshCommand.Execute(null);
        Window window = new() { Width = 420, Height = 670, Content = new Views.DevicesView { DataContext = devices } };
        window.Show();
        try
        {
            Control Item(string id) => Assert.Single(window.GetVisualDescendants().OfType<Control>(),
                control => AutomationProperties.GetAutomationId(control) == id);

            window.UpdateLayout();
            Assert.True(Item("devices.readyToStart").IsEffectivelyVisible);
            Assert.False(Item("devices.observedSelection").IsEffectivelyVisible);
            Assert.True(Item("devices.refreshHeader").Focus(Avalonia.Input.NavigationMethod.Tab));
            var details = Assert.IsType<ToggleButton>(Item("devices.connectionDetails"));
            Assert.True(details.Focus(Avalonia.Input.NavigationMethod.Tab));
            Assert.False(Item("devices.watchUsb").IsEffectivelyVisible);
            details.IsChecked = true;
            window.UpdateLayout();
            Assert.True(Item("devices.watchUsb").IsEffectivelyVisible);
            Assert.True(Item("devices.mirror").Focus(Avalonia.Input.NavigationMethod.Tab));

            runner.Rows += CardRunner.Wireless;
            devices.RefreshCommand.Execute(null);
            window.UpdateLayout();
            var switchPhone = Assert.IsType<ToggleButton>(Item("devices.switchPhone"));
            Assert.True(switchPhone.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.UpdateLayout();
            Assert.True(Item("devices.observedSelection").IsEffectivelyVisible);
            Assert.Equal(2, Assert.Single(devices.PhoneCards).Connections.Count);
            Assert.Null(host.Request);
        }
        finally
        {
            window.Close();
            devices.DisposeLive();
        }
    }

    private static void AssertPhoneActions(Window window, Control setup, Control doctor, Control clipboard, bool stacked)
    {
        double IconLeft(Control button) => Assert.Single(button.GetVisualDescendants().OfType<PathIcon>())
            .TranslatePoint(default, window)!.Value.X;

        double LabelRight(Control button)
        {
            var label = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>());
            return label.TranslatePoint(new(label.DesiredSize.Width, 0), window)!.Value.X;
        }

        foreach (var button in new[] { setup, doctor, clipboard })
        {
            Assert.True(button.Focus(NavigationMethod.Tab));
            var icon = Assert.Single(button.GetVisualDescendants().OfType<PathIcon>());
            var label = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>());
            double iconCenter = icon.TranslatePoint(new(0, icon.Bounds.Height / 2), button)!.Value.Y;
            double labelCenter = label.TranslatePoint(new(0, label.DesiredSize.Height / 2), button)!.Value.Y;
            Assert.InRange(Math.Abs(iconCenter - labelCenter), 0, 1);
        }

        if (stacked)
        {
            Assert.Equal(IconLeft(setup), IconLeft(doctor));
            Assert.Equal(IconLeft(doctor), IconLeft(clipboard));
            return;
        }

        double start = setup.TranslatePoint(default, window)!.Value.X;
        double end = clipboard.TranslatePoint(new(clipboard.Bounds.Width, 0), window)!.Value.X;
        double center = (IconLeft(doctor) + LabelRight(doctor)) / 2;
        Assert.InRange(Math.Abs(center - (start + end) / 2), 0, 1);
        Assert.InRange(IconLeft(setup) - start, 0, 10);
        Assert.InRange(end - LabelRight(clipboard), 0, 10);
    }

    [AvaloniaTheory]
    [InlineData(980, false)]
    [InlineData(420, true)]
    public async Task ReadyPhoneOffersModesAndExplicitAppPicker(int width, bool stacked)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        var catalog = new LaunchToolsTests.CaptureRunner();
        devices.AttachTools(new PhoneTools(catalog, "server"), new PresentationText(), fixture.Directory);
        runner.Rows = CardRunner.Usb;
        devices.RefreshCommand.Execute(null);
        var tools = devices.LaunchTools!;
        Window window = new() { Width = width, Height = 720, Content = new Views.DevicesView { DataContext = devices } };
        window.Show();
        try
        {
            Control Item(string id) => Assert.Single(window.GetVisualDescendants().OfType<Control>(),
                control => AutomationProperties.GetAutomationId(control) == id);

            window.UpdateLayout();
            AssertPhoneActions(window, Item("devices.openWirelessSetup"), Item("devices.doctor"),
                Item("devices.clipboard"), stacked);
            var mirror = Item("devices.mirror");
            var summary = Item("devices.phoneSummary");
            Assert.True(mirror.TranslatePoint(default, window)!.Value.Y >=
                summary.TranslatePoint(new(0, summary.Bounds.Height), window)!.Value.Y);
            Assert.InRange(mirror.TranslatePoint(new(mirror.Bounds.Width / 2, 0), window)!.Value.X,
                width / 2.0 - 10, width / 2.0 + 10);
            var sound = Assert.IsType<ToggleButton>(Item("launch.sound"));
            Assert.True(sound.IsChecked);
            Assert.True(sound.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Assert.False(sound.IsChecked);
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Assert.True(sound.IsChecked);
            var modePicker = Assert.IsType<Button>(Item("launch.modePicker"));
            Assert.True(modePicker.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            var menu = Assert.IsType<Flyout>(modePicker.Flyout);
            Assert.True(menu.IsOpen);
            var menuContent = Assert.IsType<StackPanel>(menu.Content);
            var modes = Assert.Single(menuContent.GetVisualDescendants().OfType<ListBox>());
            Assert.Equal(4, modes.ItemCount);
            Assert.Equal(0, modes.SelectedIndex);
            Assert.True(modes.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(menu.IsOpen);
            Assert.Equal(1, tools.Preset);
            modePicker.Flyout!.ShowAt(modePicker);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, modes.SelectedIndex);
            menu.Hide();
            var picker = Assert.IsType<Button>(Item("launch.choose"));
            Assert.True(picker.Focus(NavigationMethod.Tab));
            Assert.Empty(catalog.Commands);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            var flyout = Assert.IsType<Flyout>(picker.Flyout);
            Assert.True(flyout.IsOpen);
            Assert.Equal(3, catalog.Commands.Count);
            var content = Assert.IsType<StackPanel>(flyout.Content);
            var apps = Assert.Single(content.GetVisualDescendants().OfType<ListBox>());
            Assert.Equal(1, apps.ItemCount);
            apps.SelectedIndex = 0;
            Assert.Null(tools.Chosen);
            Assert.True(apps.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Assert.True(Item("launch.audio").IsEffectivelyVisible);
            Assert.True(picker.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(flyout.IsOpen);
            Assert.Equal(3, catalog.Commands.Count);
            var search = Assert.Single(content.GetVisualDescendants().OfType<TextBox>());
            search.Text = "missing";
            Assert.Empty(tools.Matches);
            Assert.Equal("Музыка", tools.Chosen?.Name);
            search.Text = "com.sample";
            Dispatcher.UIThread.RunJobs();
            var row = Assert.IsType<ListBoxItem>(apps.ContainerFromIndex(0));
            var popup = TopLevel.GetTopLevel(row)!;
            var point = row.TranslatePoint(new(16, 16), popup)!.Value;
            popup.MouseDown(point, MouseButton.Left);
            popup.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Assert.Equal("Музыка", tools.TargetLabel);
            tools.Clear.Execute(null);
            Assert.Equal(0, tools.Preset);
            Assert.True(modePicker.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(menu.IsOpen);
            Assert.Equal(0, modes.SelectedIndex);
            menu.Hide();
            Assert.False(Item("launch.audio").IsEffectivelyVisible);
            Assert.False(composition.HasDirtyGroups);
            Assert.Equal(0, host.Starts);
        }
        finally
        {
            window.Close();
            devices.DisposeLive();
        }
    }

    [AvaloniaFact]
    public async Task PhoneSummaryShowsOnlyKnownChannelsOfTheOwnedMirror()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        runner.Rows = "phone.local:40001 device model:Pixel transport_id:12\n";
        devices.RefreshCommand.Execute(null);
        var entry = devices.SessionActions!;
        Assert.Equal("Pixel · Wi-Fi", entry.PhoneSubtitle);
        Assert.Empty(entry.KnownChannels);
        InteractiveSession native = new();
        host.OnStart = (request, _) =>
        {
            native.SessionId = request.SessionId;
            return Task.FromResult<INativeSession>(native);
        };

        await entry.MirrorAsync();
        Assert.Empty(entry.KnownChannels);
        var attempt = ConnectionAttemptId.New();
        await native.EmitAsync(1, NativeLifecycleEventType.NativeReady);
        await native.EmitAsync(2, NativeLifecycleEventType.Connecting, attempt);
        await native.EmitAsync(3, NativeLifecycleEventType.StreamStarted, attempt);
        await AwaitSequenceAsync(entry, 3);
        Assert.Equal("session.video", Assert.Single(entry.KnownChannels).AutomationId);

        runner.Rows = CardRunner.Usb;
        devices.RefreshCommand.Execute(null);
        Assert.Null(devices.SelectedDeviceChoice);
        Assert.Single(Assert.Single(devices.PhoneCards).Connections).Select.Execute(null);
        Assert.Equal(AdbTransportKind.Usb, devices.SelectedObservedDevice?.TransportKind);
        Assert.Equal("Pixel", entry.PhoneSubtitle);
        Assert.False(entry.ShowUsbBadge);
        Assert.False(entry.ShowWifiBadge);
        await native.EmitAsync(4, NativeLifecycleEventType.TransportLost, attempt);
        await AwaitSequenceAsync(entry, 4);
        Assert.Equal(["session.video", "session.audio", "session.control"],
            entry.KnownChannels.Select(channel => channel.AutomationId));
        Assert.True(await entry.StopAsync());
        Assert.Empty(entry.KnownChannels);
        Assert.True(entry.ShowUsbBadge);
    }

    [AvaloniaTheory]
    [InlineData(TransportPreference.UsbOnly, 0, "doctor.usbOnly")]
    [InlineData(TransportPreference.NetworkOnly, 1, "doctor.networkOnly")]
    public async Task SavedModeControlsBothDoctorAndTheActualLaunch(TransportPreference mode, int allowed, string message)
    {
        using Fixture fixture = new();
        var (composition, _, host) = await CreatePhoneCardsAsync(fixture);
        var profiles = composition.Profiles;
        profiles.SelectedProfile = Assert.Single(profiles.Profiles);
        profiles.SelectedTransport = profiles.TransportChoices.Single(item => item.Value == mode);
        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await profiles.ApplyAsync(TestContext.Current.CancellationToken))?.Status);

        var devices = composition.Devices;
        var routes = Assert.Single(devices.PhoneCards).Connections;
        var actions = devices.SessionActions!;
        actions.SelectedLaunchProfile = Assert.Single(actions.ProfileChoices);
        routes[1 - allowed].Select.Execute(null);
        Assert.False(actions.MirrorAction.Enabled);
        Assert.Equal(new PresentationText().Get(message), actions.MirrorAction.Hint);
        await actions.MirrorAsync();
        Assert.Equal(0, host.Starts);

        routes[allowed].Select.Execute(null);
        Assert.True(actions.MirrorAction.Enabled, actions.MirrorAction.Hint);
        await actions.MirrorAsync();
        Assert.Equal(1, host.Starts);
        Assert.Empty(host.Request!.Plan.FallbackCandidates);
        Assert.Equal(allowed == 0 ? TransportKind.Usb : TransportKind.Network, host.Request.SelectedTransport);
        Assert.True(await actions.StopAsync());
    }

    [AvaloniaFact]
    public async Task PhoneCardsRefreshTheSavedUsbFallbackForOneLaunch()
    {
        using Fixture fixture = new();
        var (composition, _, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        Assert.Single(devices.PhoneCards).Connections[0].Select.Execute(null);
        await devices.SessionActions!.MirrorAsync();
        Assert.Equal("phone.local:45322", host.Request!.ReconnectEndpoint?.ToString());
        Assert.True(await devices.SessionActions.StopAsync());
    }

    [AvaloniaTheory]
    [InlineData(0, "demo-one")]
    [InlineData(1, "phone.local:45322")]
    public async Task PhoneCardsUseCurrentPortOnlyForTheValidatedLaunch(int route, string selector)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        var before = File.ReadAllBytes(composition.DataPaths.ConfigurationFile);
        runner.SerialReply = runner.UsbProperty = "independent-property";
        await devices.RefreshAsync();
        var routes = Assert.Single(devices.PhoneCards).Connections;
        routes[0].Select.Execute(null);
        routes[route].Select.Execute(null);
        var actions = devices.SessionActions!;
        Assert.True(actions.MirrorAction.Enabled);
        Assert.Contains("phone.local:45322", actions.MirrorAction.Hint);
        await actions.MirrorAsync();

        Assert.Equal(1, host.Starts);
        Assert.Equal(selector, host.Request!.SelectedAdbSerial);
        Assert.Equal("phone.local:45322", host.Request.ReconnectEndpoint?.ToString());
        Assert.Equal("phone.local:40001", Assert.Single(composition.Configuration.Draft!.Profiles).ConnectionEndpoint?.ToString());
        Assert.Equal(before, File.ReadAllBytes(composition.DataPaths.ConfigurationFile));
        Assert.False(composition.HasDirtyGroups);
        Assert.True(await actions.StopAsync());
    }

    [AvaloniaTheory]
    [InlineData(null, true)]
    [InlineData("demo-svc", false)]
    [InlineData("demo-svc._adb-tls-connect._tcp.", false)]
    public async Task PhoneCardsRetainTheExactMdnsSelectorAndResolveItsPort(string? savedService, bool withUsb)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, savedService);
        var devices = composition.Devices;
        const string selector = "demo-svc._adb-tls-connect._tcp";
        runner.Rows = (withUsb ? CardRunner.Usb : "") + $"{selector} device transport_id:12\n";
        runner.Services = "demo-svc _adb-tls-pairing._tcp phone.local:41234\n" +
            "demo-svc _adb-tls-connect._tcp. phone.local:49000\n";
        await devices.RefreshAsync();
        devices.SelectedDeviceChoice = devices.ObservedDevices.Last();
        var actions = devices.SessionActions!;
        actions.SelectedLaunchProfile = Assert.Single(actions.ProfileChoices);
        Assert.True(actions.MirrorAction.Enabled);
        await actions.MirrorAsync();
        Assert.Equal(selector, host.Request!.SelectedAdbSerial);
        Assert.Equal("phone.local:49000", host.Request.ReconnectEndpoint?.ToString());
        Assert.True(await actions.StopAsync());
    }

    [AvaloniaFact]
    public async Task PhoneCardsDoNotSubstituteANewlyScannedPortAfterClick()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        Assert.Single(devices.PhoneCards).Connections[0].Select.Execute(null);
        var actions = devices.SessionActions!;
        Task launch = actions.MirrorAsync();
        runner.Rows = CardRunner.Usb + "phone.local:46666 device transport_id:12\n";
        await devices.RefreshAsync();
        await launch;
        Assert.Equal(0, host.Starts);
        Assert.Contains("changed during launch", actions.Status);
        Assert.Contains("phone.local:46666", actions.MirrorAction.Hint);
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task PhoneCardsRejectAConflictingLivePropertyEvenForSavedService(int selected)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, "demo-svc");
        var devices = composition.Devices;
        runner.Rows = CardRunner.Usb + "demo-svc._adb-tls-connect._tcp device transport_id:12\n";
        runner.Services = "demo-svc _adb-tls-connect._tcp phone.local:49000\n";
        runner.UsbProperty = "unrelated";
        await devices.RefreshAsync();
        devices.SelectedDeviceChoice = devices.ObservedDevices[selected];
        var actions = devices.SessionActions!;
        actions.SelectedLaunchProfile = Assert.Single(actions.ProfileChoices);
        Assert.False(actions.MirrorAction.Enabled);
        await actions.MirrorAsync();
        Assert.Equal(0, host.Starts);
    }

    [AvaloniaTheory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task PhoneCardsRefreshDirectPortWithMissingButNotAmbiguousService(int selected, bool ambiguous)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, "demo-svc");
        var devices = composition.Devices;
        if (ambiguous)
        {
            runner.Services = "demo-svc _adb-tls-connect._tcp phone.local:45322\n" +
                "demo-svc _adb-tls-connect._tcp phone.local:48888\n";
            await devices.RefreshAsync();
        }

        devices.SelectedDeviceChoice = devices.ObservedDevices[selected];
        var actions = devices.SessionActions!;
        actions.SelectedLaunchProfile = Assert.Single(actions.ProfileChoices);
        Assert.Equal(!ambiguous, actions.MirrorAction.Enabled);
        await actions.MirrorAsync();

        if (ambiguous)
        {
            Assert.Equal(0, host.Starts);
            return;
        }

        Assert.Equal("phone.local:45322", host.Request!.ReconnectEndpoint?.ToString());
        var saved = Assert.Single(composition.Configuration.Draft!.Profiles);
        Assert.Equal("demo-svc", saved.MdnsIdentity?.Value);
        Assert.Equal("phone.local:40001", saved.ConnectionEndpoint?.ToString());
        Assert.True(await actions.StopAsync());
    }

    [AvaloniaFact]
    public async Task PhoneCardsBindFreshMdnsSelectionToNewProfileAndLaunchItWithoutUsb()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        const string selector = "demo-svc._adb-tls-connect._tcp";
        runner.Rows = $"{selector} device transport_id:12\n";
        runner.Services = "demo-svc _adb-tls-connect._tcp phone.local:49000\n";
        await devices.RefreshAsync();
        devices.SelectedDeviceChoice = Assert.Single(devices.ObservedDevices);

        var profiles = composition.Profiles;
        profiles.AttachObservedDevices(devices);
        profiles.BeginNewProfile();
        Assert.True(profiles.TryUseSelectedTransport());
        Assert.Empty(profiles.UsbSerial);
        Assert.Equal("phone.local:49000", profiles.ConnectionEndpoint);
        profiles.Alias = "Wi-Fi phone";
        Assert.True(profiles.TrySaveToDraft());
        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await profiles.ApplyAsync(TestContext.Current.CancellationToken))?.Status);

        var actions = devices.SessionActions!;
        actions.SelectedLaunchProfile = Assert.Single(actions.ProfileChoices, profile => profile.Label == "Wi-Fi phone");
        await actions.MirrorAsync();
        Assert.Equal(1, host.Starts);
        Assert.Equal(selector, host.Request!.SelectedAdbSerial);
        Assert.Equal(selector, host.Request.Plan.Preferred.MdnsService?.Value);
        Assert.Equal("phone.local:49000", host.Request.ReconnectEndpoint?.ToString());
        Assert.True(await actions.StopAsync());
    }

    [AvaloniaTheory]
    [InlineData(0, null, false)]
    [InlineData(2, null, false)]
    [InlineData(0, "demo-svc", false)]
    [InlineData(0, null, true)]
    [InlineData(0, "demo-svc", true)]
    public async Task PhoneCardsRejectSavedRouteNowOwnedByAnotherUsb(int selected, string? service, bool mdns)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, service);
        var devices = composition.Devices;
        const string endpoint = "phone.local:40001";
        string selector = mdns ? "demo-svc._adb-tls-connect._tcp" : endpoint;
        runner.Rows = CardRunner.Usb + "demo-two device usb:2 model:Test transport_id:6\n" +
            $"{selector} device transport_id:12\n";
        runner.SerialReply = "second-device";
        runner.Services = mdns ? $"demo-svc _adb-tls-connect._tcp {endpoint}\n" : "";
        await devices.RefreshAsync();

        Assert.Equal(2, devices.PhoneCards.Single(card => card.Connections[0].Choice.Device.Serial == "demo-two").Connections.Count);
        devices.SelectedDeviceChoice = devices.ObservedDevices[selected];
        var actions = devices.SessionActions!;
        actions.SelectedLaunchProfile = Assert.Single(actions.ProfileChoices);
        Assert.False(actions.MirrorAction.Enabled);
        await actions.MirrorAsync();
        Assert.Equal(0, host.Starts);
    }

    [AvaloniaTheory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task PhoneCardsRejectPositiveSerialMismatchEvenWithoutSecondUsb(int selected, bool wifiOnly)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);

        if (wifiOnly)
        {
            var profiles = composition.Profiles;
            profiles.SelectedProfile = Assert.Single(profiles.Profiles);
            profiles.SelectedTransport = profiles.TransportChoices.Single(item => item.Value == TransportPreference.NetworkOnly);
            Assert.Equal(ConfigurationSessionApplyStatus.Applied,
                (await profiles.ApplyAsync(TestContext.Current.CancellationToken))?.Status);
        }

        var devices = composition.Devices;
        runner.Rows = CardRunner.Usb + CardRunner.Wireless.Replace("45322", "40001", StringComparison.Ordinal);
        runner.SerialReply = "different";
        await devices.RefreshAsync();
        devices.SelectedDeviceChoice = devices.ObservedDevices[selected];
        var actions = devices.SessionActions!;
        actions.SelectedLaunchProfile = Assert.Single(actions.ProfileChoices);
        Assert.False(actions.MirrorAction.Enabled);
        await actions.MirrorAsync();
        Assert.Equal(0, host.Starts);

        // A missing property in a new scan is not evidence of a mismatch.
        runner.SerialReply = "unknown";
        await devices.RefreshAsync();
        devices.SelectedDeviceChoice = devices.ObservedDevices[selected];
        Assert.True(actions.MirrorAction.Enabled, actions.MirrorAction.Hint);
    }

    [AvaloniaFact]
    public async Task PhoneCardsKeepSavedRouteWithoutIndependentObservations()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, "demo-svc");
        runner.Rows = CardRunner.Usb;
        var devices = composition.Devices;
        await devices.RefreshAsync();
        devices.PhoneCards[0].Connections[0].Select.Execute(null);
        var actions = devices.SessionActions!;
        Assert.True(actions.MirrorAction.Enabled);
        await actions.MirrorAsync();
        Assert.Equal("phone.local:40001", host.Request!.ReconnectEndpoint?.ToString());
        Assert.True(await actions.StopAsync());
    }

    [AvaloniaTheory]
    [InlineData("identity")]
    [InlineData("duplicate")]
    [InlineData("manual")]
    [InlineData("ambiguous")]
    [InlineData("pairingOnly")]
    [InlineData("stale")]
    public async Task PhoneCardsRequireFreshUnambiguousWifiEvidence(string scenario)
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture);
        var devices = composition.Devices;
        if (scenario == "identity")
        {
            runner.UsbProperty = "different";
        }

        if (scenario == "duplicate")
        {
            runner.Rows += "phone.local:50000 device transport_id:13\n";
        }

        if (scenario == "manual")
        {
            devices.OpenWirelessSetup();
            devices.ShowManualConnection();
            devices.ManualConnectionEndpoint = "other.local:49000";
        }

        if (scenario is "ambiguous" or "pairingOnly" or "stale")
        {
            runner.Rows = CardRunner.Usb + "demo-svc._adb-tls-connect._tcp device transport_id:12\n";
            runner.Services = "demo-svc _adb-tls-connect._tcp phone.local:49000\n";
            await devices.RefreshAsync();
            runner.Services = scenario switch
            {
                "ambiguous" => runner.Services + "demo-svc _adb-tls-connect._tcp phone.local:51000\n",
                "pairingOnly" => "demo-svc _adb-tls-pairing._tcp phone.local:49000\n",
                _ => "",
            };
        }

        await devices.RefreshAsync();
        devices.SelectedDeviceChoice = devices.ObservedDevices[1];
        var actions = devices.SessionActions!;
        actions.SelectedLaunchProfile = Assert.Single(actions.ProfileChoices);
        Assert.False(actions.MirrorAction.Enabled);
        await actions.MirrorAsync();
        Assert.Equal(0, host.Starts);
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
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.False(routes[0].IsEffectivelyVisible);
            Assert.True(Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "devices.mirror").IsFocused);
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
