using System.Reflection;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Infrastructure.Runtime;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DeviceSessionViewModel
{
    private sealed record LaunchTarget(INativeHost Host, SavedProfileChoice Profile, AdbDevice Device,
        NetworkEndpoint? Endpoint, bool Manual, long ScanRevision, string? Revision, LaunchChoice? Choice);

    private sealed record LaunchReadiness<T>(string GuidanceKey, T? Target = null, string? Detail = null)
        where T : class
    {
        public string Message(PresentationText text) => Detail ?? text.Get(GuidanceKey);
    }

    internal static bool SupportsAppAudio(string? version, string runtimeSha) =>
        runtimeSha.Length == 40 && version?.EndsWith("+" + runtimeSha, StringComparison.OrdinalIgnoreCase) == true;

    private LaunchReadiness<LaunchTarget> CaptureLaunchTarget()
    {
        if (host is null || runtime.Status != RuntimeBundleStatus.Ready)
        {
            return new(RuntimeGuidanceKey, Detail: DescribeUnavailableRuntime());
        }

        if (configuration.RequiresReload || configuration.Status is ConfigurationWorkspaceStatus.Unloaded
            or ConfigurationWorkspaceStatus.Invalid or ConfigurationWorkspaceStatus.Inaccessible)
        {
            return new("doctor.reload");
        }

        if (configuration.IsDirty || profiles.HasUnstagedChanges || configuration.IsBusy)
        {
            return new("doctor.edits");
        }

        if (SelectedLaunchProfile is not { } profile || !ProfileChoices.Contains(profile))
        {
            return new(ProfileChoices.Count == 0 ? "doctor.createProfile" : "doctor.pickProfile");
        }

        if (devices.SelectedObservedDevice is not { State: AdbDeviceState.Device } device)
        {
            return new("doctor.select");
        }

        return new("doctor.authorized", new(host, profile, device, devices.SelectedConnectionEndpoint,
            devices.IsWirelessSetupOpen && devices.IsManualConnection, devices.ScanRevision,
            configuration.Revision, devices.LaunchTools?.Selection));
    }

    private LaunchReadiness<NativeStartRequest> PrepareLaunch(LaunchTarget target, ConfigurationV2? snapshot)
    {
        if (snapshot is null)
        {
            return new("doctor.reload");
        }

        var profileId = target.Profile.Id;
        DeviceProfile? saved = snapshot.Profiles.SingleOrDefault(profile => profile.Id == profileId);

        if (saved is null)
        {
            return new("doctor.invalidProfile");
        }

        var mode = saved.Connection.PreferredTransport;

        if (mode == TransportPreference.UsbOnly && target.Device.TransportKind != AdbTransportKind.Usb)
        {
            return new("doctor.usbOnly");
        }

        if (mode == TransportPreference.NetworkOnly && target.Device.TransportKind != AdbTransportKind.Network)
        {
            return new("doctor.networkOnly");
        }

        CurrentWifiRoute? route = null;
        bool needsWifi = target.Device.TransportKind == AdbTransportKind.Network || snapshot.Mirroring.Reconnect;

        if (needsWifi && !devices.TryResolveWifi(saved, target.Device, out route))
        {
            return new("doctor.mismatch");
        }

        if (mode != TransportPreference.UsbOnly && target.Endpoint is not null && (target.Endpoint != (route?.Endpoint ?? saved.ConnectionEndpoint) ||
            (target.Manual && target.Endpoint != saved.ConnectionEndpoint)))
        {
            return new("doctor.endpoint");
        }

        if (route is not null)
        {
            snapshot = route.ForLaunch(snapshot, saved);
        }
        else if (target.Device.TransportKind == AdbTransportKind.Network &&
            !NetworkEndpoint.TryParse(target.Device.Serial, out _))
        {
            return new("doctor.mismatch");
        }

        if (target.Choice is { AppAudio: true } choice)
        {
            if (choice.Package is null)
            {
                return new("tools.audioConflict");
            }

            // Older native clients ignore the filter and would capture all playback.
            string? version = typeof(DeviceSessionViewModel).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

            if (runtime.Bundle is not { } bundle || !SupportsAppAudio(version, bundle.Manifest.SourceSha))
            {
                return new("devices.runtime.incompatibleMachine");
            }
        }

        snapshot = target.Choice?.Apply(snapshot) ?? snapshot;
        bool startMuted = target.Choice?.StartMuted == true && LaunchSummary.PlaysAudio(snapshot.Mirroring);
        var preparation = NativeLaunchPreflight.Prepare(snapshot, target.Revision, profileId, target.Device, SessionId.New(),
            target.Choice?.AudioPackage, startMuted);

        if (!preparation.IsReady)
        {
            string key = preparation.Failure switch
            {
                NativeLaunchFailure.TargetDoesNotMatchProfile => "doctor.mismatch",
                NativeLaunchFailure.UnsupportedOption => "doctor.options",
                NativeLaunchFailure.UnsupportedReconnectCombination => "doctor.incompatible",
                _ => "doctor.invalidProfile",
            };
            return new(key, Detail: $"{text.Get(key)} ({preparation.Failure})");
        }

        if (ownershipRegistry?.Find(profileId) is not null)
        {
            return new("sessions.profileOwned");
        }

        var request = preparation.Request!;

        if (!snapshot.Mirroring.Reconnect)
        {
            return new("doctor.reconnectOff", request);
        }

        string guidance = mode switch
        {
            TransportPreference.UsbOnly => "profiles.transport.usbHint",
            TransportPreference.NetworkOnly => "profiles.transport.networkHint",
            _ => request.Plan.FallbackCandidates.Count == 0 ? "doctor.single" : "doctor.matched",
        };
        string? hint = route is not null && route.Endpoint != saved.ConnectionEndpoint
            ? $"{text.Get(guidance)} {text.Get("devices.live.selectedWifi")} · {route.Endpoint}" : null;
        return new(guidance, request, hint);
    }
}
