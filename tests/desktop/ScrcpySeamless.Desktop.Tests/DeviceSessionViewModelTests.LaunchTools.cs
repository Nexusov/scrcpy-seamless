using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Application.NativeHost;
using Avalonia.Headless.XUnit;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.Adb;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed partial class DeviceSessionViewModelTests
{
    private sealed class PlaybackSession(FakeSession child) : INativeSession, INativePlaybackAudio
    {
        public SessionId SessionId => child.SessionId;
        public Task<NativeExit> Completion => child.Completion;
        public bool SupportsPlaybackMute => true;
        public List<bool> Commands { get; } = [];
        public TaskCompletionSource<bool>? Reply { get; set; }
        public Task<bool> SetPlaybackMutedAsync(bool muted, CancellationToken cancellationToken)
        {
            Commands.Add(muted);
            return Reply?.Task ?? Task.FromResult(true);
        }

        public Task StopAsync(NativeTerminationReason reason, CancellationToken token) => child.StopAsync(reason, token);
        public ValueTask DisposeAsync() => child.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task LiveAudioSwitchWorksFromMutedLaunchAndKeepsTheSameChild()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, initialScan: false);
        var devices = composition.Devices;
        PlaybackSession child = new(host.Session);
        host.OnStart = (_, _) => Task.FromResult<INativeSession>(child);
        devices.AttachTools(new PhoneTools(new LaunchToolsTests.CaptureRunner(), "server"), new PresentationText(), fixture.Directory);
        runner.Rows = CardRunner.Usb;
        devices.RefreshCommand.Execute(null);
        var tools = devices.LaunchTools!;
        var entry = devices.SessionActions!;
        tools.Sound = false;
        Window window = new() { Width = 480, Height = 720, Content = new Views.DevicesView { DataContext = devices } };
        window.Show();
        try
        {
            await entry.MirrorAsync();
            Assert.True(entry.HasOwnedSession, entry.Status);
            Assert.True(host.Request!.StartMuted);
            window.UpdateLayout();
            var controls = window.GetVisualDescendants().OfType<Button>().ToArray();
            Button Find(string id) => Assert.Single(controls, button => AutomationProperties.GetAutomationId(button) == id);
            var sound = Assert.IsType<ToggleButton>(Find("launch.sound"));
            Assert.True(sound.IsEffectivelyEnabled && sound.IsEffectivelyVisible);
            Assert.False(Find("launch.choose").IsEffectivelyEnabled);
            Assert.False(Find("launch.modePicker").IsEffectivelyEnabled);
            Assert.False(sound.IsChecked);

            foreach (bool expected in new[] { true, false })
            {
                Assert.True(sound.Focus(NavigationMethod.Tab));
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(expected, sound.IsChecked);
                Assert.Equal(expected, tools.Sound);
            }

            Assert.Equal([false, true], child.Commands);
            child.Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = entry.SetPlaybackSoundAsync(true);
            Assert.False(tools.CanChangeSound);
            await entry.SetPlaybackSoundAsync(true);
            child.Reply.SetResult(false);
            await pending;
            Assert.Equal([false, true, false], child.Commands);
            Assert.False(tools.Sound);
            Assert.NotNull(tools.SoundError);
            Assert.Equal(child.SessionId, entry.CurrentSessionId);
            Assert.Equal(1, host.Starts);
            Assert.Equal(0, host.Session.StopCalls);
            Assert.True(await entry.StopAsync());
            Assert.Null(tools.SoundError);
            Assert.False(composition.HasDirtyGroups);
        }
        finally
        {
            window.Close();
            devices.DisposeLive();
        }
    }

    [AvaloniaFact]
    public async Task MutingDoesNotDiscardTheAppAudioRestriction()
    {
        using Fixture fixture = new();
        var (composition, runner, host) = await CreatePhoneCardsAsync(fixture, initialScan: false);
        var devices = composition.Devices;
        try
        {
            devices.AttachTools(new PhoneTools(new LaunchToolsTests.CaptureRunner(), "server"), new PresentationText(), fixture.Directory);
            runner.Rows = CardRunner.Usb;
            await devices.RefreshAsync();
            devices.SelectedDeviceChoice = Assert.Single(devices.ObservedDevices);
            var tools = devices.LaunchTools!;
            Assert.True(tools.CanLoad);
            tools.Load.Execute(null);
            tools.Chosen = Assert.Single(tools.Matches);
            tools.AppAudio = true;
            Assert.Equal("com.sample", tools.Selection?.AudioPackage);

            tools.Sound = false;
            var muted = Assert.IsType<LaunchChoice>(tools.Selection);
            Assert.Equal("com.sample", muted.AudioPackage);
            Assert.True(muted.StartMuted);
            Assert.True(LaunchSummary.PlaysAudio(muted.Apply(new()).Mirroring));
            tools.Preset = 2;
            tools.Preset = 0;
            Assert.False(tools.Sound);
            tools.Sound = true;
            Assert.Equal("com.sample", tools.Selection?.AudioPackage);

            tools.Sound = false;
            var entry = devices.SessionActions!;
            entry.SelectedLaunchProfile = Assert.Single(entry.ProfileChoices);
            await entry.MirrorAsync();
            // The test runtime has no source-matched filter. Never broaden muted capture.
            Assert.False(entry.HasOwnedSession);
            Assert.Null(host.Request);
            tools.AppAudio = false;
            await entry.MirrorAsync();
            Assert.True(entry.HasOwnedSession, entry.Status);
            Assert.NotNull(host.Request);
            Assert.True(host.Request.StartMuted);
            Assert.True(LaunchSummary.PlaysAudio(host.Request.Mirroring));
            Assert.Null(host.Request.AudioPackage);
            Assert.Null(tools.Chosen);
            Assert.True(tools.ShowRunningAppIcon);
            Assert.Equal("Музыка", tools.TargetLabel);
            Assert.True(await entry.StopAsync());
            Assert.True(tools.ShowScreenIcon);
            Assert.False(composition.HasDirtyGroups);
        }
        finally
        {
            devices.DisposeLive();
        }
    }

    [AvaloniaFact]
    public async Task MutedLaunchShowsItsOwnQuickSettingsAcrossSessionChanges()
    {
        using Fixture fixture = new();
        var scenario = await CreateWorkspaceAsync(fixture);
        var devices = scenario.Composition.Devices;
        var first = scenario.Workspace.Entries[0];
        devices.AttachSessionActions(first);
        first.SelectedLaunchProfile = first.ProfileChoices[0];
        devices.AttachTools(new PhoneTools(new LaunchToolsTests.CaptureRunner(), "server"), new PresentationText(), fixture.Directory);
        var tools = devices.LaunchTools!;
        try
        {
            tools.Preset = 2;
            Assert.False(tools.Sound);
            tools.Sound = true;
            Assert.Equal(0, tools.Preset);
            Assert.False(tools.HasSelection);

            tools.Preset = 1;
            tools.Sound = false;
            await first.MirrorAsync();
            Assert.True(first.HasOwnedSession, first.Status);
            var request = scenario.Hosts[0].Request;
            Assert.NotNull(request);
            Assert.True(request.StartMuted);
            Assert.True(LaunchSummary.PlaysAudio(request.Mirroring));
            Assert.False(tools.CanChangeSound);
            Assert.False(tools.HasSelection);
            Assert.False(tools.Sound);
            Assert.Equal(tools.Modes[1].Label, tools.PresetLabel);

            var second = scenario.Workspace.AddSession()!;
            devices.SelectSessionActions(second);
            Assert.True(tools.Sound);
            Assert.Equal(tools.Modes[0].Label, tools.PresetLabel);
            devices.SelectSessionActions(first);
            Assert.False(tools.Sound);
            Assert.Equal(tools.Modes[1].Label, tools.PresetLabel);

            Assert.True(await first.StopAsync());
            Assert.True(tools.Sound);
            Assert.False(scenario.Composition.HasDirtyGroups);
        }
        finally
        {
            await scenario.Workspace.ShutdownAsync();
            devices.DisposeLive();
        }
    }
}
