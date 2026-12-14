using System.Windows.Input;
using System.Collections.ObjectModel;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Infrastructure.Configuration;
using ScrcpySeamless.Infrastructure.Runtime;

namespace ScrcpySeamless.Desktop.Presentation;

/// <summary>Owns one explicit native session launched from a committed v2 snapshot.</summary>
public sealed partial class DeviceSessionViewModel : ObservableViewModel
{
    private static readonly TimeSpan LifecycleSettleTimeout = TimeSpan.FromSeconds(5);
    private readonly DevicesViewModel devices;
    private readonly ProfilesViewModel profiles;
    private readonly ConfigurationWorkspaceViewModel configuration;
    private readonly VersionedConfigurationStore store;
    private readonly RuntimeBundleResult runtime;
    private readonly INativeHost? host;
    private readonly Action<Action> dispatch;
    private readonly PresentationText text;
    private readonly object gate = new();
    private INativeSession? session;
    private Task<bool>? sessionCleanupTask;
    private Task? lifecycleTask;
    private Task? exitObservationTask;
    private Task? focusCommandTask;
    private NativeLifecycleProjection? lifecycleProjection;
    private IReadOnlyList<NativeLifecycleObservation> completedLifecycleEvents = [];
    private CancellationTokenSource? lifecycleCancellation;
    private bool lifecycleUiPending;
    private long sessionGeneration;
    private Task? startTask;
    private Task<bool>? stopTask;
    private CancellationTokenSource? startCancellation;
    private bool stopping;
    private bool shuttingDown;
    private string status;
    private SavedProfileChoice? selectedLaunchProfile;
    private int? processId;
    private nint windowHandle;
    private string channelEvidence;
    private string focusStatus;
    private ulong? lastLifecycleSequence;
    private NativeVideoEvidence video;
    private NativeChannelEvidence audio;
    private NativeChannelEvidence control;

    /// <summary>Attaches existing boundaries without contacting a device.</summary>
    public DeviceSessionViewModel(DevicesViewModel devices, ProfilesViewModel profiles,
        ConfigurationWorkspaceViewModel configuration, VersionedConfigurationStore store,
        RuntimeBundleResult runtime, INativeHost? host, Action<Action> dispatch,
        Func<string, Task>? copySessionEvidence = null)
    {
        this.devices = devices;
        this.profiles = profiles;
        this.configuration = configuration;
        this.store = store;
        this.runtime = runtime;
        this.host = host;
        this.dispatch = dispatch;
        evidenceClipboard = copySessionEvidence;
        text = devices.Text;
        text.Track(this);
        HasStatus = runtime.Status != RuntimeBundleStatus.Ready;
        status = runtime.Status == RuntimeBundleStatus.Ready
            ? text.Get("sessions.status.idle")
            : DescribeUnavailableRuntime();
        channelEvidence = text.Get("devices.machine.channelsUnknown");
        focusStatus = string.Empty;
        MirrorCommand = new ActionCommand(() => _ = MirrorAsync());
        StopCommand = new ActionCommand(() => _ = StopAsync());
        FocusCommand = new ActionCommand(StartFocusCommand);
        CopySessionEvidenceCommand = new AsyncActionCommand(async () => { await CopySessionEvidenceAsync(); },
            () => CanCopySessionEvidence && !copyingEvidence,
            _ => EvidenceCopyStatus = text.Get("sessions.message.copyFailed"));
    }

    public ICommand MirrorCommand { get; }
    public DevicesViewModel Connections => devices;
    public ICommand StopCommand { get; }
    public ICommand FocusCommand { get; }
    public string StartLabel => text.Get("sessions.mirror");
    public string StopLabel => text.Get("sessions.stop");
    public string DetailsLabel => text.Get("devices.live.sessionDetails");
    public string EvidenceLabel => text.Get("devices.live.copyEvidence");
    public string ProfileLabel => text.Get("sessions.profile");

    private bool CanStopLocked => !stopping && !shuttingDown && sessionCleanupTask is null &&
        (startTask is not null || session is not null);

