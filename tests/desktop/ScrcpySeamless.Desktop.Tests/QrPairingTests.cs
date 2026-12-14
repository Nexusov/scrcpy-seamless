using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ScrcpySeamless.Desktop.Views;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.Adb;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed class QrPairingTests
{
    [Fact]
    public async Task OnlyTheRequestedPairingServiceGetsTheOneTimePasswordThroughStandardInput()
    {
        var invitation = new AdbQrInvitation();
        string payload = invitation.CreatePayload();
        Assert.Matches("^WIFI:T:ADB;S:studio-[A-Za-z0-9]{10};P:[A-Za-z0-9]{22};;$", payload);
        string instance = payload.Split(';')[1][2..];
        string password = payload.Split(';')[2][2..];
        Assert.DoesNotContain(password, invitation.ToString()!);
        var next = new AdbQrInvitation();
        Assert.DoesNotContain(instance, next.CreatePayload());
        Assert.DoesNotContain(password, next.CreatePayload());

        var runner = new Runner();
        var gateway = new AdbGateway(runner);
        runner.Scan.TrySetResult(Success(
            $"{instance}\t_adb-tls-connect._tcp\t192.0.2.2:30000\n" +
            $"{instance}-other\t_adb-tls-pairing._tcp\t192.0.2.2:30001\n" +
            $"{instance}\t_adb-tls-pairing._tcp\t192.0.2.2:30002\n"));
        var token = TestContext.Current.CancellationToken;
        var endpoint = await invitation.WaitForEndpointAsync(gateway, token);
        Assert.True(endpoint.IsSuccess);
        Assert.Equal("192.0.2.2:30002", endpoint.Value!.ToString());
        Assert.Equal(AdbFailureKind.InvalidInput, (await gateway.PairAsync(endpoint.Value, password, token)).Failure);
        Assert.True((await gateway.PairQrAsync(endpoint.Value, invitation, token)).IsSuccess);
        Assert.Equal(["pair", "192.0.2.2:30002"], runner.PairArguments);
        Assert.Equal(password, runner.PairInput);
    }

    [Fact]
    public void AmbiguousQrTargetsNeverChooseTheFirstHost()
    {
        var invitation = new AdbQrInvitation();
        string instance = invitation.CreatePayload().Split(';')[1][2..];
        Assert.True(NetworkEndpoint.TryParse("192.0.2.2:31000", out var first));
        Assert.True(NetworkEndpoint.TryParse("192.0.2.2:32000", out var second));
        var match = new AdbMdnsService(instance, AdbServiceKind.Pairing, first!);
        Assert.Null(invitation.FindEndpoint([match with { Kind = AdbServiceKind.Connection }]).Value);
        Assert.Null(invitation.FindEndpoint([match with { InstanceName = "another" }]).Value);
        Assert.Equal(first, invitation.FindEndpoint([match, match]).Value);
        Assert.Equal(AdbFailureKind.AmbiguousDiscovery,
            invitation.FindEndpoint([match, match with { Endpoint = second! }]).Failure);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VisibleQrCodeIsRemovedOnCancellationAndThePendingScanIsStillOwned(bool cancelCollapsed)
    {
        var runner = new Runner { InitialSetup = true };
        var gateway = new AdbGateway(runner);
        DevicesViewModel devices = new(StaticDevicePresentationSource.Empty(), new PresentationText());
        devices.AttachLiveServices(new AdbDiscoveryService(gateway), new AdbPairingService(gateway),
            action => action(), gateway);
        var token = TestContext.Current.CancellationToken;
        await devices.PairQrAsync(token);
        Assert.False(devices.IsPairing);
        devices.OpenWirelessSetup();
        var view = new DevicesView { DataContext = devices };
        var window = new Window { Width = 480, Height = 640, Content = view };
        window.Show();
        devices.PairingCode = "123456";
        Task pending = devices.PairQrAsync(token);
        Assert.NotNull(devices.PairingQrImage);
        Assert.True(devices.IsQrPairing);
        Assert.False(devices.CanRefresh);
        Assert.Empty(devices.PairingCode);
        await devices.PairQrAsync(token);
        Assert.Equal(1, runner.Scans);

        try
        {
            window.UpdateLayout();
            var image = Assert.Single(view.GetVisualDescendants().OfType<Image>(),
                control => AutomationProperties.GetAutomationId(control) == "devices.pairingQrImage");
            Assert.Same(devices.PairingQrImage, image.Source);
            Assert.True(image.IsEffectivelyVisible);
            var invitation = image.Source;
            devices.CloseWirelessSetup();
            Assert.False(devices.IsWirelessSetupOpen);
            Assert.False(image.IsEffectivelyVisible);
            Assert.True(devices.IsQrPairing);
            var cancel = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "devices.cancelCollapsedQr");
            Assert.True(cancel.IsEffectivelyEnabled && cancel.IsEffectivelyVisible);
            devices.OpenWirelessSetup();
            Assert.Same(invitation, image.Source);
            Assert.True(image.IsEffectivelyVisible);
            Assert.Equal(1, runner.Scans);
            Assert.False(pending.IsCompleted);
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(),
                control => control.Text == devices.QrInstructions && control.IsEffectivelyVisible);
            Assert.Contains(view.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "devices.cancelQr"
                    && button.IsEffectivelyEnabled && button.IsEffectivelyVisible);

            if (cancelCollapsed)
            {
                devices.CloseWirelessSetup();
                cancel.Command!.Execute(null);
                Assert.Null(devices.PairingQrImage);
                Assert.False(devices.IsQrPairing);
                Assert.True(devices.HasPairNotice);
                Assert.Equal(devices.PairingMessage, devices.CollapsedWifiHint);
            }
        }
        finally
        {
            window.Close();
        }

        Assert.Null(devices.PairingQrImage);
        Assert.False(devices.IsQrPairing);
        Assert.False(devices.CanCloseWirelessSetup);
        runner.Scan.TrySetResult(Success("another\t_adb-tls-pairing._tcp\t192.0.2.2:31000\n"));
        await pending;
        Assert.True(devices.CanCloseWirelessSetup);
        Assert.Null(runner.PairArguments);
        Assert.Null(devices.PairingOutcome);
        devices.DisposeLive();
    }

    private static AdbProcessResult Success(string stdout) => new(0, stdout, string.Empty, false);

    private sealed class Runner : IAdbProcessRunner
    {
        public bool InitialSetup { get; set; }
        public TaskCompletionSource<AdbProcessResult> Scan { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Scans { get; private set; }
        public IReadOnlyList<string>? PairArguments { get; private set; }
        public string? PairInput { get; private set; }

        public Task<AdbProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout,
            CancellationToken cancellationToken, string? standardInput = null)
        {
            if (arguments is ["mdns", "services"])
            {
                if (InitialSetup)
                {
                    InitialSetup = false;
                    return Task.FromResult(Success("another\t_adb-tls-pairing._tcp\t192.0.2.2:31000\n"));
                }

                Scans++;
                return Scan.Task;
            }

            if (arguments is ["devices", "-l"])
            {
                return Task.FromResult(Success("List of devices attached\n"));
            }

            if (arguments is ["pair", var endpoint])
            {
                PairArguments = arguments;
                PairInput = standardInput;
                return Task.FromResult(Success($"Successfully paired to {endpoint}"));
            }

            throw new InvalidOperationException();
        }
    }
}
