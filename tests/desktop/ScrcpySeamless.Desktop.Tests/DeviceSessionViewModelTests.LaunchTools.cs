using Avalonia.Headless.XUnit;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.Adb;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed partial class DeviceSessionViewModelTests
{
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
            Assert.Null(muted.AudioPackage);
            Assert.True(muted.Apply(new()).Mirroring.Options["no-audio"].GetBoolean());
            tools.Preset = 2;
            tools.Preset = 0;
            Assert.False(tools.Sound);
            tools.Sound = true;
            Assert.Equal("com.sample", tools.Selection?.AudioPackage);

            tools.Sound = false;
            var entry = devices.SessionActions!;
            entry.SelectedLaunchProfile = Assert.Single(entry.ProfileChoices);
            await entry.MirrorAsync();
            Assert.True(entry.HasOwnedSession, entry.Status);
            Assert.NotNull(host.Request);
            Assert.True(host.Request.Mirroring.Options["no-audio"].GetBoolean());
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
            Assert.True(request.Mirroring.Options["no-audio"].GetBoolean());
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
