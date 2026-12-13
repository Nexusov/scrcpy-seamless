using System.Text.Json;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Application.Connection;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Core.Configuration;
using Xunit;

namespace ScrcpySeamless.Core.Tests;

/// <summary>Protects the typed native host contract without starting a process.</summary>
public sealed class NativeHostContractTests
{
    [Fact]
    public void TerminalFailureMustMatchTheOwnedSessionAndEntireCompletion()
    {
        SessionId owner = SessionId.New();
        NativeExit exit = new(owner, NativeTerminationReason.NativeFailure);
        NativeStopException failed = new(NativeStopFailure.TerminalFailure, exit);

        Assert.True(failed.MatchesTerminalFailure(owner, new NativeExit(owner, NativeTerminationReason.NativeFailure)));
        Assert.False(failed.MatchesTerminalFailure(SessionId.New(), exit));
        Assert.False(failed.MatchesTerminalFailure(owner,
            new NativeExit(owner, NativeTerminationReason.NativeFailure, CoreErrorCode.ConnectionFailed)));
        Assert.False(new NativeStopException(NativeStopFailure.Escalated, exit).MatchesTerminalFailure(owner, exit));
        NativeExit closed = new(owner, NativeTerminationReason.WindowClosed);
        Assert.False(new NativeStopException(NativeStopFailure.TerminalFailure, closed)
            .MatchesTerminalFailure(owner, closed));
    }

    /// <summary>Launch input remains stable after caller preferences change or JSON is disposed.</summary>
    [Fact]
    public void StartRequestCapturesMirroringOptions()
    {
        DeviceProfile profile = new()
        {
            Id = ProfileId.New(),
            UsbIdentity = new UsbSerial("SERIAL_SYNTHETIC"),
        };

        Assert.True(ConnectionPlan.TryCreate(profile, ConnectionPolicy.Default, out ConnectionPlan? plan, out _));
        Assert.NotNull(plan);

        NativeStartRequest request;

        using (JsonDocument document = JsonDocument.Parse("\"synthetic\""))
        {
            MirroringPreferences preferences = new()
            {
                Reconnect = true,
                Options = new Dictionary<string, JsonElement> { ["video-codec"] = document.RootElement },
            };
            request = new NativeStartRequest(SessionId.New(), plan, preferences,
                "SERIAL_SYNTHETIC", TransportKind.Usb, null, "synthetic-revision");
            preferences.Options.Clear();
        }

        Assert.Equal(profile.Id, request.ProfileId);
        Assert.Equal("SERIAL_SYNTHETIC", request.SelectedAdbSerial);
        Assert.Equal(TransportKind.Usb, request.SelectedTransport);
        Assert.Equal("synthetic-revision", request.ConfigurationRevision);
        Assert.Equal("synthetic", request.Mirroring.Options["video-codec"].GetString());

        request.Mirroring.Options.Clear();
        Assert.Single(request.Mirroring.Options);
    }

    /// <summary>Default struct identity cannot authorize a native launch.</summary>
    [Fact]
    public void StartRequestRequiresSessionIdentity()
    {
        DeviceProfile profile = new()
        {
            Id = ProfileId.New(),
            UsbIdentity = new UsbSerial("SERIAL_SYNTHETIC"),
        };

        Assert.True(ConnectionPlan.TryCreate(profile, ConnectionPolicy.Default, out ConnectionPlan? plan, out _));
        Assert.NotNull(plan);

        Assert.Throws<ArgumentException>(() => new NativeStartRequest(default, plan, new MirroringPreferences(),
            "SERIAL_SYNTHETIC", TransportKind.Usb, null, null));
        Assert.Throws<ArgumentException>(() => new NativeStartRequest(SessionId.New(), plan,
            new MirroringPreferences(), "\n", TransportKind.Usb, null, null));
    }
}
