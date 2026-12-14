using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Desktop.Views;
using ScrcpySeamless.Infrastructure.Configuration;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

/// <summary>Protects detached profile editing, validation, and deliberate persistence.</summary>
public sealed class ProfilesViewModelTests
{
    /// <summary>Profile fields reflow into one reachable column in a compact window.</summary>
    [AvaloniaFact]
    public void ProfileEditorReflowsAtCompactWidth()
    {
        ProfilesViewModel editor = new(new PresentationText());
        editor.BeginNewProfile();
        ProfilesView view = new() { DataContext = editor };
        Window window = new() { Width = 520, Height = 500, Content = view };

        try
        {
            window.Show();
            window.UpdateLayout();

            Grid fields = Assert.IsType<Grid>(view.FindControl<Grid>("ProfileFields"));
            TextBlock hint = Assert.IsType<TextBlock>(view.FindControl<TextBlock>("TransportHint"));
            ComboBox modes = Assert.IsType<ComboBox>(view.FindControl<ComboBox>("ConnectionMode"));
            Assert.Equal(3, modes.ItemCount);
            Assert.Equal(0, modes.SelectedIndex);
            Assert.Equal(editor.TransportHint, hint.Text);
            modes.SelectedIndex = 1;
            window.UpdateLayout();
            Assert.Equal(editor.TransportHint, hint.Text);
            Assert.Equal(editor.TransportChoices[1], editor.SelectedTransport);
            Assert.Single(fields.ColumnDefinitions);
            Assert.Equal(0, Grid.GetRow(view.FindControl<StackPanel>("AliasField")!));
            Assert.Equal(1, Grid.GetRow(view.FindControl<StackPanel>("UsbField")!));
            Assert.Equal(2, Grid.GetRow(view.FindControl<StackPanel>("ConnectionField")!));
            Assert.Equal(3, Grid.GetRow(view.FindControl<StackPanel>("TransportField")!));
            Assert.Equal(4, Grid.GetRow(hint));
            Expander details = view.FindControl<Expander>("ProfileDetails")!;
            Assert.False(details.IsExpanded);
            details.IsExpanded = true;
            window.UpdateLayout();
            Assert.True(view.FindControl<StackPanel>("MdnsField")!.IsEffectivelyVisible);
            Assert.True(view.FindControl<StackPanel>("PairingField")!.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData(TransportPreference.Automatic, true)]
    [InlineData(TransportPreference.Usb, false)]
    [InlineData(TransportPreference.Network, false)]
    [InlineData(TransportPreference.Automatic, false)]
    [InlineData(TransportPreference.Network, true)]
    public async Task EditingAnAliasKeepsLegacyPolicyUntilModeIsChosen(TransportPreference preference, bool switching)
    {
        string path = Directory.CreateTempSubdirectory("seamless-mode-").FullName;

        try
        {
            VersionedConfigurationStore store = new(Path.Combine(path, "configuration.v2.json"));
            DeviceProfile profile = new()
            {
                Id = ProfileId.New(),
                UsbIdentity = new UsbSerial("TEST_USB"),
                ConnectionEndpoint = NetworkEndpoint.Parse("test.local:5555"),
                Connection = new ConnectionPreferences { PreferredTransport = preference, AllowFallback = switching },
            };
            var token = TestContext.Current.CancellationToken;
            Assert.Equal(ConfigurationCommitStatus.Committed, store.Commit(null,
                new ConfigurationV2 { Profiles = [profile] }, token).Status);
            ConfigurationEditSession session = new(store);
            await session.LoadAsync(token);
            ProfilesViewModel editor = new(new PresentationText(), session);
            editor.SelectedProfile = Assert.Single(editor.Profiles);
            Assert.Equal(switching, editor.SelectedTransport is not null);
            editor.Alias = "Edited";
            Assert.Equal(ConfigurationSessionApplyStatus.Applied, (await editor.ApplyAsync(token))?.Status);
            var prior = Assert.Single(session.Baseline!.Profiles).Connection;
            Assert.Equal(preference, prior.PreferredTransport);
            Assert.Equal(switching, prior.AllowFallback);

            foreach (var choice in editor.TransportChoices.Reverse())
            {
                editor.SelectedTransport = choice;
                Assert.Equal(ConfigurationSessionApplyStatus.Applied, (await editor.ApplyAsync(token))?.Status);
                ConfigurationEditSession reopened = new(store);
                await reopened.LoadAsync(token);
                var saved = Assert.Single(reopened.Baseline!.Profiles);
                Assert.Equal(choice.Value, saved.Connection.PreferredTransport);
                Assert.Equal(choice.Value == TransportPreference.Automatic, saved.Connection.AllowFallback);
                Assert.Equal("TEST_USB", saved.UsbIdentity?.Value);
                Assert.Equal("test.local:5555", saved.ConnectionEndpoint?.ToString());
            }
        }
        finally
        {
            Directory.Delete(path, true);
        }
    }

    [Theory]
    [InlineData(TransportPreference.UsbOnly, "profiles.transport.missingUsb")]
    [InlineData(TransportPreference.NetworkOnly, "profiles.transport.missingNetwork")]
    public void StrictModeRequiresItsOwnIdentity(TransportPreference mode, string message)
    {
        PresentationText text = new();
        ProfilesViewModel editor = new(text);
        editor.BeginNewProfile();
        editor.UsbSerial = mode == TransportPreference.NetworkOnly ? "TEST_USB" : "";
        editor.ConnectionEndpoint = mode == TransportPreference.UsbOnly ? "example.test:5555" : "";
        editor.SelectedTransport = editor.TransportChoices.Single(item => item.Value == mode);
        Assert.False(editor.TrySaveToDraft());
        Assert.Equal(text.Get(message), editor.ValidationMessage);
        editor.UsbSerial = "TEST_USB";
        editor.MdnsService = "test._adb-tls-connect._tcp";
        Assert.True(editor.TrySaveToDraft());
    }

    [Fact]
    public async Task SaveChangesIncludesVisibleFieldsAndEditingAgainClearsSuccess()
    {
        string directory = Directory.CreateTempSubdirectory("seamless-profile-save-").FullName;

        try
        {
            ConfigurationEditSession session = new(new VersionedConfigurationStore(Path.Combine(directory, "configuration.v2.json")));
            await session.LoadAsync(TestContext.Current.CancellationToken);
            ProfilesViewModel editor = new(new PresentationText(), session);
            Assert.True(editor.ShowEmptyHint);
            editor.BeginNewProfile();
            Assert.False(editor.ShowEmptyHint);
            Assert.True(editor.NeedsConnection);
            Assert.True(editor.CanApply);
            editor.UsbSerial = "SYNTHETIC_SERIAL";
            Assert.False(editor.NeedsConnection);
            Assert.True(editor.CanApply);
            Assert.Equal(ConfigurationSessionApplyStatus.Applied,
                (await editor.ApplyAsync(TestContext.Current.CancellationToken))?.Status);
            Assert.Equal("SYNTHETIC_SERIAL", Assert.Single(session.Baseline!.Profiles).UsbIdentity?.Value);
            Assert.NotNull(editor.StatusMessage);
            editor.Alias = "Edited name";
            Assert.Null(editor.StatusMessage);
            Assert.True(editor.HasUnstagedChanges);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ProfileButtonsDiscardOnlyTheirOwnScopeAndKeepGlobalOptions()
    {
        string root = Directory.CreateTempSubdirectory("seamless-profile-actions-").FullName;
        DesktopLaunchOptions options = new(false, AppTheme.System, null, false,
            StorageMode: DesktopStorageMode.Development, DevelopmentDataDirectory: root);
        var composition = NormalDesktopFactory.Create(options, _ => { }, _ => { }, requested => requested);
        await composition.InitializeAsync(TestContext.Current.CancellationToken);
        ProfilesViewModel editor = composition.Profiles;
        editor.BeginNewProfile();
        editor.Alias = "Original";
        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await editor.ApplyAsync(TestContext.Current.CancellationToken))?.Status);
        string? revision = composition.Configuration.Revision;
        composition.Settings.SearchText = "max-size";
        var size = Assert.Single(composition.Settings.VisibleRows);
        size.TextValue = "1024";
        bool reconnect = !composition.Configuration.Reconnect;
        composition.Configuration.Reconnect = reconnect;
        editor.Alias = "Staged";
        Assert.True(editor.TrySaveToDraft());
        editor.Alias = "Unstaged";
        ProfilesView view = new() { DataContext = editor };
        Window window = new() { Width = 450, Height = 500, Content = view };

        try
        {
            window.Show();
            window.UpdateLayout();
            Button FindButton(string id) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == id);
            var current = FindButton("profiles.cancelEditor");
            var all = FindButton("profiles.cancelConfiguration");
            current.Command!.Execute(null);
            Assert.Equal("Staged", editor.Alias);
            Assert.True(all.IsEffectivelyEnabled);
            all.Command!.Execute(null);
            Assert.Equal("Original", editor.Alias);
            Assert.Equal("1024", size.TextValue);
            Assert.Equal("1024", composition.Configuration.Draft!.Mirroring.Options["max-size"].GetString());
            Assert.Equal(reconnect, composition.Configuration.Reconnect);
            Assert.True(composition.Configuration.IsDirty);
            Assert.Equal(revision, composition.Configuration.Revision);
            Assert.False(all.IsEffectivelyEnabled);
            Assert.NotEqual(current.Content, all.Content);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Invalid endpoint text remains visible and blocks staging until corrected.</summary>
    [Fact]
    public void PreviewEditorRetainsInvalidInputAndStableProfileIdentity()
    {
        ProfilesViewModel editor = new(new PresentationText());
        editor.BeginNewProfile();
        string? profileId = editor.EditingId;

        editor.Alias = "Sample phone";
        editor.ConnectionEndpoint = "invalid-endpoint";

        Assert.True(editor.IsPreview);
        Assert.Equal("invalid-endpoint", editor.ConnectionEndpoint);
        Assert.True(editor.HasValidation);
        Assert.False(editor.CanSaveDraft);
        Assert.False(editor.TrySaveToDraft());
        Assert.Empty(editor.Profiles);

        editor.ConnectionEndpoint = "example.test:5555";
        editor.PairingEndpoint = "example.test:5555";
        Assert.True(editor.HasValidation);
        Assert.Equal(new PresentationText().Get("profiles.validation.sameAddress"), editor.ValidationMessage);
        Assert.False(editor.TrySaveToDraft());

        editor.PairingEndpoint = "example.test:37123";
        editor.SelectedTransport = editor.TransportChoices.Single(choice =>
            choice.Value == ScrcpySeamless.Core.Configuration.TransportPreference.NetworkOnly);

        Assert.True(editor.TrySaveToDraft());
        Assert.Equal(profileId, Assert.Single(editor.Profiles).Id.ToString());
        Assert.False(editor.CanApply);

        editor.Alias = "Unstaged name";
        editor.CancelEditorChanges();
        Assert.Equal("Sample phone", editor.Alias);
        Assert.Equal(profileId, editor.EditingId);

        editor.ConfirmDeleteCommand.Execute(null);
        Assert.Single(editor.Profiles);
        editor.RequestDeleteCommand.Execute(null);
        Assert.True(editor.DeleteConfirmationVisible);
        editor.ConfirmDeleteCommand.Execute(null);
        Assert.Empty(editor.Profiles);
    }

    /// <summary>Staging a profile leaves disk untouched until revision-aware Apply succeeds.</summary>
    [Fact]
    public async Task SavedProfileNeedsExplicitApplyAndCancelRestoresBaseline()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"seamless-profile-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "configuration.v2.json");

        try
        {
            ConfigurationEditSession session = new(new VersionedConfigurationStore(path));
            Assert.Equal(ConfigurationSessionLoadStatus.Missing,
                (await session.LoadAsync(TestContext.Current.CancellationToken)).Status);
            ProfilesViewModel editor = new(new PresentationText(), session);

            editor.BeginNewProfile();
            editor.Alias = "Offline profile";
            Assert.True(editor.TrySaveToDraft());
            Assert.True(editor.IsDirty);
            Assert.True(editor.CanApply);
            Assert.False(File.Exists(path));

            editor.Cancel();
            Assert.Empty(editor.Profiles);
            Assert.False(session.IsDirty);
            Assert.False(File.Exists(path));

            editor.BeginNewProfile();
            editor.UsbSerial = "SYNTHETIC_SERIAL";
            Assert.True(editor.TrySaveToDraft());
            Assert.Equal(ConfigurationSessionApplyStatus.Applied,
                (await editor.ApplyAsync(TestContext.Current.CancellationToken))?.Status);
            Assert.True(File.Exists(path));
            Assert.False(editor.IsDirty);
            Assert.Single(session.Baseline!.Profiles);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
