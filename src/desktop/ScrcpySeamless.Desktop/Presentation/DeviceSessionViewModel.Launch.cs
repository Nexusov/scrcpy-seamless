using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Infrastructure.Runtime;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DeviceSessionViewModel
{
    private sealed record LaunchTarget(INativeHost Host, SavedProfileChoice Profile, AdbDevice Device,
        NetworkEndpoint? Endpoint, string? Revision, LaunchChoice? Choice);

    private sealed record LaunchReadiness<T>(string GuidanceKey, T? Target = null, string? Detail = null)
        where T : class
    {
        public string Message(PresentationText text) => Detail ?? text.Get(GuidanceKey);
    }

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

        return new("doctor.authorized", new(host, profile, device, devices.SelectedConnectionEndpoint, configuration.Revision, devices.LaunchTools?.Selection));
    }

    private LaunchReadiness<NativeStartRequest> PrepareLaunch(LaunchTarget target, ConfigurationV2? snapshot)
    {
        if (snapshot is null)
        {
            return new("doctor.reload");
        }

        var profileId = target.Profile.Id;

        if (target.Endpoint is not null &&
            snapshot.Profiles.SingleOrDefault(profile => profile.Id == profileId)?.ConnectionEndpoint != target.Endpoint)
        {
            return new("doctor.endpoint", Detail:
                "The selected Wi-Fi address differs from the saved profile. Check the address in Profiles.");
        }

        snapshot = target.Choice?.Apply(snapshot) ?? snapshot;
        var preparation = NativeLaunchPreflight.Prepare(snapshot, target.Revision, profileId, target.Device, SessionId.New());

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

        return new(request.Plan.FallbackCandidates.Count == 0 ? "doctor.single" : "doctor.matched", request);
    }
}
