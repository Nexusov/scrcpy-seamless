using ScrcpySeamless.Core.Application.NativeHost;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DeviceSessionViewModel
{
    private Task? playbackCommandTask;

    internal bool PlaybackChangeFailed { get; private set; }

    internal bool CanChangePlayback
    {
        get
        {
            lock (gate)
            {
                return CanStopLocked && playbackCommandTask is null && ActiveLaunch?.HasPlayback == true &&
                    session is INativePlaybackAudio { SupportsPlaybackMute: true } && !session.Completion.IsCompleted;
            }
        }
    }

    internal Task SetPlaybackSoundAsync(bool enabled)
    {
        Task command;
        lock (gate)
        {
            if (!CanChangePlayback || session is not INativePlaybackAudio target || ActiveLaunch?.Sound == enabled)
            {
                return Task.CompletedTask;
            }

            PlaybackChangeFailed = false;
            command = playbackCommandTask = ApplyPlaybackSoundAsync(target, sessionGeneration, enabled);
        }

        RefreshPlayback();
        return command;
    }

    private async Task ApplyPlaybackSoundAsync(INativePlaybackAudio target, long generation, bool enabled)
    {
        // Register the operation for teardown before sending even a synchronously completed command.
        await Task.Yield();
        bool applied;
        try
        {
            applied = await target.SetPlaybackMutedAsync(!enabled, CancellationToken.None);
        }
        catch (Exception)
        {
            applied = false;
        }

        lock (gate)
        {
            playbackCommandTask = null;

            if (!ReferenceEquals(session, target) || generation != sessionGeneration || !CanStopLocked ||
                session.Completion.IsCompleted || ActiveLaunch is not { } launch)
            {
                return;
            }

            PlaybackChangeFailed = !applied;

            if (applied)
            {
                ActiveLaunch = launch with { Sound = enabled };
            }
        }

        RefreshPlayback();
    }

    private void RefreshPlayback()
    {
        if (ReferenceEquals(devices.SessionActions, this))
        {
            devices.LaunchTools?.RefreshSummary();
        }
    }
}
