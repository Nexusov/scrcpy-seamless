using System.Windows.Input;
using Avalonia.Media.Imaging;
using Net.Codecrete.QrCodeGenerator;
using ScrcpySeamless.Core.Adb;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DevicesViewModel
{
    private ICommand? pairQrCommand;
    private bool isQrPairing;
    private Bitmap? pairingQrImage;

    public string PairQrLabel => text.Get("devices.live.scanQr");
    public string QrInstructions => text.Get("devices.live.qrInstructions");
    public ICommand PairQrCommand => pairQrCommand ??= new ActionCommand(() => _ = PairQrAsync());
    public bool IsQrPairing { get => isQrPairing; private set => SetProperty(ref isQrPairing, value); }

    public bool ShowQrInstructions => PairingQrImage is not null;

    public Bitmap? PairingQrImage
    {
        get => pairingQrImage;
        private set
        {
            var previous = pairingQrImage;

            if (SetProperty(ref pairingQrImage, value))
            {
                previous?.Dispose();
                OnPropertyChanged(nameof(ShowQrInstructions));
                OnPropertyChanged(nameof(CanCloseWirelessSetup));
            }
        }
    }

    internal Task PairQrAsync(CancellationToken cancellationToken = default)
    {
        if (!IsWirelessSetupOpen || !CanRefresh || connectionGateway is not IAdbQrGateway gateway)
        {
            return Task.CompletedTask;
        }

        return TrackAdbOperation(() => PairCoreAsync(cancellationToken, gateway), direct: true);
    }

    private async Task<AdbResult<AdbPairingOutcome>> ScanQrAsync(IAdbQrGateway gateway, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var invitation = new AdbQrInvitation();
        PairingQrImage = RenderInvitation(invitation);
        var endpoint = await invitation.WaitForEndpointAsync(gateway, token);
        token.ThrowIfCancellationRequested();
        PairingQrImage = null;

        if (!endpoint.IsSuccess)
        {
            return AdbResult<AdbPairingOutcome>.Error(endpoint.Failure);
        }

        var result = await gateway.PairQrAsync(endpoint.Value!, invitation, token);
        return result.IsSuccess && result.Value
            ? AdbResult<AdbPairingOutcome>.Success(new AdbPairingOutcome(true, null, null))
            : AdbResult<AdbPairingOutcome>.Error(result.IsSuccess ? AdbFailureKind.PairingRejected : result.Failure);
    }

    private static Bitmap RenderInvitation(AdbQrInvitation invitation)
    {
        var qr = QrCode.EncodeText(invitation.CreatePayload(), QrCode.Ecc.Medium);
        using var png = new MemoryStream(qr.ToPngBitmap(6, 4));
        return new Bitmap(png);
    }

    private void ClearQr()
    {
        PairingQrImage = null;
        IsQrPairing = false;
    }
}
