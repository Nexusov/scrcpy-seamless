using System.Globalization;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;

namespace ScrcpySeamless.Infrastructure.Adb;

public sealed record AdbParseResult<T>(IReadOnlyList<T> Items, int MalformedLineCount);

/** Server-reported health of ADB mDNS discovery, independent of service count. */
public enum AdbMdnsCheckStatus { Available, Unavailable, Unrecognized }

/** Parses untrusted ADB text without treating daemon notices as devices. */
public static class AdbResponseParser
{
    private const string PairingServiceType = "_adb-tls-pairing._tcp";
    private const string ConnectionServiceType = "_adb-tls-connect._tcp";
    private const string PairingCodePrompt = "Enter pairing code: ";
    private const string PairingSuccessPrefix = "Successfully paired to ";
    private const string PairingFailurePrefix = "Failed:";
    private const string PairingFailedToPairPrefix = "Failed to pair";
    private const string MdnsVersionPrefix = "mdns daemon version [";
    private const string MdnsDaemonUnavailable = "ERROR: mdns daemon unavailable";
    private const string MdnsDiscoveryDisabled = "ERROR: mdns discovery disabled";
    private const string ConnectionServiceSerialSuffix = "._adb-tls-connect._tcp";

    /** Distinguishes ADB errors on stderr from routine daemon startup notices. */
    public static bool HasErrorDiagnostics(string standardError)
    {
        return ReadDataLines(standardError).Any(line =>
            line.StartsWith("error:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("adb: error:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("failed to ", StringComparison.OrdinalIgnoreCase));
    }

    public static AdbParseResult<AdbDevice> ParseDevices(string output)
    {
        List<AdbDevice> devices = [];
        int malformedLineCount = 0;

        foreach (string line in ReadDataLines(output))
        {
            if (line.StartsWith("List of devices attached", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            if (fields.Length < 2 || fields[0].Equals("error:", StringComparison.OrdinalIgnoreCase))
            {
                malformedLineCount++;
                continue;
            }

            AdbDeviceState? state = fields[1] switch
            {
                "device" => AdbDeviceState.Device,
                "offline" => AdbDeviceState.Offline,
                "unauthorized" => AdbDeviceState.Unauthorized,
                "no" when fields.Length > 2 && fields[2] is "permissions" or "permissions;" => AdbDeviceState.Other,
                "recovery" or "sideload" or "bootloader" => AdbDeviceState.Other,
                _ => null,
            };

            if (state is null)
            {
                malformedLineCount++;
                continue;
            }

            string? modelField = fields.Skip(2)
                .FirstOrDefault(field => field.StartsWith("model:", StringComparison.Ordinal));
            string? model = modelField is null
                ? null
                : modelField["model:".Length..].Replace('_', ' ');
            bool hasUsbRoute = fields.Skip(2).Any(field =>
                field.StartsWith("usb:", StringComparison.Ordinal) && field.Length > "usb:".Length);
            string[] transportIdFields = fields.Skip(2)
                .Where(field => field.StartsWith("transport_id:", StringComparison.Ordinal)).ToArray();
            ulong? transportId = transportIdFields.Length == 1 &&
                ulong.TryParse(transportIdFields[0]["transport_id:".Length..], NumberStyles.None,
                    CultureInfo.InvariantCulture, out ulong parsedId) && parsedId > 0
                    ? parsedId : null;
            AdbTransportKind transportKind = hasUsbRoute
                ? AdbTransportKind.Usb
                : NetworkEndpoint.TryParse(fields[0], out _) ||
                  fields[0].EndsWith(ConnectionServiceSerialSuffix, StringComparison.OrdinalIgnoreCase)
                    ? AdbTransportKind.Network
                    : AdbTransportKind.Unknown;
            devices.Add(new AdbDevice(fields[0], state.Value, model, transportKind, transportId));
        }

        return new AdbParseResult<AdbDevice>(devices, malformedLineCount);
    }

    public static AdbParseResult<AdbMdnsService> ParseMdnsServices(string output)
    {
        List<AdbMdnsService> services = [];
        int malformedLineCount = 0;

        foreach (string line in ReadDataLines(output))
        {
            if (line.StartsWith("List of discovered mdns services", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            if (fields.Length != 3)
            {
                malformedLineCount++;
                continue;
            }

            string type = fields[1].TrimEnd('.');
            AdbServiceKind? kind = type switch
            {
                PairingServiceType => AdbServiceKind.Pairing,
                ConnectionServiceType => AdbServiceKind.Connection,
                _ => null,
            };

            if (kind is null)
            {
                continue;
            }

            if (!NetworkEndpoint.TryParse(fields[2], out NetworkEndpoint? endpoint) || endpoint is null)
            {
                malformedLineCount++;
                continue;
            }

            services.Add(new AdbMdnsService(fields[0].TrimEnd('.'), kind.Value, endpoint));
        }

        return new AdbParseResult<AdbMdnsService>(services, malformedLineCount);
    }

    /** Interprets the pinned ADB server's health reply, whose error can exit zero. */
    public static AdbMdnsCheckStatus ParseMdnsCheck(string output)
    {
        string[] lines = ReadDataLines(output).ToArray();

        if (lines.Length != 1)
        {
            return AdbMdnsCheckStatus.Unrecognized;
        }

        string response = lines[0];

        if (response.Equals(MdnsDaemonUnavailable, StringComparison.OrdinalIgnoreCase)
            || response.Equals(MdnsDiscoveryDisabled, StringComparison.OrdinalIgnoreCase))
        {
            return AdbMdnsCheckStatus.Unavailable;
        }

        bool hasVersion = response.StartsWith(MdnsVersionPrefix, StringComparison.OrdinalIgnoreCase)
            && response.EndsWith(']') && response.Length > MdnsVersionPrefix.Length + 1;
        return hasVersion ? AdbMdnsCheckStatus.Available : AdbMdnsCheckStatus.Unrecognized;
    }

    /** Accepts ADB success both with and without its non-newline input prompt. */
    public static bool IsPairingSuccessful(int exitCode, string output)
    {
        return exitCode == 0 && ReadDataLines(output)
            .Any(line => line.StartsWith(PairingSuccessPrefix, StringComparison.OrdinalIgnoreCase)
                || line.StartsWith(PairingCodePrompt + PairingSuccessPrefix, StringComparison.OrdinalIgnoreCase));
    }

    /** Recognizes only the ADB pairing command's explicit rejection lines. */
    public static bool IsPairingRejected(string output)
    {
        return ReadDataLines(output).Any(line =>
        {
            string response = line.StartsWith(PairingCodePrompt, StringComparison.OrdinalIgnoreCase)
                ? line[PairingCodePrompt.Length..]
                : line;
            return response.StartsWith(PairingFailurePrefix, StringComparison.OrdinalIgnoreCase)
                || response.StartsWith(PairingFailedToPairPrefix, StringComparison.OrdinalIgnoreCase);
        });
    }

    public static bool IsConnectSuccessful(int exitCode, string output, NetworkEndpoint expectedEndpoint)
    {
        if (exitCode != 0)
        {
            return false;
        }

        foreach (string line in ReadDataLines(output))
        {
            string prefix = line.StartsWith("already connected to ", StringComparison.OrdinalIgnoreCase)
                ? "already connected to "
                : "connected to ";

            if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string address = line[prefix.Length..].Trim();

            if (NetworkEndpoint.TryParse(address, out NetworkEndpoint? reportedEndpoint)
                && reportedEndpoint is not null
                && reportedEndpoint.Port == expectedEndpoint.Port
                && string.Equals(reportedEndpoint.Host, expectedEndpoint.Host, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> ReadDataLines(string output)
    {
        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();

            if (trimmed.Length == 0 || trimmed.StartsWith('*') || trimmed.StartsWith("adb server version", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return trimmed;
        }
    }

}
