using System.Diagnostics;
using System.Text.Json;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Application.Connection;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Infrastructure.NativeHost;
using ScrcpySeamless.Infrastructure.Tests.Configuration;
using Xunit;

namespace ScrcpySeamless.Infrastructure.Tests.NativeHost;

/// <summary>Verifies launch identity and ownership without ADB or a device.</summary>
public sealed class MachineNativeCompositionMetadataTests
{
    /// <summary>A Desktop-composed machine child receives its actual owning process identity.</summary>
    [Fact]
    public void LaunchMetadataUsesCurrentOwnerAndNoLegacyStopChannel()
    {
        string directory = Path.Combine(Path.GetTempPath(), "scrcpy machine metadata " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string nativePath = WriteInertFile(directory, OperatingSystem.IsLinux() ? "scrcpy" : "scrcpy.exe");
            string serverPath = WriteInertFile(directory, "scrcpy-server");
            string adbPath = WriteInertFile(directory, OperatingSystem.IsLinux() ? "adb" : "adb.exe");
            MachineNativeHost host = new(nativePath, serverPath, adbPath);
            NativeStartRequest request = CreateRequest();

            ProcessStartInfo startInfo = host.CreateStartInfo(request);
            using Process owner = Process.GetCurrentProcess();
            Assert.Equal(nativePath, startInfo.FileName);
            Assert.Equal(directory, startInfo.WorkingDirectory);
            string parentCreated = Assert.Single(startInfo.ArgumentList, argument =>
                argument.StartsWith("--seamless-parent-created=", StringComparison.Ordinal));

            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(directory, startInfo.Environment["SCRCPY_ICON_DIR"]);
                Assert.Matches("^--seamless-parent-created=[1-9][0-9]*$", parentCreated);
            }
            else
            {
                Assert.Equal($"--seamless-parent-created={owner.StartTime.ToUniversalTime().ToFileTimeUtc()}", parentCreated);
            }

            Assert.Equal(adbPath, startInfo.Environment["ADB"]);
            Assert.Equal(serverPath, startInfo.Environment["SCRCPY_SERVER_PATH"]);
            Assert.Equal($"--seamless-parent-pid={owner.Id}",
                Assert.Single(startInfo.ArgumentList, argument =>
                    argument.StartsWith("--seamless-parent-pid=", StringComparison.Ordinal)));
            Assert.Contains($"--seamless-session-id={request.SessionId.Value:D}", startInfo.ArgumentList);
            Assert.Contains("--seamless-machine", startInfo.ArgumentList);
            string planArgument = Assert.Single(startInfo.ArgumentList, argument =>
                argument.StartsWith("--seamless-connection-plan=", StringComparison.Ordinal));
            using JsonDocument launchPlan = JsonDocument.Parse(planArgument.Split('=', 2)[1]);
            Assert.Equal("SYNTHETIC_USB", launchPlan.RootElement.GetProperty("candidates")[0].GetProperty("serial").GetString());
            Assert.True(startInfo.RedirectStandardInput && startInfo.RedirectStandardOutput &&
                startInfo.RedirectStandardError);
            Assert.False(startInfo.Environment.ContainsKey("SCRCPY_STOP_EVENT"));
            Assert.False(startInfo.Environment.ContainsKey("SCRCPY_RECONNECT_SERIAL"));
            Assert.False(startInfo.Environment.ContainsKey("ANDROID_SERIAL"));
            Assert.False(startInfo.Environment.ContainsKey("SCRCPY_SEAMLESS_START_MUTED"));
            NativeStartRequest muted = CreateRequest(startMuted: true);
            Assert.Equal("1", host.CreateStartInfo(muted).Environment["SCRCPY_SEAMLESS_START_MUTED"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LinuxParentCreationTicksFollowTheEntireProcessName()
    {
        const string stat = "15 (scrcpy ) (host) S 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 4294967297 23";
        Assert.Equal(4294967297, MachineNativeHost.ParseLinuxStartTime(stat));
    }

    [Theory]
    [InlineData("15 (name) S 4")]
    [InlineData("15 (name) S 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 0 23")]
    [InlineData("15 (name) S 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 invalid 23")]
    public void MalformedLinuxParentTokenPreventsLaunch(string stat)
    {
        Assert.Throws<InvalidDataException>(() => MachineNativeHost.ParseLinuxStartTime(stat));
    }

    [Fact]
    public async Task LinuxMachineHostNegotiatesAndStopsNativeChild()
    {
        string? child = Environment.GetEnvironmentVariable("SCRCPY_TEST_MACHINE_CHILD");
        Assert.SkipUnless(OperatingSystem.IsLinux() && child is not null,
            "Set SCRCPY_TEST_MACHINE_CHILD to the Linux test_machine_child executable.");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TemporaryDirectory directory = new();
        string serverPath = WriteInertFile(directory.Path, "scrcpy-server");
        string adbPath = WriteInertFile(directory.Path, "adb");
        MachineNativeHost host = new(child, serverPath, adbPath);
        NativeStartRequest request = CreateRequest(startMuted: true);

        await using INativeSession session = await host.StartAsync(request, token);
        INativeInteractiveSession interactive = Assert.IsAssignableFrom<INativeInteractiveSession>(session);
        INativePlaybackAudio audio = Assert.IsAssignableFrom<INativePlaybackAudio>(session);
        Assert.Equal(NativeFocusOutcome.NoWindow, await interactive.FocusWindowAsync(token));
        Assert.True(audio.SupportsPlaybackMute);
        Assert.True(await audio.SetPlaybackMutedAsync(false, token));
        await session.StopAsync(NativeTerminationReason.UserStop, token);
        NativeExit exit = await session.Completion.WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.Equal(request.SessionId, exit.SessionId);
        Assert.Equal(NativeTerminationReason.UserStop, exit.Reason);
        Assert.True(Assert.IsAssignableFrom<INativeExitEvidence>(session).ExactChildExitObserved);
        List<NativeLifecycleObservation> observations = [];

        await foreach (NativeLifecycleObservation observation in interactive.ObserveLifecycleAsync(token))
        {
            observations.Add(observation);
        }

        Assert.All(observations, item => Assert.Equal(request.SessionId, item.SessionId));
        Assert.Collection(observations,
            ready => Assert.Equal(NativeLifecycleEventType.NativeReady, ready.EventType),
            stopped => Assert.Equal(NativeLifecycleEventType.SessionStopped, stopped.EventType));
    }

    private static NativeStartRequest CreateRequest(bool startMuted = false)
    {
        DeviceProfile profile = new()
        {
            Id = ProfileId.New(),
            UsbIdentity = new UsbSerial("SYNTHETIC_USB"),
        };
        Assert.True(ConnectionPlan.TryCreate(profile, ConnectionPolicy.Default,
            out ConnectionPlan? plan, out _));
        return new(SessionId.New(), plan!, new MirroringPreferences(),
            "SYNTHETIC_USB", TransportKind.Usb, null, "synthetic-revision", startMuted: startMuted);
    }

    /// <summary>Creates one non-executable placeholder for path-only launch metadata.</summary>
    private static string WriteInertFile(string directory, string fileName)
    {
        string path = Path.Combine(directory, fileName);
        File.WriteAllText(path, "inert");
        return path;
    }
}
