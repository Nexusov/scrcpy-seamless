using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ScrcpySeamless.Core.Adb;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Core.Options;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.Adb;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed class LaunchToolsTests
{
    [Theory]
    [InlineData(0, "--start-app=org.example.player")]
    [InlineData(1, "--max-fps=60")]
    [InlineData(2, "--no-audio")]
    [InlineData(3, "--video-bit-rate=20M")]
    public void OneShotPresetPassesProductionOptionValidationAndDoesNotMutateSource(int preset, string expected)
    {
        ConfigurationV2 original = new();
        original.Mirroring.Options["video-buffer"] = JsonSerializer.SerializeToElement("250");
        var launch = new LaunchChoice("org.example.player", true, preset).Apply(original);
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

    private sealed class CaptureRunner : IAdbProcessRunner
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
