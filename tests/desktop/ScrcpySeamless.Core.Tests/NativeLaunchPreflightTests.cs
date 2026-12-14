using System.Text.Json;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Core.Options;
using Xunit;

namespace ScrcpySeamless.Core.Tests;

/// <summary>Guards the committed launch boundary without a device or native process.</summary>
public sealed class NativeLaunchPreflightTests
{
    /// <summary>Starting with silent playback still allows live unmute in that same session.</summary>
    [Fact]
    public void StartMutedIsPerInvocationAndKeepsTheAudioPipeline()
    {
        DeviceProfile profile = Profile();
        ConfigurationV2 configuration = Configuration(profile);
        AdbDevice device = new("SYNTHETIC_USB", AdbDeviceState.Device, null);
        NativeLaunchPreparation muted = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
            device, SessionId.New(), startMuted: true);
        NativeLaunchPreparation standard = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
            device, SessionId.New());

        Assert.True(muted.Request!.StartMuted);
        Assert.False(muted.Request.Mirroring.Options.ContainsKey("no-audio"));
        Assert.False(standard.Request!.StartMuted);
    }

    /// <summary>An explicit observed USB selector produces a detached request with raw native option spelling.</summary>
    [Fact]
    public void CommittedUsbSelectionKeepsRawOptionsAndRevision()
    {
        DeviceProfile profile = Profile();
        ConfigurationV2 configuration = Configuration(profile,
            new Dictionary<string, JsonElement> { ["max-size"] = JsonSerializer.SerializeToElement("0x400") });

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev-one", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Equal("rev-one", result.Request!.ConfigurationRevision);
        Assert.Equal("SYNTHETIC_USB", result.Request.SelectedAdbSerial);
        Assert.Equal("0x400", result.Request.Mirroring.Options["max-size"].GetString());
        configuration.Mirroring.Options.Clear();
        Assert.Single(result.Request.Mirroring.Options);
    }

    /// <summary>No implicit first-device choice or unsaved profile can authorize native launch.</summary>
    [Fact]
    public void RequiresExplicitCommittedMatchingSelection()
    {
        DeviceProfile profile = Profile();
        ConfigurationV2 configuration = Configuration(profile);
        SessionId sessionId = SessionId.New();

        Assert.Equal(NativeLaunchFailure.UncommittedConfiguration,
            NativeLaunchPreflight.Prepare(configuration, null, profile.Id,
                new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), sessionId).Failure);
        Assert.Equal(NativeLaunchFailure.DeviceUnavailable,
            NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id, null, sessionId).Failure);
        Assert.Equal(NativeLaunchFailure.DeviceUnavailable,
            NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
                new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Unauthorized, null), sessionId).Failure);
        Assert.Equal(NativeLaunchFailure.TargetDoesNotMatchProfile,
            NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
                new AdbDevice("other:5555", AdbDeviceState.Device, null), sessionId).Failure);
    }

    /// <summary>A network ADB serial is a distinct transport and never becomes a USB identity.</summary>
    [Fact]
    public void NetworkSelectionUsesOnlySavedConnectionEndpoint()
    {
        DeviceProfile profile = Profile();
        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(Configuration(profile), "rev", profile.Id,
            new AdbDevice("127.0.0.1:5555", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Equal(TransportKind.Network, result.Request!.SelectedTransport);
        Assert.Equal("127.0.0.1:5555", result.Request.ReconnectEndpoint!.ToString());
        Assert.Equal("SYNTHETIC_USB", result.Request.Plan.Preferred.UsbSerial!.Value.Value);
    }

    /// <summary>USB recovery uses a saved network target only when fallback is permitted.</summary>
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "127.0.0.1:5555")]
    public void UsbNetworkRecoveryRequiresFallbackPermission(bool allowFallback, string? expectedEndpoint)
    {
        DeviceProfile profile = ProfileWithPolicy(allowFallback);

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(Configuration(profile), "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Equal(expectedEndpoint, result.Request!.ReconnectEndpoint?.ToString());
        Assert.Equal(TransportKind.Usb, result.Request.SelectedTransport);
        Assert.DoesNotContain(OptionSelectionValidator.Evaluate(result.Request.Mirroring).Arguments,
            argument => argument.StartsWith("--time-limit", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(TransportPreference.UsbOnly, AdbTransportKind.Usb, true)]
    [InlineData(TransportPreference.UsbOnly, AdbTransportKind.Network, false)]
    [InlineData(TransportPreference.NetworkOnly, AdbTransportKind.Usb, false)]
    [InlineData(TransportPreference.NetworkOnly, AdbTransportKind.Network, true)]
    [InlineData(TransportPreference.UsbOnly, AdbTransportKind.Unknown, false)]
    [InlineData(TransportPreference.NetworkOnly, AdbTransportKind.Unknown, false)]
    public void StrictModeRequiresAnIdentifiedMatchingTransport(TransportPreference mode, AdbTransportKind observed, bool allowed)
    {
        DeviceProfile profile = ProfileWithPolicy(false, mode);
        bool usb = observed == AdbTransportKind.Usb || observed == AdbTransportKind.Unknown && mode == TransportPreference.UsbOnly;
        AdbDevice device = new(usb ? "SYNTHETIC_USB" : "127.0.0.1:5555", AdbDeviceState.Device, null, observed);
        var result = NativeLaunchPreflight.Prepare(Configuration(profile), "rev", profile.Id, device, SessionId.New());

        if (!allowed)
        {
            Assert.Null(result.Request);
            Assert.Equal(NativeLaunchFailure.TargetDoesNotMatchProfile, result.Failure);
            return;
        }

        Assert.True(result.IsReady);
        Assert.Empty(result.Request!.Plan.FallbackCandidates);
        Assert.Equal(usb ? TransportKind.Usb : TransportKind.Network, result.Request.Plan.Preferred.Kind);
        Assert.Equal(usb ? null : "127.0.0.1:5555", result.Request.ReconnectEndpoint?.ToString());
    }

    [Theory]
    [InlineData(TransportPreference.UsbOnly)]
    [InlineData(TransportPreference.NetworkOnly)]
    public void StrictModeCannotAlsoEnableFallback(TransportPreference mode)
    {
        Assert.NotEmpty(ProfileWithPolicy(true, mode).Validate("profile"));
    }

    /// <summary>Network retry remains available when cross-transport fallback is disabled.</summary>
    [Fact]
    public void SelectedNetworkCanRetryItsEndpointWithoutCrossTransportFallback()
    {
        DeviceProfile profile = ProfileWithPolicy(allowFallback: false);

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(Configuration(profile), "rev", profile.Id,
            new AdbDevice("127.0.0.1:5555", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Equal(TransportKind.Network, result.Request!.SelectedTransport);
        Assert.Equal("127.0.0.1:5555", result.Request.ReconnectEndpoint!.ToString());
    }

    /// <summary>An explicit USB choice may use permitted network fallback despite a network preference.</summary>
    [Fact]
    public void SelectedUsbCanFallbackWhenNetworkIsPreferred()
    {
        DeviceProfile profile = ProfileWithPolicy(allowFallback: true,
            preferredTransport: TransportPreference.Network);

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(Configuration(profile), "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Equal(TransportKind.Usb, result.Request!.SelectedTransport);
        Assert.Equal("127.0.0.1:5555", result.Request.ReconnectEndpoint!.ToString());
    }

    /// <summary>Disabling reconnect leaves a saved address unused even with fallback permission.</summary>
    [Fact]
    public void ReconnectDisabledDoesNotEmitSavedEndpoint()
    {
        DeviceProfile profile = ProfileWithPolicy(allowFallback: true);

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(
            Configuration(profile, reconnect: false), "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Null(result.Request!.ReconnectEndpoint);
    }

    /// <summary>USB launch does not invent a network address from absent saved connection data.</summary>
    [Fact]
    public void UsbWithoutConnectionEndpointHasNoLegacyRecoveryTarget()
    {
        DeviceProfile profile = new()
        {
            Id = ProfileId.New(),
            UsbIdentity = new UsbSerial("SYNTHETIC_USB"),
        };

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(Configuration(profile), "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Null(result.Request!.ReconnectEndpoint);
    }

    /// <summary>An unused saved endpoint does not make USB recording incompatible with disabled fallback.</summary>
    [Fact]
    public void DisabledFallbackDoesNotRejectUsbRecordingForUnusedEndpoint()
    {
        DeviceProfile profile = ProfileWithPolicy(allowFallback: false);
        ConfigurationV2 configuration = Configuration(profile,
            new Dictionary<string, JsonElement> { ["record"] = JsonSerializer.SerializeToElement("synthetic.mp4") });

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Null(result.Request!.ReconnectEndpoint);
    }

    /// <summary>Unknown and app-managed options are preserved in storage but blocked for execution.</summary>
    [Theory]
    [InlineData("future-option", "value")]
    [InlineData("serial", "other-device")]
    public void UnsafeStoredOptionCannotReachNative(string optionId, string value)
    {
        DeviceProfile profile = Profile();
        ConfigurationV2 configuration = Configuration(profile,
            new Dictionary<string, JsonElement> { [optionId] = JsonSerializer.SerializeToElement(value) });

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.Equal(NativeLaunchFailure.UnsupportedOption, result.Failure);
        Assert.Null(result.Request);
        Assert.Single(result.OptionDiagnostics);
    }

    /// <summary>Generation recording keeps the committed base name and explicit recovery target.</summary>
    [Fact]
    public void PlannedRecoverySupportsRecordingWithoutChangingCommittedFilename()
    {
        DeviceProfile profile = Profile();
        ConfigurationV2 configuration = Configuration(profile,
            new Dictionary<string, JsonElement> { ["record"] = JsonSerializer.SerializeToElement("synthetic.mp4") });

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Equal(profile.ConnectionEndpoint, result.Request!.ReconnectEndpoint);
        Assert.Equal("synthetic.mp4", result.Request.Mirroring.Options["record"].GetString());
        Assert.Equal("synthetic.mp4", configuration.Mirroring.Options["record"].GetString());
    }

    // Numeric-zero compatibility coverage exercises the production launch boundary.
    /// <summary>Every supported zero spelling keeps recovery, raw arguments and the detached snapshot.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("00")]
    [InlineData("0x0")]
    [InlineData("0X0")]
    [InlineData("+0")]
    [InlineData("-0")]
    public void NumericZeroTimeLimitPreservesRecoveryAndRawSnapshot(string token)
    {
        foreach (TransportKind selectedTransport in new[] { TransportKind.Usb, TransportKind.Network })
        {
            DeviceProfile profile = ProfileWithPolicy(allowFallback: selectedTransport == TransportKind.Usb);
            ConfigurationV2 configuration = Configuration(profile,
                new Dictionary<string, JsonElement> { ["time-limit"] = JsonSerializer.SerializeToElement(token) });
            string selectedSerial = selectedTransport == TransportKind.Usb
                ? profile.UsbIdentity!.Value.Value
                : profile.ConnectionEndpoint!.ToString();
            SessionId sessionId = SessionId.New();

            NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev-zero", profile.Id,
                new AdbDevice(selectedSerial, AdbDeviceState.Device, null), sessionId);

            Assert.True(result.IsReady, $"{selectedTransport}: {result.Failure}");
            NativeStartRequest request = result.Request!;
            Assert.Equal(selectedTransport, request.SelectedTransport);
            Assert.Equal(selectedSerial, request.SelectedAdbSerial);
            Assert.Equal(profile.ConnectionEndpoint, request.ReconnectEndpoint);
            Assert.True(request.Mirroring.Reconnect);
            Assert.Equal(sessionId, request.SessionId);
            Assert.Equal(profile.Id, request.ProfileId);
            Assert.Equal("rev-zero", request.ConfigurationRevision);
            Assert.Equal(token, configuration.Mirroring.Options["time-limit"].GetString());
            Assert.Equal(token, request.Mirroring.Options["time-limit"].GetString());
            Assert.Contains($"--time-limit={token}", OptionSelectionValidator.Evaluate(request.Mirroring).Arguments);
            configuration.Mirroring.Options.Clear();
            request.Mirroring.Options.Clear();
            Assert.Equal(token, request.Mirroring.Options["time-limit"].GetString());
            Assert.Equal(profile.ConnectionEndpoint, request.ReconnectEndpoint);
        }
    }

    /// <summary>The native invocation deadline is compatible with fallback and selected-network retry.</summary>
    [Theory]
    [InlineData("1")]
    [InlineData("010")]
    [InlineData("0x10")]
    public void PositiveTimeLimitPreservesPlannedRecovery(string token)
    {
        foreach (TransportKind selectedTransport in new[] { TransportKind.Usb, TransportKind.Network })
        {
            DeviceProfile profile = ProfileWithPolicy(allowFallback: selectedTransport == TransportKind.Usb);
            ConfigurationV2 configuration = Configuration(profile,
                new Dictionary<string, JsonElement> { ["time-limit"] = JsonSerializer.SerializeToElement(token) });
            string selectedSerial = selectedTransport == TransportKind.Usb
                ? profile.UsbIdentity!.Value.Value
                : profile.ConnectionEndpoint!.ToString();

            NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
                new AdbDevice(selectedSerial, AdbDeviceState.Device, null), SessionId.New());

            Assert.True(result.IsReady);
            Assert.Equal(selectedTransport, result.Request!.SelectedTransport);
            Assert.Equal(profile.ConnectionEndpoint, result.Request.ReconnectEndpoint);
            Assert.Equal(token, result.Request.Mirroring.Options["time-limit"].GetString());
            Assert.Contains($"--time-limit={token}", OptionSelectionValidator.Evaluate(result.Request.Mirroring).Arguments);
            Assert.Empty(result.OptionDiagnostics);
            Assert.Equal(token, configuration.Mirroring.Options["time-limit"].GetString());
        }
    }

    /// <summary>Unused saved endpoints do not restrict otherwise valid deadlines on USB.</summary>
    [Theory]
    [InlineData("1")]
    [InlineData("010")]
    [InlineData("0x10")]
    public void PositiveTimeLimitRemainsUsableWithoutPlannedRecovery(string token)
    {
        foreach (bool reconnect in new[] { false, true })
        {
            DeviceProfile profile = ProfileWithPolicy(allowFallback: !reconnect);
            ConfigurationV2 configuration = Configuration(profile,
                new Dictionary<string, JsonElement> { ["time-limit"] = JsonSerializer.SerializeToElement(token) },
                reconnect: reconnect);

            NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
                new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

            Assert.True(result.IsReady);
            Assert.Equal(TransportKind.Usb, result.Request!.SelectedTransport);
            Assert.NotNull(profile.ConnectionEndpoint);
            Assert.Null(result.Request.ReconnectEndpoint);
            Assert.Equal(token, result.Request.Mirroring.Options["time-limit"].GetString());
            Assert.Contains($"--time-limit={token}", OptionSelectionValidator.Evaluate(result.Request.Mirroring).Arguments);
        }
    }

    /// <summary>Invalid deadlines fail existing option validation even when recovery is disabled.</summary>
    [Theory]
    [InlineData("", OptionDiagnosticCode.MissingArgument)]
    [InlineData("08", OptionDiagnosticCode.InvalidValue)]
    [InlineData("0x", OptionDiagnosticCode.InvalidValue)]
    [InlineData("0.0", OptionDiagnosticCode.InvalidValue)]
    [InlineData("-1", OptionDiagnosticCode.InvalidValue)]
    [InlineData("2147483648", OptionDiagnosticCode.InvalidValue)]
    [InlineData(" 0", OptionDiagnosticCode.InvalidValue)]
    [InlineData("0 ", OptionDiagnosticCode.InvalidValue)]
    [InlineData("+", OptionDiagnosticCode.InvalidValue)]
    public void InvalidTimeLimitCannotBecomeAnAbsentDeadline(string token, OptionDiagnosticCode expectedCode)
    {
        foreach (bool reconnect in new[] { false, true })
        {
            DeviceProfile profile = Profile();
            ConfigurationV2 configuration = Configuration(profile,
                new Dictionary<string, JsonElement> { ["time-limit"] = JsonSerializer.SerializeToElement(token) },
                reconnect: reconnect);

            NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
                new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

            Assert.Equal(NativeLaunchFailure.UnsupportedOption, result.Failure);
            Assert.Null(result.Request);
            Assert.Contains(result.OptionDiagnostics, diagnostic =>
                diagnostic.OptionId == "time-limit" && diagnostic.Code == expectedCode);
            Assert.Equal(token, configuration.Mirroring.Options["time-limit"].GetString());
        }
    }

    /// <summary>A JSON number is not a valid stored native argument, including numeric zero.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NumericJsonTimeLimitRetainsTypedValidationFailure(bool reconnect)
    {
        DeviceProfile profile = Profile();
        ConfigurationV2 configuration = Configuration(profile,
            new Dictionary<string, JsonElement> { ["time-limit"] = JsonSerializer.SerializeToElement(0) },
            reconnect: reconnect);

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.Equal(NativeLaunchFailure.UnsupportedOption, result.Failure);
        Assert.Null(result.Request);
        Assert.Contains(result.OptionDiagnostics, diagnostic =>
            diagnostic.OptionId == "time-limit" && diagnostic.Code == OptionDiagnosticCode.InvalidValueType);
    }

    /// <summary>Zero and newly supported generation options preserve their raw snapshot in either order.</summary>
    [Theory]
    [InlineData("record", true)]
    [InlineData("record", false)]
    [InlineData("no-window", true)]
    [InlineData("no-window", false)]
    public void ZeroTimeLimitComposesWithSupportedRecoveryOptions(string incompatibleOption, bool zeroFirst)
    {
        DeviceProfile profile = Profile();
        JsonElement zero = JsonSerializer.SerializeToElement("0");
        JsonElement incompatibleValue = incompatibleOption == "record"
            ? JsonSerializer.SerializeToElement("synthetic.mp4")
            : JsonSerializer.SerializeToElement(true);
        Dictionary<string, JsonElement> options = zeroFirst
            ? new() { ["time-limit"] = zero, [incompatibleOption] = incompatibleValue }
            : new() { [incompatibleOption] = incompatibleValue, ["time-limit"] = zero };
        ConfigurationV2 configuration = Configuration(profile, options);

        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.True(result.IsReady);
        Assert.Equal(profile.ConnectionEndpoint, result.Request!.ReconnectEndpoint);
        Assert.Empty(result.OptionDiagnostics);
        Assert.Equal("0", configuration.Mirroring.Options["time-limit"].GetString());
        Assert.Equal(incompatibleValue.GetRawText(), configuration.Mirroring.Options[incompatibleOption].GetRawText());
    }

    /// <summary>Headless and suppressed presentation still use the committed transport plan.</summary>
    [Theory]
    [InlineData("no-window")]
    [InlineData("no-playback")]
    [InlineData("no-video")]
    [InlineData("no-video-playback")]
    public void HeadlessRecoveryKeepsOptionsAndSelectedRoute(string optionId)
    {
        foreach (TransportKind transport in new[] { TransportKind.Usb, TransportKind.Network })
        {
            DeviceProfile profile = ProfileWithPolicy(allowFallback: transport == TransportKind.Usb);
            ConfigurationV2 configuration = Configuration(profile,
                new Dictionary<string, JsonElement> { [optionId] = JsonSerializer.SerializeToElement(true) });
            string serial = transport == TransportKind.Usb
                ? profile.UsbIdentity!.Value.Value : profile.ConnectionEndpoint!.ToString();
            SessionId session = SessionId.New();
            NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "headless-rev", profile.Id,
                new AdbDevice(serial, AdbDeviceState.Device, null), session);

            Assert.True(result.IsReady);
            Assert.Equal(session, result.Request!.SessionId);
            Assert.Equal(profile.Id, result.Request.ProfileId);
            Assert.Equal("headless-rev", result.Request.ConfigurationRevision);
            Assert.Equal(serial, result.Request.SelectedAdbSerial);
            Assert.Equal(transport, result.Request.SelectedTransport);
            Assert.Equal(profile.ConnectionEndpoint, result.Request.ReconnectEndpoint);
            Assert.True(result.Request.Mirroring.Options[optionId].GetBoolean());
            Assert.Contains($"--{optionId}", OptionSelectionValidator.Evaluate(result.Request.Mirroring).Arguments);
        }
    }

    /// <summary>Enabling supported modes does not admit USB-only AOA recovery, regardless of zero ordering.</summary>
    [Theory]
    [InlineData("keyboard", true)]
    [InlineData("keyboard", false)]
    [InlineData("mouse", true)]
    [InlineData("mouse", false)]
    [InlineData("gamepad", true)]
    [InlineData("gamepad", false)]
    public void ZeroTimeLimitDoesNotMaskAoaRecoveryRestriction(string optionId, bool zeroFirst)
    {
        DeviceProfile profile = Profile();
        JsonElement zero = JsonSerializer.SerializeToElement("0");
        JsonElement aoa = JsonSerializer.SerializeToElement("aoa");
        Dictionary<string, JsonElement> options = zeroFirst
            ? new() { ["time-limit"] = zero, [optionId] = aoa }
            : new() { [optionId] = aoa, ["time-limit"] = zero };
        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(Configuration(profile, options), "rev",
            profile.Id, new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.Equal(NativeLaunchFailure.UnsupportedReconnectCombination, result.Failure);
        Assert.Null(result.Request);
        Assert.Empty(result.OptionDiagnostics);
    }

    /// <summary>The current portable build still rejects OTG through canonical option metadata.</summary>
    [Fact]
    public void OtgRemainsUnsupportedWithZeroDeadline()
    {
        DeviceProfile profile = Profile();
        ConfigurationV2 configuration = Configuration(profile, new Dictionary<string, JsonElement>
        {
            ["time-limit"] = JsonSerializer.SerializeToElement("0"),
            ["otg"] = JsonSerializer.SerializeToElement(true),
        });
        NativeLaunchPreparation result = NativeLaunchPreflight.Prepare(configuration, "rev", profile.Id,
            new AdbDevice("SYNTHETIC_USB", AdbDeviceState.Device, null), SessionId.New());

        Assert.Equal(NativeLaunchFailure.UnsupportedOption, result.Failure);
        Assert.Null(result.Request);
        Assert.Contains(result.OptionDiagnostics, diagnostic => diagnostic.OptionId == "otg" &&
            diagnostic.Code == OptionDiagnosticCode.NotEditable);
    }

    /// <summary>Builds a synthetic saved identity with independent USB and network selectors.</summary>
    private static DeviceProfile Profile() => new()
    {
        Id = ProfileId.New(),
        UsbIdentity = new UsbSerial("SYNTHETIC_USB"),
        ConnectionEndpoint = NetworkEndpoint.Parse("127.0.0.1:5555"),
    };

    /// <summary>Builds a saved USB/network profile with explicit fallback permission.</summary>
    private static DeviceProfile ProfileWithPolicy(bool allowFallback,
        TransportPreference preferredTransport = TransportPreference.Usb) => new()
    {
        Id = ProfileId.New(),
        UsbIdentity = new UsbSerial("SYNTHETIC_USB"),
        ConnectionEndpoint = NetworkEndpoint.Parse("127.0.0.1:5555"),
        Connection = new ConnectionPreferences
        {
            PreferredTransport = preferredTransport,
            AllowFallback = allowFallback,
        },
    };

    /// <summary>Creates one detached, valid v2 snapshot for execution preflight.</summary>
    private static ConfigurationV2 Configuration(DeviceProfile profile,
        Dictionary<string, JsonElement>? options = null, bool reconnect = true)
        => new()
        {
            Profiles = [profile],
            Mirroring = new MirroringPreferences { Reconnect = reconnect, Options = options ?? [] },
        };
}
