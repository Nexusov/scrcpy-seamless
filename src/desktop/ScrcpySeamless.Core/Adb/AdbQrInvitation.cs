using System.Security.Cryptography;

namespace ScrcpySeamless.Core.Adb;

/// <summary>ADB QR pairing uses a random service name and password, distinct from a manual six-digit code.</summary>
public sealed class AdbQrInvitation
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(2);
    private const int InstanceLength = 10;
    private const int PasswordLength = 22;
    private readonly string password = RandomNumberGenerator.GetString(Alphabet, PasswordLength);
    private readonly string instance = "studio-" + RandomNumberGenerator.GetString(Alphabet, InstanceLength);

    /// <summary>Render locally once. Never log or persist the payload.</summary>
    public string CreatePayload() => $"WIFI:T:ADB;S:{instance};P:{password};;";

    public string GetPasswordForStandardInput() => password;

    /// <summary>The scan deadline bounds discovery. Once matched, use the normal ADB pairing timeout.</summary>
    public async Task<AdbResult<NetworkEndpoint>> WaitForEndpointAsync(IAdbQrGateway gateway, CancellationToken cancellationToken)
    {
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        scan.CancelAfter(ScanTimeout);

        try
        {
            while (true)
            {
                scan.Token.ThrowIfCancellationRequested();
                var snapshot = await gateway.GetServicesAsync(scan.Token);
                scan.Token.ThrowIfCancellationRequested();

                if (!snapshot.IsSuccess)
                {
                    return AdbResult<NetworkEndpoint>.Error(snapshot.Failure);
                }

                var candidate = FindEndpoint(snapshot.Value!);

                if (!candidate.IsSuccess)
                {
                    return AdbResult<NetworkEndpoint>.Error(candidate.Failure);
                }

                if (candidate.Value is not null)
                {
                    return AdbResult<NetworkEndpoint>.Success(candidate.Value);
                }

                await Task.Delay(ScanInterval, scan.Token);
            }
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return AdbResult<NetworkEndpoint>.Error(AdbFailureKind.QrExpired);
        }
    }

    /// <summary>Ignore connection services and unrelated requests, even if only one phone is nearby.</summary>
    public AdbResult<NetworkEndpoint?> FindEndpoint(IReadOnlyList<AdbMdnsService> services)
    {
        NetworkEndpoint? match = null;

        foreach (var service in services)
        {
            if (service.Kind != AdbServiceKind.Pairing ||
                !string.Equals(service.InstanceName, instance, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match is not null && !match.Equals(service.Endpoint))
            {
                return AdbResult<NetworkEndpoint?>.Error(AdbFailureKind.AmbiguousDiscovery);
            }

            match = service.Endpoint;
        }

        return AdbResult<NetworkEndpoint?>.Success(match);
    }
}

public interface IAdbQrGateway : IAdbGateway
{
    Task<AdbResult<bool>> PairQrAsync(NetworkEndpoint endpoint, AdbQrInvitation invitation, CancellationToken cancellationToken);
}
