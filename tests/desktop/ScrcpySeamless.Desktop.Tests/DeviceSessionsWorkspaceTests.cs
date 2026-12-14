using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Controls.Primitives;
using ScrcpySeamless.Desktop.Views;
using ScrcpySeamless.Infrastructure.NativeHost;
using Avalonia.VisualTree;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Desktop;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.Configuration;
using ScrcpySeamless.Infrastructure.Runtime;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed partial class DeviceSessionViewModelTests
{
    [Fact]
    public void GridCentersTheEntireClientWithinThePhysicalTile()
    {
        Assert.Equal((132, 20, 45, 80), MirrorThumbnail.Fit(15, 20, 280, 80, 1080, 1920));
        Assert.Equal((15, 137, 80, 45), MirrorThumbnail.Fit(15, 20, 80, 280, 1920, 1080));
    }

    [AvaloniaFact]
    public async Task GridShowsLiveOwnersRoutesOnlyTheirFocusAndReturnsToDetails()
    {
        using Fixture fixture = new();
        WorkspaceScenario scenario = await CreateWorkspaceAsync(fixture, interactive: true);
        var workspace = scenario.Workspace;
        var view = new SessionsView { DataContext = workspace };
        Window window = new() { Content = view, Width = 560, Height = 410 };
        window.Show();
        try
        {
            var open = view.FindControl<Button>("OpenGrid")!;
            var tiles = view.FindControl<UniformGrid>("Tiles")!;
            open.RaiseEvent(new(Button.ClickEvent));
            Assert.True(view.FindControl<TextBlock>("EmptyGrid")!.IsVisible);
            var first = workspace.Entries[0];
            await first.MirrorAsync();
            scenario.Composition.Devices.SelectedDeviceChoice = scenario.Composition.Devices.ObservedDevices[1];
            var second = workspace.AddSession()!;
            second.SelectedLaunchProfile = second.ProfileChoices[1];
            await second.MirrorAsync();
            view.RefreshGrid();
            window.UpdateLayout();
            Assert.Equal(2, tiles.Children.Count);
            var tile = Assert.IsType<Button>(tiles.Children[0]);
            Assert.True(tile.Bounds.Width > 0 && tile.Bounds.Height > 0);
            tile.RaiseEvent(new(Button.ClickEvent));
            Assert.Same(first, workspace.SelectedSession);
            Assert.Equal(1, scenario.Interactive[0].FocusCalls);
            Assert.Equal(0, scenario.Interactive[1].FocusCalls);
            Assert.True(await first.StopAsync());
            tile.RaiseEvent(new(Button.ClickEvent));
            Assert.Equal(1, scenario.Interactive[0].FocusCalls);
            view.RefreshGrid();
            Assert.Single(tiles.Children);
            window.Width = 1100;
            window.UpdateLayout();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Empty(tiles.Children);
            Assert.True(open.IsFocused);
            Assert.True(second.HasOwnedSession);
        }
        finally
        {
            window.Close();
            Assert.True(await workspace.ShutdownAsync());
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceKeepsTwoChildrenIndependentAndRoutesExactFocus()
    {
        using Fixture fixture = new();
        WorkspaceScenario scenario = await CreateWorkspaceAsync(fixture, interactive: true);
        DeviceSessionViewModel first = scenario.Workspace.Entries[0];
        await first.MirrorAsync();
        SessionId firstId = first.CurrentSessionId!.Value;
        scenario.Composition.Devices.SelectedDeviceChoice = scenario.Composition.Devices.ObservedDevices[1];
        DeviceSessionViewModel second = scenario.Workspace.AddSession()!;
        second.SelectedLaunchProfile = second.ProfileChoices[1];
        await second.MirrorAsync();
        Assert.True(first.HasOwnedSession && second.HasOwnedSession);
        Assert.NotEqual(first.CurrentSessionId, second.CurrentSessionId);
        Assert.Equal(NativeFocusOutcome.NoWindow, await scenario.Workspace.FocusSessionAsync(firstId));
        Assert.Equal(1, scenario.Interactive[0].FocusCalls);
        Assert.Equal(0, scenario.Interactive[1].FocusCalls);
        Assert.True(await first.StopAsync());
        Assert.True(second.HasOwnedSession);
        Assert.Equal(0, scenario.Interactive[1].StopCalls);
        Assert.True(await scenario.Workspace.ShutdownAsync());
        Assert.All(scenario.Workspace.Entries, entry => Assert.False(entry.HasOwnedSession));
    }

    [AvaloniaFact]
    public async Task WorkspaceReservationSurvivesCleanupFailureUntilTheExactOwnerSettles()
    {
        using Fixture fixture = new();
        WorkspaceScenario scenario = await CreateWorkspaceAsync(fixture);
        DeviceSessionViewModel first = scenario.Workspace.Entries[0];
        RetainedDisposalSession retained = new(scenario.Hosts[0].Session);
        scenario.Hosts[0].OnStart = (_, _) => Task.FromResult<INativeSession>(retained);
        await first.MirrorAsync();
        Assert.False(await first.StopAsync());
        DeviceSessionViewModel duplicate = scenario.Workspace.AddSession()!;
        await duplicate.MirrorAsync();
        Assert.Equal(0, scenario.Hosts[1].Starts);
        Assert.Contains("already in use", duplicate.Status);
        var devices = scenario.Composition.Devices;
        devices.AttachSessionsWorkspace(scenario.Workspace, scenario.Composition.Shell.ShowProfilesCommand);
        devices.AttachSessionActions(duplicate);
        devices.DoctorOpen = true;
        Assert.Contains(devices.DoctorRows, row => row.Value.Contains("already in use", StringComparison.Ordinal));
        var refreshed = false;
        devices.PropertyChanged += (_, change) => refreshed |= change.PropertyName == nameof(DevicesViewModel.DoctorRows);
        Assert.True(first.HasOwnedSession);
        retained.AllowDisposal = true;
        Assert.True(await first.StopAsync());
        Assert.True(refreshed);
        Assert.DoesNotContain(devices.DoctorRows, row => row.Value.Contains("already in use", StringComparison.Ordinal));
        await duplicate.MirrorAsync();
        Assert.Equal(1, scenario.Hosts[1].Starts);
        Assert.True(await scenario.Workspace.ShutdownAsync());
    }

    [AvaloniaFact]
    public async Task WorkspaceRetriesFailedJoinOnlyAfterConfirmedExitAndKeepsStopFailure()
    {
        using Fixture fixture = new();
        WorkspaceScenario scenario = await CreateWorkspaceAsync(fixture);
        DeviceSessionViewModel first = scenario.Workspace.Entries[0];
        FailedJoinSession child = new(scenario.Hosts[0].Session);
        scenario.Hosts[0].OnStart = (_, _) => Task.FromResult<INativeSession>(child);
        await first.MirrorAsync();

        Assert.False(await first.StopAsync());
        Assert.True(first.HasOwnedSession);
        Assert.Equal(0, child.DisposeCalls);

        child.ExactChildExitObserved = true;
        Assert.False(await first.StopAsync());
        Assert.Equal(1, child.DisposeCalls);
        SessionEvidenceSnapshot failed = first.CaptureSessionEvidence();
        Assert.True(failed.Cleanup.ExactChildExitObserved);
        Assert.Equal(SessionCleanupState.Failed, failed.Cleanup.State);
        Assert.False(failed.Cleanup.OwnershipReleased);
        var diagnostics = new DiagnosticsWorkspaceViewModel(scenario.Workspace, new PresentationText());
        diagnostics.Refresh();
        var retained = Assert.Single(diagnostics.Rows).Facts;
        Assert.Equal("Not fully closed", retained.Single(fact => fact.AutomationId == "diagnostics.owner").Value);
        Assert.Equal("Failed", retained.Single(fact => fact.AutomationId == "diagnostics.cleanup").Value);
        DeviceSessionViewModel duplicate = scenario.Workspace.AddSession()!;
        await duplicate.MirrorAsync();
        Assert.Equal(0, scenario.Hosts[1].Starts);

        child.IoSettled = true;
        Assert.False(await first.StopAsync());
        Assert.Equal(2, child.DisposeCalls);
        Assert.False(first.HasOwnedSession);
        SessionEvidenceSnapshot released = first.CaptureSessionEvidence();
        Assert.Equal(SessionCompletionState.Failed, released.CompletionState);
        Assert.Null(released.TerminalResult);
        Assert.Equal(NativeStopFailure.SettlementFailed, released.Cleanup.StopFailure);
        Assert.Equal(SessionCleanupState.Succeeded, released.Cleanup.State);
        Assert.True(released.Cleanup.OwnershipReleased);
        diagnostics.Refresh();
        var settled = diagnostics.Rows[0].Facts;
        Assert.Equal("Couldn’t read the result", settled.Single(fact => fact.AutomationId == "diagnostics.completion").Value);
        Assert.Equal("Complete", settled.Single(fact => fact.AutomationId == "diagnostics.cleanup").Value);
        await duplicate.MirrorAsync();
        Assert.Equal(1, scenario.Hosts[1].Starts);
        Assert.True(await scenario.Workspace.ShutdownAsync());
    }

    [AvaloniaFact]
    public async Task WorkspaceReservesStartingProfileAndSettlesLateCancelledChild()
    {
        using Fixture fixture = new();
        WorkspaceScenario scenario = await CreateWorkspaceAsync(fixture);
        DeviceSessionViewModel first = scenario.Workspace.Entries[0];
        TaskCompletionSource<INativeSession> acquisition = new(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Hosts[0].OnStart = (_, _) => acquisition.Task;
        Task starting = first.MirrorAsync();
        await scenario.Hosts[0].Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        DeviceSessionViewModel duplicate = scenario.Workspace.AddSession()!;
        await duplicate.MirrorAsync();
        Assert.Equal(0, scenario.Hosts[1].Starts);
        Task<bool> stopping = first.StopAsync();
        acquisition.SetResult(scenario.Hosts[0].Session);
        await starting;
        Assert.True(await stopping);
        Assert.Equal(1, scenario.Hosts[0].Session.StopCalls);
        Assert.Equal(1, scenario.Hosts[0].Session.DisposeCalls);
        await duplicate.MirrorAsync();
        Assert.Equal(1, scenario.Hosts[1].Starts);
        Assert.True(await scenario.Workspace.ShutdownAsync());
    }

    [AvaloniaFact]
    public async Task WorkspaceShutdownSettlesOtherChildrenWhileRetainingTheFailure()
    {
        using Fixture fixture = new();
        WorkspaceScenario scenario = await CreateWorkspaceAsync(fixture);
        await scenario.Workspace.Entries[0].MirrorAsync();
        scenario.Composition.Devices.SelectedDeviceChoice = scenario.Composition.Devices.ObservedDevices[1];
        DeviceSessionViewModel second = scenario.Workspace.AddSession()!;
        second.SelectedLaunchProfile = second.ProfileChoices[1];
        await second.MirrorAsync();
        scenario.Hosts[0].Session.FailNextStop = true;
        Assert.False(await scenario.Workspace.ShutdownAsync());
        Assert.True(scenario.Workspace.Entries[0].HasOwnedSession);
        Assert.False(second.HasOwnedSession);
        Assert.False(scenario.Workspace.CanAdd);
        scenario.Workspace.ResumeAfterFailedShutdown();
        Assert.True(await scenario.Workspace.ShutdownAsync());
        Assert.Equal(1, scenario.Hosts[1].Session.StopCalls);
    }

    [AvaloniaFact]
    public async Task WorkspaceEntryBoundAndRemovalNeverDropAnOwnedChild()
    {
        using Fixture fixture = new();
        WorkspaceScenario scenario = await CreateWorkspaceAsync(fixture);
        await scenario.Workspace.Entries[0].MirrorAsync();
        Assert.False(scenario.Workspace.RemoveSelected());
        for (int index = 1; index < SessionsWorkspaceViewModel.MaximumEntries; index++)
        {
            Assert.NotNull(scenario.Workspace.AddSession());
        }

        Assert.Null(scenario.Workspace.AddSession());
        Assert.Equal(8, scenario.Workspace.Entries.Count);
        Assert.Contains("8 sessions", scenario.Workspace.Status);
        Assert.True(scenario.Workspace.RemoveSelected());
        Assert.Empty(scenario.Workspace.Status);
        Assert.NotNull(scenario.Workspace.AddSession());
        Assert.True(await scenario.Workspace.ShutdownAsync());
    }

    [AvaloniaFact]
    public async Task MirrorButtonsFollowSelectionAndExactSessionLifetime()
    {
        using Fixture fixture = new();
        var (composition, actions, host) = await fixture.CreatePreparedSessionAsync();
        composition.Devices.AttachSessionActions(actions);
        InteractiveSession native = new();
        host.OnStart = (request, _) =>
        {
            native.SessionId = request.SessionId;
            return Task.FromResult<INativeSession>(native);
        };

        MainWindow window = new(composition.Shell);
        window.Show();
        try
        {
            Button Action(string id) => Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == id);
            var mirror = Action("devices.mirror");
            window.UpdateLayout();
            var idlePosition = mirror.TranslatePoint(default, window);
            var idleSize = mirror.Bounds.Size;
            Assert.True(idleSize.Width >= 240 && idleSize.Height >= 48);
            Assert.Same(actions.MirrorCommand, mirror.Command);
            var focus = Action("devices.focusMirror");
            Assert.True(mirror.IsEffectivelyEnabled);
            Assert.False(actions.CanStop);
            Assert.False(focus.IsEffectivelyEnabled);
            actions.SelectedLaunchProfile = null;
            Assert.False(mirror.IsEffectivelyEnabled);
            actions.SelectedLaunchProfile = Assert.Single(actions.ProfileChoices);
            Assert.True(mirror.IsEffectivelyEnabled);
            composition.Devices.SelectedDeviceChoice = null;
            Assert.False(mirror.IsEffectivelyEnabled);
            composition.Devices.SelectedDeviceChoice = Assert.Single(composition.Devices.ObservedDevices);
            Assert.True(mirror.IsEffectivelyEnabled);
            Task starting = actions.MirrorAsync();
            window.UpdateLayout();
            var stop = Action("devices.stop");
            Assert.Same(mirror, stop);
            Assert.Same(actions.StopCommand, stop.Command);
            Assert.True(stop.IsEffectivelyEnabled);
            Assert.True(stop.IsEffectivelyVisible);
            Assert.Equal(idleSize, stop.Bounds.Size);
            Assert.Equal(idlePosition, stop.TranslatePoint(default, window));
            Assert.False(focus.IsEffectivelyEnabled);
            await starting;
            Assert.True(focus.IsEffectivelyEnabled);
            Task<bool> stopping = actions.StopAsync();
            Assert.False(focus.IsEffectivelyEnabled);
            Assert.False(stop.IsEffectivelyEnabled);
            Assert.True(await stopping);
            Assert.True(mirror.IsEffectivelyEnabled);
            Assert.False(actions.CanStop);
            Assert.Same(mirror, Action("devices.mirror"));
            Assert.Same(actions.MirrorCommand, mirror.Command);
            Assert.False(focus.IsEffectivelyEnabled);
            window.UpdateLayout();
            Assert.True(mirror.Focus(NavigationMethod.Tab));
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                label => label.IsEffectivelyVisible && label.Text == actions.Status);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Expander>(),
                panel => panel.IsEffectivelyVisible && AutomationProperties.GetAutomationId(panel) == "devices.sessionDetails");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WorkspacePagesAndDiagnosticsUseExistingOwnersWithoutStartingDevices()
    {
        using Fixture fixture = new();
        NormalDesktopComposition composition = fixture.CreateComposition("absent-runtime");
        await composition.InitializeAsync(CancellationToken.None);
        Assert.NotNull(composition.Sessions);
        MainWindow window = new(composition.Shell) { Width = 900, Height = 620 };
        window.Show();

        try
        {
            composition.Devices.DoctorOpen = true;
            window.UpdateLayout();
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), control =>
                control.IsEffectivelyVisible && control.Text?.Contains("Refresh", StringComparison.Ordinal) == true);
            Button sessionsNavigation = window.FindControl<Button>("SessionsNavigation")!;
            Assert.True(sessionsNavigation.IsVisible);
            sessionsNavigation.Command!.Execute(null);
            window.UpdateLayout();
            Assert.Same(composition.Sessions, composition.Shell.CurrentPage);
            ScrcpySeamless.Desktop.Views.SessionsView sessions = Assert.Single(window.GetVisualDescendants()
                .OfType<ScrcpySeamless.Desktop.Views.SessionsView>());
            Assert.Single(sessions.GetVisualDescendants().OfType<ComboBox>(), control =>
                AutomationProperties.GetAutomationId(control) == "sessions.selection");
            var session = Assert.Single(sessions.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.DeviceSessionView>());
            Assert.All(sessions.GetVisualDescendants().OfType<ComboBox>(), control =>
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(control))));
            Assert.All(session.GetVisualDescendants().OfType<Button>().Where(control => control.IsEffectivelyVisible),
                control => Assert.False(control.IsEffectivelyEnabled));
            window.FindControl<Button>("DiagnosticsNavigation")!.Command!.Execute(null);
            window.UpdateLayout();
            DiagnosticsWorkspaceViewModel diagnostics = Assert.IsType<DiagnosticsWorkspaceViewModel>(composition.Shell.CurrentPage);
            Assert.Equal(SessionObservationStage.NoSession, Assert.Single(diagnostics.CaptureSnapshots()).ObservationStage);
            StatusMetric initial = Assert.Single(Assert.Single(diagnostics.Rows).Facts);
            Assert.Equal("diagnostics.owner", initial.AutomationId);
            Assert.Equal("No mirror started", initial.Value);
            ScrcpySeamless.Desktop.Views.DiagnosticsView diagnosticsView = Assert.Single(window.GetVisualDescendants()
                .OfType<ScrcpySeamless.Desktop.Views.DiagnosticsView>());
            Assert.Contains(diagnosticsView.GetVisualDescendants().OfType<TextBlock>(), control => control.Text == initial.Value);
            Assert.False(composition.Devices.IsLiveEnabled);
            composition.Devices.SetupProfilesCommand!.Execute(null);
            Assert.Same(composition.Profiles, composition.Shell.CurrentPage);
            Assert.True(composition.Sessions!.RemoveSelected());
            diagnostics.Refresh();
            Assert.Empty(diagnostics.Rows);
            Assert.True(diagnostics.IsEmpty);
            Assert.Null(composition.DeviceSession);
            Assert.Null(composition.Devices.SessionActions);
            Assert.True(composition.HasLiveOperations);
            Assert.True(await composition.ShutdownLiveAsync());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PreviewCannotNavigateIntoRealSessionOwners()
    {
        ShellViewModel preview = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, null, true), _ => { });
        object initial = preview.CurrentPage;
        preview.ShowSessionsCommand.Execute(null);
        preview.ShowDiagnosticsCommand.Execute(null);
        Assert.Same(initial, preview.CurrentPage);
        Assert.False(preview.IsSessionsAvailable);
        Assert.False(preview.IsDiagnosticsAvailable);
        Assert.Null(preview.Devices.SessionsWorkspace);
    }

    [AvaloniaFact]
    public async Task WorkspaceConsumesIndependentDegradationWhileSettingsIsVisible()
    {
        using Fixture fixture = new();
        WorkspaceScenario scenario = await CreateWorkspaceAsync(fixture, interactive: true);
        DeviceSessionViewModel first = scenario.Workspace.Entries[0];
        await first.MirrorAsync();
        ConnectionAttemptId attempt = ConnectionAttemptId.New();
        await scenario.Interactive[0].EmitAsync(1, NativeLifecycleEventType.Connecting, attempt);
        await scenario.Interactive[0].EmitAsync(2, NativeLifecycleEventType.StreamStarted, attempt,
            subsystem: NativeLifecycleSubsystem.Video);
        await AwaitSequenceAsync(first, 2);
        Assert.Equal("Presented frame observed", first.VideoEvidence);
        Assert.Equal("Unverified", first.AudioEvidence);
        Assert.Equal("Unverified", first.ControlEvidence);
        scenario.Composition.Shell.ShowSettings();
        await scenario.Interactive[0].EmitAsync(3, NativeLifecycleEventType.CapabilityDegraded,
            subsystem: NativeLifecycleSubsystem.Audio);
        await AwaitSequenceAsync(first, 3);
        Assert.Equal("Unavailable", first.AudioEvidence);
        Assert.Equal("Unverified", first.ControlEvidence);
        Assert.Equal("Presented frame observed", first.VideoEvidence);
        Assert.Same(scenario.Composition.Settings, scenario.Composition.Shell.CurrentPage);
        Assert.True(await scenario.Workspace.ShutdownAsync());
    }

    private sealed record WorkspaceScenario(NormalDesktopComposition Composition,
        SessionsWorkspaceViewModel Workspace, List<FakeHost> Hosts, List<InteractiveSession> Interactive);

    private sealed class FailedJoinSession(FakeSession inner) : INativeSession, INativeExitEvidence
    {
        public SessionId SessionId => inner.SessionId;
        public Task<NativeExit> Completion { get; } = Task.FromException<NativeExit>(new TimeoutException());
        public bool ExactChildExitObserved { get; set; }
        public bool IoSettled { get; set; }
        public int DisposeCalls { get; private set; }

        public Task StopAsync(NativeTerminationReason reason, CancellationToken cancellationToken) =>
            Task.FromException(new NativeStopException(NativeStopFailure.SettlementFailed, null));

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return IoSettled ? ValueTask.CompletedTask : ValueTask.FromException(new TimeoutException());
        }
    }

    private sealed class RetainedDisposalSession(FakeSession inner) : INativeSession
    {
        public volatile bool AllowDisposal;
        public SessionId SessionId => inner.SessionId;
        public Task<NativeExit> Completion => inner.Completion;
        public Task StopAsync(NativeTerminationReason reason, CancellationToken cancellationToken) =>
            inner.StopAsync(reason, cancellationToken);
        public ValueTask DisposeAsync() => AllowDisposal ? inner.DisposeAsync()
            : ValueTask.FromException(new IOException("Controlled retained disposal failure."));
    }

    private static async Task<WorkspaceScenario> CreateWorkspaceAsync(Fixture fixture, bool interactive = false)
    {
        NormalDesktopComposition composition = fixture.CreateComposition();
        VersionedConfigurationStore store = new(composition.DataPaths.ConfigurationFile);
        ConfigurationV2 saved = new()
        {
            Profiles = [new DeviceProfile { Id = ProfileId.New(), UsbIdentity = new UsbSerial("synthetic-a"), Alias = "First" },
                new DeviceProfile { Id = ProfileId.New(), UsbIdentity = new UsbSerial("synthetic-b"), Alias = "Second" }],
        };
        Assert.Equal(ConfigurationCommitStatus.Committed, store.Commit(null, saved, CancellationToken.None).Status);
        await composition.InitializeAsync(CancellationToken.None);
        MultiGateway gateway = new();
        composition.Devices.AttachLiveServices(new AdbDiscoveryService(gateway), new AdbPairingService(gateway), action => action());
        await composition.Devices.RefreshAsync();
        composition.Devices.SelectedDeviceChoice = composition.Devices.ObservedDevices[0];
        List<FakeHost> hosts = [];
        List<InteractiveSession> native = [];
        SessionsWorkspaceViewModel workspace = new(() =>
        {
            FakeHost host = new();
            hosts.Add(host);

            if (interactive)
            {
                InteractiveSession child = new();
                native.Add(child);
                host.OnStart = (request, _) =>
                {
                    child.SessionId = request.SessionId;
                    return Task.FromResult<INativeSession>(child);
                };
            }

            DeviceSessionViewModel entry = new(composition.Devices, composition.Profiles, composition.Configuration,
                store, new RuntimeBundleResult(null, RuntimeBundleStatus.Ready, null), host, action => action());
            entry.SelectedLaunchProfile = entry.ProfileChoices[0];
            return entry;
        }, _ => { }, new PresentationText());
        return new WorkspaceScenario(composition, workspace, hosts, native);
    }

    private sealed class MultiGateway : IAdbGateway
    {
        public Task<AdbResult<IReadOnlyList<AdbDevice>>> GetDevicesAsync(CancellationToken cancellationToken) =>
            Task.FromResult(AdbResult<IReadOnlyList<AdbDevice>>.Success([
                new AdbDevice("synthetic-a", AdbDeviceState.Device, "First"),
                new AdbDevice("synthetic-b", AdbDeviceState.Device, "Second")]));
        public Task<AdbResult<IReadOnlyList<AdbMdnsService>>> GetServicesAsync(CancellationToken cancellationToken) =>
            Task.FromResult(AdbResult<IReadOnlyList<AdbMdnsService>>.Success([]));
        public Task<AdbResult<bool>> PairAsync(NetworkEndpoint endpoint, string code, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No pairing in workspace fixtures.");
        public Task<AdbResult<bool>> ConnectAsync(NetworkEndpoint endpoint, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No network in workspace fixtures.");
        public Task<AdbResult<string>> GetDeviceSerialPropertyAsync(NetworkEndpoint endpoint, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No device properties in workspace fixtures.");
    }
}
