using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Infrastructure.NativeHost;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Core.Options;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.Adb;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed class LaunchToolsTests
{
    [Theory]
    [InlineData("no-audio")]
    [InlineData("no-audio-playback")]
    [InlineData("no-playback")]
    public void OneLaunchCanEnableAudioWithoutChangingSavedPlayback(string disabled)
    {
        ConfigurationV2 saved = new();
        saved.Mirroring.Options[disabled] = JsonSerializer.SerializeToElement(true);
        Assert.False(LaunchSummary.PlaysAudio(saved.Mirroring));
        var launch = new LaunchChoice(null, false, 0, Sound: true).Apply(saved);
        var result = OptionSelectionValidator.EvaluateForDesktop(launch.Mirroring);
        Assert.True(result.IsValid);
        Assert.True(LaunchSummary.PlaysAudio(launch.Mirroring));
        Assert.DoesNotContain("--" + disabled, result.Arguments);
        Assert.Equal(disabled == "no-playback", result.Arguments.Contains("--no-video-playback"));
        Assert.True(Assert.Single(saved.Mirroring.Options).Value.GetBoolean());
    }

    [Fact]
    public void QuickMuteKeepsThePlaybackPipelineAndDuplicationForLiveUnmute()
    {
        ConfigurationV2 saved = new();
        saved.Mirroring.Options["audio-source"] = JsonSerializer.SerializeToElement("playback");
        saved.Mirroring.Options["audio-dup"] = JsonSerializer.SerializeToElement(true);
        var launch = new LaunchChoice(null, false, 1, Sound: false).Apply(saved);
        var result = OptionSelectionValidator.EvaluateForDesktop(launch.Mirroring);
        Assert.True(result.IsValid);
        Assert.DoesNotContain("--no-audio", result.Arguments);
        Assert.Contains("--max-fps=60", result.Arguments);
        Assert.Contains("--audio-dup", result.Arguments);
        Assert.True(saved.Mirroring.Options["audio-dup"].GetBoolean());
        Assert.False(saved.Mirroring.Options.ContainsKey("no-audio"));
    }

    [Fact]
    public void FilteringRequiresTheMatchingBundledNativeRevision()
    {
        string sha = new('a', 40);
        Assert.True(DeviceSessionViewModel.SupportsAppAudio("2.0.0+" + sha, sha));
        Assert.False(DeviceSessionViewModel.SupportsAppAudio("2.0.0+" + sha, new string('b', 40)));
        Assert.False(DeviceSessionViewModel.SupportsAppAudio("2.0.0", sha));
        Assert.False(DeviceSessionViewModel.SupportsAppAudio(null, sha));
    }

    [Fact]
    public void AudioRestrictionAndTranslatedPanelReachOnlyTheSelectedLaunch()
    {
        const string package = "org.example.player";
        DeviceProfile profile = new() { Id = ProfileId.New(), UsbIdentity = new UsbSerial("TEST_USB") };
        ConfigurationV2 original = new() { Profiles = [profile] };
        original.Mirroring.Options["no-audio"] = JsonSerializer.SerializeToElement(true);
        var choice = new LaunchChoice(package, false, 0, AppAudio: true);
        var snapshot = choice.Apply(original);
        AdbDevice device = new("TEST_USB", AdbDeviceState.Device, null, AdbTransportKind.Usb, 42);
        NativeStartRequest? Prepare(ConfigurationV2 config, string? filter) =>
            NativeLaunchPreflight.Prepare(config, "revision", profile.Id, device, SessionId.New(), filter).Request;

        Assert.Null(Prepare(snapshot, "org.example.other"));
        Assert.Null(Prepare(original, package));
        string path = typeof(LaunchToolsTests).Assembly.Location;
        PresentationText language = new(new Dictionary<string, string> { ["panel.back"] = "Назад" });
        bool hideTools = true;
        MachineNativeHost host = new(path, path, path, panelLabels: () => language.PanelLabels(),
            hideMirrorToolsOnLaunch: () => hideTools);
        var filtered = host.CreateStartInfo(Assert.IsType<NativeStartRequest>(Prepare(snapshot, choice.AudioPackage)));
        Assert.Equal(package, filtered.Environment["SC_AUDIO_PACKAGE"]);
        Assert.Equal("Назад", filtered.Environment["SC_PANEL_back"]);
        Assert.Equal("1", filtered.Environment["SC_PANEL_START_HIDDEN"]);
        Assert.Contains("--audio-source=playback", filtered.ArgumentList);
        Assert.Contains("--require-audio", filtered.ArgumentList);
        Assert.DoesNotContain("--no-audio", filtered.ArgumentList);

        language = new();
        hideTools = false;
        var ordinary = host.CreateStartInfo(Assert.IsType<NativeStartRequest>(Prepare(original, null)));
        Assert.False(ordinary.Environment.ContainsKey("SC_AUDIO_PACKAGE"));
        Assert.Equal("Back", ordinary.Environment["SC_PANEL_back"]);
        Assert.False(ordinary.Environment.ContainsKey("SC_PANEL_START_HIDDEN"));
        Assert.Contains("--no-audio", ordinary.ArgumentList);
    }

    [Theory]
    [InlineData(0, "--start-app=org.example.player")]
    [InlineData(1, "--max-fps=60")]
    [InlineData(2, "--max-fps=30")]
    [InlineData(3, "--video-bit-rate=20M")]
    public void OneShotPresetPassesProductionOptionValidationAndDoesNotMutateSource(int preset, string expected)
    {
        ConfigurationV2 original = new();
        original.Mirroring.Options["video-buffer"] = JsonSerializer.SerializeToElement("250");
        var choice = new LaunchChoice("org.example.player", true, preset);
        var launch = choice.Apply(original);
        Assert.Equal(preset == 2, choice.StartMuted);
        Assert.True(LaunchSummary.PlaysAudio(launch.Mirroring));
        var result = OptionSelectionValidator.EvaluateForDesktop(launch.Mirroring);
        Assert.True(result.IsValid);
        Assert.Contains(expected, result.Arguments);
        Assert.Contains("--new-display", result.Arguments);
        Assert.Contains("--start-app=org.example.player", result.Arguments);
        Assert.Equal("250", Assert.Single(original.Mirroring.Options).Value.GetString());
        Assert.Equal(original.Mirroring.Reconnect, launch.Mirroring.Reconnect);
    }

    [Fact]
    public async Task CatalogIsBoundToOneTransportAndRemovesOnlyTheUploadedServer()
    {
        var runner = new CaptureRunner();
        var tools = new PhoneTools(runner, "server");
        var device = new AdbDevice("phone", AdbDeviceState.Device, null, AdbTransportKind.Usb, 42);
        var app = Assert.Single(await tools.ReadAppsAsync(device, TestContext.Current.CancellationToken));
        Assert.Equal("Музыка", app.Name);
        Assert.Equal(24 * 24 * 4, app.Pixels!.Length);
        Assert.Equal(3, runner.Commands.Count);
        Assert.All(runner.Commands, command => Assert.Equal(["-t", "42"], command.Take(2)));
        string jar = runner.Commands[0].Last();
        Assert.Contains("CLASSPATH=" + jar, runner.Commands[1]);
        Assert.Contains("list_apps=desktop", runner.Commands[1]);
        Assert.Equal(["shell", "rm", "-f", jar], runner.Commands[2].Skip(2));
    }

    [Theory]
    [InlineData("[server] APP1\tcom.sample\tYWJj\t")]
    [InlineData("[server] APP1\tcom.sample;\tYWJj\t\n[server] END1\t1")]
    [InlineData("[server] APP1\tcom.sample\tYWJj\tYQ==\n[server] END1\t1")]
    [InlineData("[server] END1\t3")]
    public void RejectsMalformedOrIncompleteCatalog(string output) =>
        Assert.Throws<InvalidDataException>(() => PhoneTools.Parse(output));

    [AvaloniaFact]
    public void CommandsFindActualMirroringOptionAndRespectLocalWindowScope()
    {
        var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, null, false), _ => { });
        var window = new MainWindow(shell) { Width = 660, Height = 460 };
        window.Show();
        try
        {
            var command = Assert.Single(window.BuildCommandIndex(shell), item => item.Label.EndsWith("--video-buffer", StringComparison.Ordinal));
            command.Execute();
            Assert.True(shell.IsSettingsSelected);
            Assert.Contains(shell.Settings.VisibleRows, row => row.Id == "video-buffer");
            window.KeyPress(Key.K, RawInputModifiers.Control, PhysicalKey.K, "k");
            var dialog = Assert.Single(window.OwnedWindows);
            Assert.Equal(shell.CommandsLabel, dialog.Title);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Empty(window.OwnedWindows);
        }
        finally
        {
            window.Close();
        }
    }

    internal sealed class CaptureRunner : IAdbProcessRunner
    {
        internal List<IReadOnlyList<string>> Commands { get; } = [];

        public Task<AdbProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout,
            CancellationToken cancellationToken, string? standardInput = null)
        {
            Commands.Add(arguments);
            var name = Convert.ToBase64String(Encoding.UTF8.GetBytes("Музыка"));
            var icon = Convert.ToBase64String(new byte[24 * 24 * 4]);
            string text = $"[server] APP1\tcom.sample\t{name}\t{icon}\n[server] END1\t1";
            return Task.FromResult(new AdbProcessResult(0, text, "", false));
        }
    }
}
