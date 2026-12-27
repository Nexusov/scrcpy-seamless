using System.Diagnostics;
using System.Globalization;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Core.Options;

namespace ScrcpySeamless.Infrastructure.NativeHost;

/// <summary>Starts one explicitly selected machine-protocol native child.</summary>
public sealed class MachineNativeHost : INativeHost
{
    internal const string StartMutedVariable = "SCRCPY_SEAMLESS_START_MUTED";
    private readonly string nativeExecutablePath;
    private readonly string serverPath;
    private readonly string adbExecutablePath;
    private readonly bool enableOpenScreenMdnsCompatibility;
    private readonly Func<IReadOnlyDictionary<string, string>>? panelLabels;
    private readonly Func<bool>? hideMirrorToolsOnLaunch;

    public bool UsesMachineProtocol => true;

    /// <summary>Captures absolute, existing runtime components before any child is created.</summary>
    public MachineNativeHost(string nativeExecutablePath, string serverPath, string adbExecutablePath,
        bool enableOpenScreenMdnsCompatibility = false, Func<IReadOnlyDictionary<string, string>>? panelLabels = null,
        Func<bool>? hideMirrorToolsOnLaunch = null)
    {
        this.panelLabels = panelLabels;
        this.hideMirrorToolsOnLaunch = hideMirrorToolsOnLaunch;
        this.nativeExecutablePath = RequireFile(nativeExecutablePath);
        this.serverPath = RequireFile(serverPath);
        this.adbExecutablePath = RequireFile(adbExecutablePath);
        this.enableOpenScreenMdnsCompatibility = enableOpenScreenMdnsCompatibility;
    }

    /// <summary>Transfers ownership only after the binary handshake and NativeReady event.</summary>
    public async Task<INativeSession> StartAsync(NativeStartRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("The machine native parent guard requires Windows or Linux.");
        }

        return await MachineNativeSession.StartAsync(request.SessionId, CreateStartInfo(request), cancellationToken);
    }

    /// <summary>Builds discrete, validated arguments from a committed launch snapshot.</summary>
    internal ProcessStartInfo CreateStartInfo(NativeStartRequest request)
    {
        OptionSelectionResult selection = OptionSelectionValidator.EvaluateForDesktop(request.Mirroring);

        if (!selection.IsValid)
        {
            throw new InvalidOperationException("The native launch contains unsupported or invalid options.");
        }

        using Process parent = Process.GetCurrentProcess();
        long parentCreated = OperatingSystem.IsLinux()
            ? ParseLinuxStartTime(File.ReadAllText("/proc/self/stat"))
            : parent.StartTime.ToUniversalTime().ToFileTimeUtc();
        ProcessStartInfo startInfo = new()
        {
            FileName = nativeExecutablePath,
            WorkingDirectory = Path.GetDirectoryName(nativeExecutablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--seamless-machine");
        startInfo.ArgumentList.Add($"--seamless-session-id={request.SessionId.Value:D}");
        startInfo.ArgumentList.Add($"--seamless-parent-pid={parent.Id.ToString(CultureInfo.InvariantCulture)}");
        startInfo.ArgumentList.Add($"--seamless-parent-created={parentCreated.ToString(CultureInfo.InvariantCulture)}");
        startInfo.ArgumentList.Add($"--seamless-connection-plan={NativeConnectionPlanSerializer.Serialize(request)}");
        startInfo.ArgumentList.Add("-s");
        startInfo.ArgumentList.Add(request.SelectedAdbSerial);

        foreach (string argument in selection.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!request.Mirroring.Options.ContainsKey("window-title"))
        {
            startInfo.ArgumentList.Add("--window-title=Phone-Seamless");
        }

        startInfo.ArgumentList.Add("--pause-on-exit=false");
        startInfo.Environment["ADB"] = adbExecutablePath;
        startInfo.Environment["SCRCPY_SERVER_PATH"] = serverPath;

        if (OperatingSystem.IsLinux())
        {
            startInfo.Environment["SCRCPY_ICON_DIR"] = startInfo.WorkingDirectory;
            // Share the control center's X11 display, including under XWayland.
            if (startInfo.Environment.TryGetValue("DISPLAY", out string? display) && !string.IsNullOrWhiteSpace(display))
            {
                startInfo.Environment["SDL_VIDEO_DRIVER"] = "x11";
            }
        }

        startInfo.Environment.Remove("SCRCPY_STOP_EVENT");
        startInfo.Environment.Remove("SCRCPY_RECONNECT_SERIAL");

        startInfo.Environment.Remove("ANDROID_SERIAL");
        startInfo.Environment.Remove("SC_AUDIO_PACKAGE");
        startInfo.Environment.Remove(StartMutedVariable);

        if (request.StartMuted)
        {
            startInfo.Environment[StartMutedVariable] = "1";
        }

        if (request.AudioPackage is { } package)
        {
            startInfo.Environment["SC_AUDIO_PACKAGE"] = package;
        }

        foreach (string key in startInfo.Environment.Keys.Where(key =>
            key.StartsWith("SC_PANEL_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            startInfo.Environment.Remove(key);
        }

        if (hideMirrorToolsOnLaunch?.Invoke() == true)
        {
            startInfo.Environment["SC_PANEL_START_HIDDEN"] = "1";
        }

        if (panelLabels is not null)
        {
            foreach (var (key, value) in panelLabels())
            {
                if (key.Length is > 0 and <= 32 && key.All(char.IsAsciiLetterOrDigit) &&
                    value.Length is > 0 and <= 60 && !value.Any(char.IsControl))
                {
                    startInfo.Environment["SC_PANEL_" + key] = value;
                }
            }
        }

        if (enableOpenScreenMdnsCompatibility)
        {
            startInfo.Environment["ADB_MDNS_OPENSCREEN"] = "1";
        }

        return startInfo;
    }

    internal static long ParseLinuxStartTime(string stat)
    {
        // Field 2 (comm) may contain spaces and parentheses. The remaining fields start at 3.
        const int startTimeIndex = 22 - 3;
        int endOfName = stat.LastIndexOf(')');
        string[] fields = stat[(endOfName + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (endOfName < 0 || fields.Length <= startTimeIndex ||
            !long.TryParse(fields[startTimeIndex], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) ||
            ticks <= 0)
        {
            throw new InvalidDataException("Unable to read the Linux parent process start time.");
        }

        return ticks;
    }

    /// <summary>Refuses relative or missing runtime paths.</summary>
    private static string RequireFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("An absolute runtime path is required.", nameof(path));
        }

        string fullPath = Path.GetFullPath(path);

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("A required native runtime component is missing.", fullPath);
        }

        return fullPath;
    }
}