    public bool CanStop
    {
        get
        {
            lock (gate)
            {
                return CanStopLocked;
            }
        }
    }

    public bool CanFocus
    {
        get
        {
            lock (gate)
            {
                return CanStopLocked && session is INativeInteractiveSession && !session.Completion.IsCompleted;
            }
        }
    }

    private void RefreshSessionActions()
    {
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanFocus));
        OnPropertyChanged(nameof(HasOwnedSession));
    }

    public string FocusLabel => text.Get("devices.focusMirror");
    public string VideoLabel => text.Get("devices.video");
    public string AudioLabel => text.Get("devices.audio");
    public string ControlLabel => text.Get("devices.control");
    public string NativeHostName => host?.GetType().Name ?? "Unavailable";
    public string HostModeStatus => text.Get(host switch
    {
        { UsesMachineProtocol: true } => "devices.machine.hostMachine",
        null => "devices.machine.hostUnavailable",
        _ => "devices.machine.hostSynthetic",
    });
    public SessionId? CurrentSessionId { get { lock (gate) { return session?.SessionId; } } }
    public IReadOnlyList<NativeLifecycleObservation> RecentLifecycleEvents
    {
        get { lock (gate) { return lifecycleProjection?.RecentObservations ?? completedLifecycleEvents; } }
    }
    public ObservableCollection<SavedProfileChoice> ProfileChoices => profiles.Profiles;
    public string MirrorStepLabel => !ShowProfilePicker && SelectedLaunchProfile is { } profile
        ? profile.Label : devices.IsWirelessSetupOpen ? text.Get("devices.flow.next") : ProfileLabel;
    public SavedProfileChoice? SelectedLaunchProfile
    {
        get => selectedLaunchProfile;
        set => SetProperty(ref selectedLaunchProfile, value);
    }
    public bool HasStatus { get; private set; }
    public bool HasSessionDetails => HasStatus && host is not null;

    public string Status
    {
        get => status;
        private set
        {
            if (SetProperty(ref status, value) && !HasStatus)
            {
                HasStatus = true;
                OnPropertyChanged(nameof(HasStatus));
                OnPropertyChanged(nameof(HasSessionDetails));
            }
        }
    }
    public int? ProcessId { get => processId; private set => SetProperty(ref processId, value); }
    public nint WindowHandle
    {
        get => windowHandle;
        private set
        {
            if (SetProperty(ref windowHandle, value))
            {
                OnPropertyChanged(nameof(HasObservedWindowHandle));
            }
        }
    }
    public bool HasObservedWindowHandle => windowHandle != nint.Zero;
    public string ChannelEvidence { get => channelEvidence; private set => SetProperty(ref channelEvidence, value); }
    public string VideoEvidence => text.Get(video switch
    {
        NativeVideoEvidence.ObservedFrame => "channels.videoObserved",
        NativeVideoEvidence.NotReady => "channels.unavailable",
        _ => "channels.unknown",
    });
    public string AudioEvidence => text.Get(audio == NativeChannelEvidence.NotReady ? "channels.unavailable" : "channels.unknown");
    public string ControlEvidence => text.Get(control == NativeChannelEvidence.NotReady ? "channels.unavailable" : "channels.unknown");

    public IReadOnlyList<StatusMetric> KnownChannels
    {
        get
        {
            if (CurrentSessionId is null)
            {
                return [];
            }

            List<StatusMetric> rows = [];
            if (video != NativeVideoEvidence.Unknown)
            {
                rows.Add(new("session.video", VideoLabel, VideoEvidence));
            }

            if (audio != NativeChannelEvidence.Unknown)
            {
                rows.Add(new("session.audio", AudioLabel, AudioEvidence));
            }

            if (control != NativeChannelEvidence.Unknown)
            {
                rows.Add(new("session.control", ControlLabel, ControlEvidence));
            }

            return rows;
        }
    }

    private void SetChannels(NativeVideoEvidence videoState, NativeChannelEvidence audioState,
        NativeChannelEvidence controlState)
    {
        (video, audio, control) = (videoState, audioState, controlState);
        OnPropertyChanged(nameof(VideoEvidence));
        OnPropertyChanged(nameof(AudioEvidence));
        OnPropertyChanged(nameof(ControlEvidence));
        OnPropertyChanged(nameof(KnownChannels));
    }

    public string FocusStatus { get => focusStatus; private set => SetProperty(ref focusStatus, value); }
    public ulong? LastLifecycleSequence
    {
        get => lastLifecycleSequence;
        private set => SetProperty(ref lastLifecycleSequence, value);
    }
    public bool HasOwnedSession { get { lock (gate) { return session is not null || startTask is not null || reservedSession is not null; } } }
    public bool IsShuttingDown { get { lock (gate) { return shuttingDown; } } }

    /// <summary>Explains a rejected DEV runtime while leaving configuration editing available.</summary>
    internal string RuntimeGuidanceKey => runtime.Status switch
    {
        RuntimeBundleStatus.Ready => "doctor.noRuntime",
        RuntimeBundleStatus.IncompatibleMachineContract => "devices.runtime.incompatibleMachine",
        RuntimeBundleStatus.Missing => "devices.runtime.missing",
        RuntimeBundleStatus.MissingComponent => "devices.runtime.missingComponent",
        RuntimeBundleStatus.HashMismatch => "devices.runtime.hashMismatch",
        _ => "devices.runtime.invalidManifest",
    };

    private string DescribeUnavailableRuntime() =>
        $"{text.Get(RuntimeGuidanceKey)} ({runtime.Status}: {runtime.Component ?? "manifest"}).";

    private bool LaunchOccupied
    {
        get { lock (gate) { return shuttingDown || stopping || HasOwnedSession; } }
    }

    /// <summary>Rejects another launch while an owned launch or child is active.</summary>
    public Task MirrorAsync(CancellationToken cancellationToken = default)
    {
        Task launch;
        lock (gate)
        {
            if (LaunchOccupied)
            {
                Status = text.Get("sessions.message.waitForClose");
                return Task.CompletedTask;
            }

            var selection = CaptureLaunchTarget();

            if (selection.Target is not { } target)
            {
                Status = selection.Message(text);
                return Task.CompletedTask;
            }

            startCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startTask = StartCoreAsync(target, startCancellation.Token);
            launch = startTask;
        }

        RefreshSessionActions();
        return launch;
    }

    /// <summary>Reads the committed revision and validates all execution inputs before starting.</summary>
    private async Task StartCoreAsync(LaunchTarget target, CancellationToken cancellationToken)
    {
        await Task.Yield();
        SessionId? launchReservation = null;

        try
        {
            ConfigurationReadResult committed = await store.ReadAsync(cancellationToken);

            if (CaptureLaunchTarget().Target != target)
            {
                Status = text.Get("sessions.message.selectionChanged");
                return;
            }

            if (committed.Status != ConfigurationReadStatus.Loaded || committed.Configuration is null ||
                committed.Revision != target.Revision)
            {
                Status = text.Get("sessions.message.settingsChanged");
                return;
            }

            var readiness = PrepareLaunch(target, committed.Configuration);

            if (readiness.Target is not { } request)
            {
                Status = readiness.Message(text);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (!ReserveLaunch(request, target.Profile.Label, target.Device.Model))
            {
                Status = text.Get("sessions.profileOwned");
                return;
            }

            launchReservation = request.SessionId;
            Status = text.Get("sessions.status.starting");
            INativeSession started = await target.Host.StartAsync(request, cancellationToken);
            bool mustStop;
            Task<bool>? lateStop = null;
            long generation;

            lock (gate)
            {
                mustStop = shuttingDown || stopping || cancellationToken.IsCancellationRequested;
                session = started;
                generation = ++sessionGeneration;
                // Replace evidence only after a new exact session has actually been acquired.
                InitializeSessionEvidence(started, generation);
                lifecycleProjection = started is INativeInteractiveSession
                    ? new NativeLifecycleProjection(started.SessionId)
                    : null;
                completedLifecycleEvents = [];
                lifecycleCancellation = started is INativeInteractiveSession
                    ? new CancellationTokenSource()
                    : null;
                lifecycleUiPending = false;

            }

            ProcessId = (started as INativeHandshakeEvidence)?.ProcessId;
            WindowHandle = nint.Zero;
            ChannelEvidence = text.Get("devices.machine.channelsUnknown");
            SetChannels(NativeVideoEvidence.Unknown, NativeChannelEvidence.Unknown, NativeChannelEvidence.Unknown);
            FocusStatus = string.Empty;
            LastLifecycleSequence = null;

            if (!mustStop)
            {
                if (target.Choice is not null && devices.LaunchTools?.Selection == target.Choice)
                {
                    devices.LaunchTools.Clear.Execute(null);
                }

                Status = text.Get("sessions.status.running");
            }

            lock (gate)
            {
                if (started is INativeInteractiveSession interactive)
                {
                    lifecycleTask = ConsumeLifecycleAsync(interactive, generation, lifecycleCancellation!.Token);
                }

                exitObservationTask = ObserveExitAsync(started, generation);
                mustStop = shuttingDown || stopping || cancellationToken.IsCancellationRequested;

                if (mustStop && !stopping)
                {
                    // Attach both observers before a cancelled Start can dispose its late child.
                    stopping = true;
                    stopTask = StopLateSessionAsync(started);
                    lateStop = stopTask;
                }
            }

            if (mustStop)
            {
                if (lateStop is not null)
                {
                    await lateStop;
                }

                return;
            }
        }
        catch (OperationCanceledException)
        {
            Status = text.Get("sessions.message.launchCancelled");
        }
        catch (Exception exception)
        {
            bool hasRetainedChild;

            lock (gate)
            {
                hasRetainedChild = session is not null;
            }

            Status = hasRetainedChild
                ? string.Format(text.Get("sessions.message.stopFailed"), exception.GetType().Name)
                : string.Format(text.Get("sessions.message.launchFailed"), exception.GetType().Name);
        }
        finally
        {
            bool releaseReservation;
            lock (gate)
            {
                releaseReservation = session is null;
                startTask = null;
                startCancellation?.Dispose();
                startCancellation = null;
            }

            if (releaseReservation && launchReservation is { } reservation)
            {
                ReleaseLaunch(reservation);
            }

            RefreshSessionActions();
        }
    }

    /// <summary>Settles a child returned after caller cancellation without awaiting its own start task.</summary>
    private async Task<bool> StopLateSessionAsync(INativeSession owned)
    {
        await Task.Yield();

        try
        {
            await StopWithEvidenceAsync(owned, NativeTerminationReason.UserStop, SessionCleanupIntent.CancelledLaunch);
            await owned.Completion;
            await SettleSessionAsync(owned);
            Status = text.Get("sessions.message.launchCancelled");
            ProcessId = null;
            WindowHandle = nint.Zero;
            return true;
        }
        catch (Exception exception)
        {
            Status = string.Format(text.Get("sessions.message.stopFailed"), exception.GetType().Name);
            return false;
        }
        finally
        {
            lock (gate)
            {
                stopping = false;
                stopTask = null;
            }
        }
    }

    /// <summary>Consumes the one bounded machine stream independently of visible navigation.</summary>
    private async Task ConsumeLifecycleAsync(INativeInteractiveSession owned, long generation,
        CancellationToken cancellationToken)
    {
        await Task.Yield();

        try
        {
            await foreach (NativeLifecycleObservation observation in owned.ObserveLifecycleAsync(cancellationToken))
            {
                bool publish;
                bool terminal;

                lock (gate)
                {
                    if (!ReferenceEquals(session, owned) || sessionGeneration != generation ||
                        lifecycleProjection?.Apply(observation) != true)
                    {
                        continue;
                    }

                    publish = !lifecycleUiPending;
                    lifecycleUiPending = true;
                    terminal = observation.EventType is NativeLifecycleEventType.SessionStopped or
                        NativeLifecycleEventType.FatalError;
                }

                if (publish)
                {
                    dispatch(() => PublishLifecycle(owned, generation));
                }

                if (terminal)
                {
                    NativeTerminationReason reason = observation.Reason switch
                    {
                        NativeLifecycleReason.UserStop => NativeTerminationReason.UserStop,
                        NativeLifecycleReason.WindowClosed => NativeTerminationReason.WindowClosed,
                        NativeLifecycleReason.TransportLost => NativeTerminationReason.TransportLost,
                        NativeLifecycleReason.ProtocolError => NativeTerminationReason.ProtocolError,
                        _ => NativeTerminationReason.NativeFailure,
                    };
                    BeginTerminalCleanup(owned, generation, reason);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Successful exact-child cleanup ends the per-session observation lifetime.
        }
        catch (Exception)
        {
            dispatch(() =>
            {
                lock (gate)
                {
                    if (ReferenceEquals(session, owned) && sessionGeneration == generation)
                    {
                        Status = text.Get("devices.machine.observationFailed");
                    }
                }
            });
            BeginTerminalCleanup(owned, generation, NativeTerminationReason.NativeFailure);
        }
    }

    /// <summary>Publishes the latest processed state with one bounded UI post per session.</summary>
    private void PublishLifecycle(INativeSession owned, long generation)
    {
        lock (gate)
        {
            if (!ReferenceEquals(session, owned) || sessionGeneration != generation ||
                lifecycleProjection is null)
            {
                return;
            }

            lifecycleUiPending = false;
            LastLifecycleSequence = lifecycleProjection.LastSequence;
            string eventKey = lifecycleProjection.EventType switch
            {
                NativeLifecycleEventType.NativeReady => "nativeReady",
                NativeLifecycleEventType.Connecting => "connecting",
                NativeLifecycleEventType.StreamStarted => "streamStarted",
                NativeLifecycleEventType.TransportLost => "transportLost",
                NativeLifecycleEventType.ReconnectScheduled => "reconnectScheduled",
                NativeLifecycleEventType.Reconnecting => "reconnecting",
                NativeLifecycleEventType.StreamResumed => "streamResumed",
                NativeLifecycleEventType.CapabilityDegraded => "capabilityDegraded",
                NativeLifecycleEventType.SessionStopped => "sessionStopped",
                NativeLifecycleEventType.FatalError => "fatalError",
                _ => "nativeReady",
            };
            Status = text.Get("devices.machine." + eventKey);
            ChannelEvidence = text.Get(lifecycleProjection.Video switch
            {
                NativeVideoEvidence.ObservedFrame => "devices.machine.channelsVideoFrame",
                NativeVideoEvidence.NotReady => "devices.machine.channelsVideoUnavailable",
                _ => "devices.machine.channelsVideoUnknown",
            });
            SetChannels(lifecycleProjection.Video, lifecycleProjection.Audio, lifecycleProjection.Control);
        }
    }

    /// <summary>Starts bounded cleanup outside the observation reader to avoid a Completion cycle.</summary>
    private void BeginTerminalCleanup(INativeSession owned, long generation, NativeTerminationReason reason)
    {
        lock (gate)
        {
            if (!ReferenceEquals(session, owned) || sessionGeneration != generation || stopTask is not null)
            {
                return;
            }

            stopping = true;
            startCancellation?.Cancel();
            SetCleanupIntent(owned, SessionCleanupIntent.AutomaticTerminal);
            stopTask = StopCoreAsync(reason, automaticTerminalSession: owned);
        }

        RefreshSessionActions();
    }

    /// <summary>Observes the exact child exit without starting a replacement.</summary>
    private async Task ObserveExitAsync(INativeSession owned, long generation)
    {
        try
        {
            NativeExit result = await owned.Completion;
            RetainSessionCompletion(owned, generation, result);
            dispatch(() =>
            {
                // This method observes its own cleanup failures; sessionCleanupTask owns disposal.
                _ = CompleteExitedSessionAsync(owned, generation, result);
            });
        }
        catch (Exception exception)
        {
            dispatch(() =>
            {
                lock (gate)
                {
                    if (!ReferenceEquals(session, owned) || sessionGeneration != generation)
                    {
                        return;
                    }

                    RetainCompletionFailure(owned);
                }

                Status = string.Format(text.Get("sessions.message.completionFailed"), exception.GetType().Name);
            });
        }
    }

    /// <summary>Awaits exact-child cleanup after a spontaneous exit before releasing ownership.</summary>
    private async Task CompleteExitedSessionAsync(INativeSession owned, long generation, NativeExit result)
    {
        try
        {
            if (await SettleSessionAsync(owned, skipDuringStop: true))
            {
                Task? starting;

                lock (gate)
                {
                    starting = startTask;
                }

                if (starting is not null)
                {
                    await starting;
                }

                lock (gate)
                {
                    if (session is null && startTask is null && !stopping &&
                        sessionGeneration == generation)
                    {
                        Status = string.Format(text.Get("sessions.message.ended"), result.Reason);
                        ProcessId = null;
                        WindowHandle = nint.Zero;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            lock (gate)
            {
                if (ReferenceEquals(session, owned) && sessionGeneration == generation)
                {
                    Status = string.Format(text.Get("sessions.message.cleanupFailed"), exception.GetType().Name);
                }
            }
        }
    }

    /// <summary>Shares one disposal task and releases only the exact child after cleanup succeeds.</summary>
    private Task<bool> SettleSessionAsync(INativeSession owned, bool skipDuringStop = false)
    {
        lock (gate)
        {
            if (!ReferenceEquals(session, owned) || (skipDuringStop && stopping))
            {
                return Task.FromResult(false);
            }

            sessionCleanupTask ??= CleanupSessionAsync(owned);
            return sessionCleanupTask;
        }
    }

    /// <summary>Includes disposal and exact-session release in one shared cleanup task.</summary>
    private async Task<bool> CleanupSessionAsync(INativeSession owned)
    {
        MarkCleanupInProgress(owned);
        await Task.Yield();
        RefreshSessionActions();

        try
        {
            await owned.DisposeAsync();
            Task? observing;
            Task? observingExit;
            Task? focusCommand;
            CancellationTokenSource? cancellation;

            lock (gate)
            {
                observing = lifecycleTask;
                observingExit = exitObservationTask;
                focusCommand = focusCommandTask;
                cancellation = lifecycleCancellation;
            }

            cancellation?.Cancel();
            // Completion closes the machine stream; cancellation also settles a synthetic observer.
            await Task.WhenAll(new[] { observing, observingExit, focusCommand }
                .OfType<Task>()).WaitAsync(LifecycleSettleTimeout);

            cancellation?.Dispose();
        }
        catch
        {
            lock (gate)
            {
                if (ReferenceEquals(session, owned))
                {
                    RetainCleanupFailure(owned);
                    sessionCleanupTask = null;
                }
            }

            RefreshSessionActions();
            throw;
        }

        SessionId? completedReservation;
        lock (gate)
        {
            if (!ReferenceEquals(session, owned))
            {
                return false;
            }

            // Evidence records settlement before the exact owner and projection are released.
            RetainSuccessfulCleanup(owned);
            session = null;
            SetChannels(NativeVideoEvidence.NotReady, NativeChannelEvidence.NotReady, NativeChannelEvidence.NotReady);
            sessionCleanupTask = null;
            completedLifecycleEvents = lifecycleProjection?.RecentObservations ?? completedLifecycleEvents;
            lifecycleTask = null;
            exitObservationTask = null;
            focusCommandTask = null;
            lifecycleCancellation = null;
            lifecycleProjection = null;
            lifecycleUiPending = false;
            completedReservation = reservedSession;
        }

        if (completedReservation is { } reservation)
        {
            ReleaseLaunch(reservation);
        }

        return true;
    }

    /// <summary>Targets the currently owned machine mirror from the explicit local button.</summary>
    public Task<NativeFocusOutcome> FocusAsync(CancellationToken cancellationToken = default) =>
        FocusCoreAsync(null, cancellationToken);

    /// <summary>Accepts activation only for the exact named live machine session.</summary>
    public Task<NativeFocusOutcome> FocusSessionAsync(SessionId sessionId,
        CancellationToken cancellationToken = default) => FocusCoreAsync(sessionId, cancellationToken);

    /// <summary>Observes a command-triggered Focus failure without leaving a faulted task behind.</summary>
    private void StartFocusCommand()
    {
        lock (gate)
        {
            if (focusCommandTask is { IsCompleted: false })
            {
                return;
            }

            // The local button serializes its work; direct FocusAsync callers own their tasks.
            focusCommandTask = ExecuteFocusCommandAsync();
        }
    }

    /// <summary>Handles the local Focus command without an unobserved exception.</summary>
    private async Task ExecuteFocusCommandAsync()
    {
        try
        {
            await FocusAsync();
        }
        catch (Exception)
        {
            FocusStatus = text.Get("devices.machine.focusFailed");
        }
    }

    /// <summary>Reports native main-thread dispatch without claiming Windows foreground permission.</summary>
    private async Task<NativeFocusOutcome> FocusCoreAsync(SessionId? requestedSession,
        CancellationToken cancellationToken)
    {
        INativeInteractiveSession? target;
        long generation;

        lock (gate)
        {
            bool matchesRequested = requestedSession is null || session?.SessionId == requestedSession.Value;
            target = !stopping && !shuttingDown && matchesRequested
                ? session as INativeInteractiveSession
                : null;
            generation = sessionGeneration;
        }

        if (target is null)
        {
            if (requestedSession is null)
            {
                FocusStatus = text.Get("devices.machine.focusUnsupported");
            }

            return NativeFocusOutcome.InvalidState;
        }

        NativeFocusOutcome outcome;

        try
        {
            outcome = await target.FocusWindowAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            outcome = NativeFocusOutcome.Failed;
        }

        lock (gate)
        {
            if (!ReferenceEquals(session, target) || sessionGeneration != generation || stopping)
            {
                return NativeFocusOutcome.InvalidState;
            }
        }

        string key = outcome switch
        {
            NativeFocusOutcome.Applied => "devices.machine.focusApplied",
            NativeFocusOutcome.NoWindow => "devices.machine.focusNoWindow",
            NativeFocusOutcome.InvalidState => "devices.machine.focusInvalidState",
            _ => "devices.machine.focusFailed",
        };
        dispatch(() =>
        {
            lock (gate)
            {
                if (ReferenceEquals(session, target) && sessionGeneration == generation && !stopping)
                {
                    FocusStatus = text.Get(key);
                }
            }
        });
        return outcome;
    }

    /// <summary>Cancels an in-flight start and stops only its owned child.</summary>
    public Task<bool> StopAsync(NativeTerminationReason reason = NativeTerminationReason.UserStop)
    {
        Task<bool> stop;
        lock (gate)
        {
            if (stopTask is not null)
            {
                return stopTask;
            }

            stopping = true;
            startCancellation?.Cancel();
            stop = stopTask = StopCoreAsync(reason);
        }

        RefreshSessionActions();
        return stop;
    }

    /// <summary>Shares cleanup while keeping automatic termination distinct from explicit Stop.</summary>
    private async Task<bool> StopCoreAsync(NativeTerminationReason reason,
        INativeSession? automaticTerminalSession = null)
    {
        await Task.Yield();
        bool automaticTerminalCleanup = automaticTerminalSession is not null;
        Task? starting;
        INativeSession? owned = null;
        Task<bool>? pendingCleanup;

        lock (gate)
        {
            starting = startTask;
        }

        try
        {
            if (starting is not null)
            {
                await starting;
            }

            lock (gate)
            {
                owned = session;
                pendingCleanup = sessionCleanupTask;
            }

            if (pendingCleanup is not null)
            {
                await pendingCleanup;

                lock (gate)
                {
                    owned = session;
                }
            }

            if (owned is not null)
            {
                SessionCleanupIntent intent = automaticTerminalCleanup
                    ? SessionCleanupIntent.AutomaticTerminal
                    : reason == NativeTerminationReason.ApplicationShutdown
                        ? SessionCleanupIntent.ApplicationShutdown
                        : SessionCleanupIntent.ExplicitStop;
                await StopWithEvidenceAsync(owned, reason, intent);
                NativeExit exit = await owned.Completion;
                await SettleSessionAsync(owned);
                // Automatic cleanup does not imply an explicit Stop or successful mirroring.
                bool explicitStop = !automaticTerminalCleanup &&
                    reason is NativeTerminationReason.UserStop or NativeTerminationReason.ApplicationShutdown;
                Status = explicitStop
                    ? text.Get("sessions.message.stopped")
                    : string.Format(text.Get("sessions.message.ended"), exit.Reason);
            }
            else
            {
                // Completion may already have settled the captured session before terminal cleanup resumed.
                Status = automaticTerminalSession is null
                    ? text.Get("sessions.message.stopped")
                    : string.Format(text.Get("sessions.message.ended"), (await automaticTerminalSession.Completion).Reason);
            }

            ProcessId = null;
            WindowHandle = nint.Zero;
            return true;
        }
        catch (Exception exception)
        {
            bool childExited = owned?.Completion.IsCompletedSuccessfully == true ||
                owned is INativeExitEvidence { ExactChildExitObserved: true } && owned.Completion.IsFaulted;

            if (childExited && owned is not null)
            {
                try
                {
                    if (owned.Completion.IsFaulted)
                    {
                        lock (gate)
                        {
                            RetainCompletionFailure(owned);
                        }
                    }

                    await SettleSessionAsync(owned);
                    ProcessId = null;
                    WindowHandle = nint.Zero;
                    bool settledUnsuccessfulSession = automaticTerminalCleanup &&
                        exception is NativeStopException stopFailure && owned.Completion.IsCompletedSuccessfully &&
                        stopFailure.MatchesTerminalFailure(owned.SessionId, await owned.Completion);

                    if (settledUnsuccessfulSession)
                    {
                        // The typed session failure remains truthful; disposal separately proved cleanup.
                        Status = string.Format(text.Get("sessions.message.ended"), NativeTerminationReason.NativeFailure);
                        return true;
                    }
                }
                catch (Exception cleanupException)
                {
                    Status = string.Format(text.Get("sessions.message.cleanupFailed"), cleanupException.GetType().Name);
                    return false;
                }
            }

            if (automaticTerminalCleanup)
            {
                string failure = exception is NativeStopException nativeFailure
                    ? nativeFailure.Failure.ToString()
                    : exception.GetType().Name;
                Status = childExited
                    ? string.Format(text.Get("sessions.message.released"), failure)
                    : string.Format(text.Get("sessions.message.cleanupFailed"), failure);
                return false;
            }

            Status = childExited
                ? text.Get("devices.machine.stopFailedReleased")
                : string.Format(text.Get("sessions.message.stopFailed"), exception.GetType().Name);
            return false;
        }
        finally
        {
            lock (gate)
            {
                stopping = false;
                stopTask = null;
            }

            RefreshSessionActions();
        }
    }

    /// <summary>Reserves exit against new launches and settles the owned child.</summary>
    public Task<bool> ShutdownAsync()
    {
        lock (gate)
        {
            shuttingDown = true;
        }

        return StopAsync(NativeTerminationReason.ApplicationShutdown);
    }

    /// <summary>Releases exit reservation after an unsuccessful child stop.</summary>
    public void ResumeAfterFailedShutdown()
    {
        lock (gate)
        {
            shuttingDown = false;
        }

        RefreshSessionActions();
    }
}
