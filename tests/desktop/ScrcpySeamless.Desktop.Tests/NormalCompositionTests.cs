using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Desktop;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.Configuration;
using ScrcpySeamless.Infrastructure.NativeProtocol;
using ScrcpySeamless.Infrastructure.Runtime;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

/// <summary>Exercises the selected DEV root through real Desktop composition and restart.</summary>
public sealed class NormalCompositionTests
{
    [AvaloniaTheory]
    [InlineData(true, 660)]
    [InlineData(false, 1080)]
    public async Task SidebarTogglesTheRenderedThemeWithoutCommittingPreferences(bool dark, int width)
    {
        using TemporaryDataRoot root = new();
        var composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        MainWindow window = new(composition.Shell)
        {
            Width = width,
            Height = 460,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.Show();
        try
        {
            window.UpdateLayout();
            var toggle = Assert.IsType<Button>(window.FindControl<Button>("ToggleThemeButton"));
            var language = Assert.IsType<Button>(window.FindControl<Button>("LanguageButton"));
            Assert.Equal(AppTheme.System, composition.Shell.SelectedTheme.Theme);
            Assert.False(composition.Preferences.IsDirty);
            Assert.True(language.IsEffectivelyVisible && toggle.IsEffectivelyVisible);
            Assert.True(composition.Shell.IsSidebarCompact
                ? toggle.Bounds.Top >= language.Bounds.Bottom
                : toggle.Bounds.Left >= language.Bounds.Right);
            Assert.Equal(dark, window.FindControl<PathIcon>("SunGlyph")!.IsEffectivelyVisible);
            Assert.Equal(!dark, window.FindControl<PathIcon>("MoonGlyph")!.IsEffectivelyVisible);
            Assert.True(toggle.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(dark ? DesktopTheme.Light : DesktopTheme.Dark, composition.Preferences.Theme);
            Assert.True(composition.Preferences.IsDirty);
            Assert.False(File.Exists(composition.DataPaths.DesktopPreferencesFile));
            composition.Preferences.ThemeIndex = (int)DesktopTheme.System;
            Assert.Equal(AppTheme.System, composition.Shell.SelectedTheme.Theme);
            Assert.False(composition.Preferences.IsDirty);
        }
        finally
        {
            window.Close();
            await composition.Preferences.Languages!.CloseAsync();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateFailureKeepsEditorsLockedUntilTheShutdownDecision(bool failBeforeShutdown)
    {
        using TemporaryDataRoot root = new();
        var composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        var window = new ScriptedCloseWindow(composition.Shell);
        bool settled = false;
        window.AttachNormalComposition(composition, () => { settled = true; return Task.CompletedTask; });
        window.Show();
        var armed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(window.RequestPortableUpdate(new PortableUpdateHandoff(async () =>
        {
            armed.SetResult();
            await release.Task;

            if (failBeforeShutdown)
            {
                throw new IOException();
            }
        }, () => throw new IOException(), () => cancelled.SetResult())));

        await armed.Task.WaitAsync(TestContext.Current.CancellationToken);
        bool editable = window.IsEnabled;
        release.SetResult();
        await cancelled.Task.WaitAsync(TestContext.Current.CancellationToken);
        bool remainedOpen = window.IsVisible;
        bool reachedShutdown = settled;

        if (remainedOpen)
        {
            window.Close();
        }

        Assert.False(editable);
        Assert.True(window.UpdateErrorShown);
        Assert.Equal(failBeforeShutdown, remainedOpen);
        Assert.Equal(!failBeforeShutdown, reachedShutdown);
    }

    [AvaloniaFact]
    public async Task UnsupportedOptionCanBeRemovedExplicitlyAndCancelledWithoutLosingOtherSettings()
    {
        using TemporaryDataRoot root = new();
        var composition = Create(root.Path);
        var store = new VersionedConfigurationStore(composition.DataPaths.ConfigurationFile);
        var configuration = new ConfigurationV2
        {
            Mirroring = new()
            {
                Reconnect = false,
                Options = new()
                {
                    ["future-option"] = JsonSerializer.SerializeToElement("not-for-display"),
                    ["max-size"] = JsonSerializer.SerializeToElement("010"),
                },
            },
        };
        Assert.Equal(ConfigurationCommitStatus.Committed, store.Commit(null, configuration, default).Status);
        await composition.InitializeAsync(default);
        var window = new MainWindow(composition.Shell) { Width = 800, Height = 510 };

        try
        {
            window.Show();

            void RemoveUnsupportedOption()
            {
                window.UpdateLayout();
                var button = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button =>
                    Avalonia.Automation.AutomationProperties.GetName(button)?.Contains("future-option") == true);
                Assert.True(button.Focus());
                Assert.DoesNotContain("not-for-display", Avalonia.Automation.AutomationProperties.GetName(button));
                button.Command!.Execute(null);
                Assert.DoesNotContain("future-option", composition.Settings.DraftValues.Keys);
            }

            RemoveUnsupportedOption();
            composition.Configuration.CancelChanges();
            Assert.Equal("not-for-display", composition.Settings.DraftValues["future-option"].GetString());
            RemoveUnsupportedOption();
            Assert.False(composition.Configuration.Reconnect);
            composition.Configuration.Reconnect = true;
            Assert.Equal(ConfigurationSessionApplyStatus.Applied, (await composition.Configuration.ApplyAsync(default)).Status);
            var restarted = Create(root.Path);
            await restarted.InitializeAsync(default);
            Assert.True(restarted.Configuration.Reconnect);
            Assert.Equal("010", Assert.Single(restarted.Settings.DraftValues).Value.GetString());
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Missing files remain absent until each independent save group is deliberately applied.</summary>
    [AvaloniaFact]
    public async Task NormalSettingsPersistAcrossFreshCompositionWithoutEagerWrites()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition first = Create(root.Path);
        await first.InitializeAsync(CancellationToken.None);
        Assert.False(File.Exists(first.DataPaths.ConfigurationFile));
        Assert.False(File.Exists(first.DataPaths.DesktopPreferencesFile));
        Assert.Equal(ConfigurationWorkspaceStatus.Missing, first.Configuration.Status);

        first.Settings.SearchText = "max-size";
        OptionRowViewModel row = Assert.Single(first.Settings.VisibleRows);
        row.TextValue = "010";
        first.Profiles.BeginNewProfile();
        first.Profiles.Alias = "Synthetic saved profile";
        first.Profiles.UsbSerial = "synthetic-usb";
        Assert.True(first.Profiles.TrySaveToDraft());
        string profileId = Assert.Single(first.Profiles.Profiles).Id.ToString();
        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await first.Configuration.ApplyAsync(CancellationToken.None)).Status);
        first.Preferences.Theme = DesktopTheme.Dark;
        first.Preferences.ScalePercent = 125;
        Assert.True(await first.Preferences.ApplyAsync(CancellationToken.None));

        byte[] configurationBytes = await File.ReadAllBytesAsync(first.DataPaths.ConfigurationFile);
        byte[] preferenceBytes = await File.ReadAllBytesAsync(first.DataPaths.DesktopPreferencesFile);
        NormalDesktopComposition restarted = Create(root.Path);
        await restarted.InitializeAsync(CancellationToken.None);
        Assert.Equal(ConfigurationWorkspaceStatus.Ready, restarted.Configuration.Status);
        Assert.Equal("010", restarted.Configuration.Draft!.Mirroring.Options["max-size"].GetString());
        Assert.Equal(profileId, Assert.Single(restarted.Profiles.Profiles).Id.ToString());
        Assert.Equal(DesktopTheme.Dark, restarted.Preferences.Theme);
        Assert.Equal(125, restarted.Preferences.ScalePercent);

        restarted.Settings.SearchText = "audio";
        restarted.Configuration.CancelChanges();
        restarted.Preferences.CancelChanges();
        Assert.Equal(configurationBytes, await File.ReadAllBytesAsync(first.DataPaths.ConfigurationFile));
        Assert.Equal(preferenceBytes, await File.ReadAllBytesAsync(first.DataPaths.DesktopPreferencesFile));
    }

    /// <summary>An invalid device runtime leaves the committed local Settings readable without attaching live services.</summary>
    [AvaloniaFact]
    public async Task InvalidRuntimeKeepsLocalSettingsAvailableAndBytesUnchanged()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition saved = Create(root.Path);
        await saved.InitializeAsync(CancellationToken.None);
        saved.Settings.SearchText = "max-size";
        Assert.Single(saved.Settings.VisibleRows).TextValue = "1024";
        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await saved.Configuration.ApplyAsync(CancellationToken.None)).Status);
        byte[] configurationBytes = await File.ReadAllBytesAsync(saved.DataPaths.ConfigurationFile);

        string runtimeDirectory = Path.Combine(root.Path, "synthetic-runtime");
        Directory.CreateDirectory(runtimeDirectory);
        string manifestPath = Path.Combine(runtimeDirectory, "runtime-dev-manifest.json");
        byte[] manifestBytes = System.Text.Encoding.UTF8.GetBytes(
            """{"SchemaVersion":1,"SourceSha":null,"NativeSourceFingerprint":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","ServerSourceFingerprint":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","Files":{},"Origins":{}}""");
        await File.WriteAllBytesAsync(manifestPath, manifestBytes);
        DesktopLaunchOptions options = new(false, AppTheme.System, null, true,
            StorageMode: DesktopStorageMode.Development, DevelopmentDataDirectory: root.Path,
            DeviceRuntimeDirectory: runtimeDirectory);

        NormalDesktopComposition composition = NormalDesktopFactory.Create(options,
            _ => { }, _ => { }, requested => requested);
        await composition.InitializeAsync(CancellationToken.None);

        Assert.False(composition.Devices.IsLiveEnabled);
        Assert.Contains("InvalidManifest", composition.DeviceSession!.Status);
        Assert.Equal(ConfigurationWorkspaceStatus.Ready, composition.Configuration.Status);
        composition.Settings.SearchText = "max-size";
        Assert.Equal("1024", Assert.Single(composition.Settings.VisibleRows).TextValue);
        Assert.Equal(configurationBytes, await File.ReadAllBytesAsync(saved.DataPaths.ConfigurationFile));
        Assert.Equal(manifestBytes, await File.ReadAllBytesAsync(manifestPath));
    }

    /// <summary>A compatible explicit DEV bundle selects the machine host without starting its synthetic files.</summary>
    [AvaloniaFact]
    public async Task CompatibleDeviceRuntimeSelectsMachineHostWithoutLaunching()
    {
        using TemporaryDataRoot root = new();
        string runtimeDirectory = CreateSyntheticRuntime(root.Path, machineCompatible: true);
        DesktopLaunchOptions options = new(false, AppTheme.System, null, true,
            StorageMode: DesktopStorageMode.Development, DevelopmentDataDirectory: root.Path,
            DeviceRuntimeDirectory: runtimeDirectory);

        NormalDesktopComposition composition = NormalDesktopFactory.Create(options,
            _ => { }, _ => { }, requested => requested);
        await composition.InitializeAsync(CancellationToken.None);

        Assert.Equal("MachineNativeHost", composition.DeviceSession!.NativeHostName);
        Assert.Equal("Native host: machine IPC.", composition.DeviceSession.HostModeStatus);
        Assert.False(composition.DeviceSession.HasOwnedSession);
        Assert.True(composition.Configuration.CanEdit);
        Assert.False(File.Exists(composition.DataPaths.ConfigurationFile));
    }

    /// <summary>A hash-valid old runtime remains usable only through its older Desktop, not a silent 6C fallback.</summary>
    [AvaloniaFact]
    public async Task OldRuntimeCannotSelectLegacyHostInDeviceEnabledComposition()
    {
        using TemporaryDataRoot root = new();
        string runtimeDirectory = CreateSyntheticRuntime(root.Path, machineCompatible: false);
        DesktopLaunchOptions options = new(false, AppTheme.System, null, true,
            StorageMode: DesktopStorageMode.Development, DevelopmentDataDirectory: root.Path,
            DeviceRuntimeDirectory: runtimeDirectory);

        NormalDesktopComposition composition = NormalDesktopFactory.Create(options,
            _ => { }, _ => { }, requested => requested);
        await composition.InitializeAsync(CancellationToken.None);

        Assert.Equal("Unavailable", composition.DeviceSession!.NativeHostName);
        Assert.Equal("Native host: unavailable.", composition.DeviceSession.HostModeStatus);
        Assert.Contains(nameof(RuntimeBundleStatus.IncompatibleMachineContract), composition.DeviceSession.Status);
        Assert.Contains("matching version", composition.DeviceSession.Status);
        Assert.False(composition.Devices.IsLiveEnabled);
        Assert.True(composition.Configuration.CanEdit);
    }

    /// <summary>Two Desktop writers retain a stale draft instead of losing an earlier commit.</summary>
    [AvaloniaFact]
    public async Task NormalCompositionReportsRevisionConflict()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition first = Create(root.Path);
        NormalDesktopComposition second = Create(root.Path);
        await first.InitializeAsync(CancellationToken.None);
        await second.InitializeAsync(CancellationToken.None);
        first.Settings.SearchText = "max-size";
        Assert.Single(first.Settings.VisibleRows).TextValue = "1024";
        second.Settings.SearchText = "max-size";
        Assert.Single(second.Settings.VisibleRows).TextValue = "2048";

        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await first.Configuration.ApplyAsync(CancellationToken.None)).Status);
        Assert.Equal(ConfigurationSessionApplyStatus.RevisionConflict,
            (await second.Configuration.ApplyAsync(CancellationToken.None)).Status);
        Assert.True(second.Configuration.IsDirty);
        Assert.Equal("2048", second.Configuration.Draft!.Mirroring.Options["max-size"].GetString());
    }

    /// <summary>Profile actions save and cancel the same configuration group as option edits.</summary>
    [AvaloniaFact]
    public async Task ProfileActionsShareOptionDraftAndBaseline()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Profiles.BeginNewProfile();
        composition.Profiles.Alias = "Saved synthetic profile";
        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await composition.Profiles.ApplyAsync(CancellationToken.None))?.Status);
        Assert.Single(composition.Configuration.Draft!.Profiles);

        composition.Settings.SearchText = "max-size";
        Assert.Single(composition.Settings.VisibleRows).TextValue = "1024";
        Assert.True(composition.Configuration.IsDirty);
        composition.Profiles.Cancel();
        Assert.False(composition.Configuration.IsDirty);
        Assert.Empty(composition.Configuration.Draft.Mirroring.Options);
        Assert.Single(composition.Configuration.Draft.Profiles);
    }

    /// <summary>An invalid external replacement supersedes an earlier successful Apply message.</summary>
    [AvaloniaFact]
    public async Task ExplicitReloadShowsCurrentInvalidAuthority()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Settings.SearchText = "max-size";
        Assert.Single(composition.Settings.VisibleRows).TextValue = "1024";
        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await composition.Configuration.ApplyAsync(CancellationToken.None)).Status);
        File.WriteAllText(composition.DataPaths.ConfigurationFile, "{invalid synthetic document");

        await composition.Configuration.LoadAsync(CancellationToken.None);

        Assert.Equal(ConfigurationWorkspaceStatus.Invalid, composition.Configuration.Status);
        Assert.Contains("invalid", composition.Settings.ConfigurationStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(composition.Configuration.CanEdit);
        ScrcpySeamless.Desktop.Views.SettingsView view = new() { DataContext = composition.Settings };
        Window window = new() { Content = view };

        try
        {
            window.Show();
            TextBlock status = view.FindControl<TextBlock>("SettingsConfigurationStatus")!;
            Assert.Contains(composition.DataPaths.ConfigurationFile, status.Text);
            Assert.Equal(status.Text, ToolTip.GetTip(status));
            Assert.Equal(status.Text, Avalonia.Automation.AutomationProperties.GetHelpText(status));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>An invalid authority can be retried with an explicitly labelled discard after repair.</summary>
    [AvaloniaFact]
    public async Task InvalidReloadCanRecoverWithoutTrappingTheDirtyDraft()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Settings.SearchText = "max-size";
        Assert.Single(composition.Settings.VisibleRows).TextValue = "1024";
        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await composition.Configuration.ApplyAsync(CancellationToken.None)).Status);
        byte[] savedBytes = await File.ReadAllBytesAsync(composition.DataPaths.ConfigurationFile);

        Assert.Single(composition.Settings.VisibleRows).TextValue = "2048";
        await File.WriteAllTextAsync(composition.DataPaths.ConfigurationFile, "{invalid synthetic document");
        Assert.Equal(ConfigurationSessionLoadStatus.Invalid,
            (await composition.Configuration.LoadAsync(CancellationToken.None)).Status);
        Assert.True(composition.Configuration.RequiresReload);
        Assert.True(composition.Configuration.IsDirty);
        Assert.True(composition.Configuration.ReloadCommand.CanExecute(null));
        Assert.Equal("Discard edits and reload", composition.Settings.ConfigurationReloadLabel);

        await File.WriteAllBytesAsync(composition.DataPaths.ConfigurationFile, savedBytes);
        TaskCompletionSource reloaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        composition.Configuration.DraftReplaced += () => reloaded.TrySetResult();
        composition.Configuration.ReloadCommand.Execute(null);
        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(ConfigurationWorkspaceStatus.Ready, composition.Configuration.Status);
        Assert.False(composition.Configuration.IsDirty);
        Assert.Equal("1024", composition.Configuration.Draft!.Mirroring.Options["max-size"].GetString());
    }

    /// <summary>Migration preparation refuses valid and invalid unstaged profile work.</summary>
    [AvaloniaFact]
    public async Task MigrationPreparationPreservesPendingProfileEditor()
    {
        using TemporaryDataRoot root = new();
        string legacyDirectory = CreateSyntheticLegacySource(root.Path);
        string legacyFile = Path.Combine(legacyDirectory, "phone.json");
        byte[] legacyBytes = await File.ReadAllBytesAsync(legacyFile);
        NormalDesktopComposition composition = Create(root.Path, legacyDirectory);
        await composition.InitializeAsync(CancellationToken.None);
        ScriptedCloseWindow window = new(composition.Shell)
        {
            NextDecision = ScriptedCloseWindow.Decision.DiscardAndClose,
        };
        window.AttachNormalComposition(composition);
        window.Show();

        try
        {
            composition.Shell.ShowProfiles();
            composition.Profiles.BeginNewProfile();
            composition.Profiles.Alias = "Pending synthetic profile";
            composition.Profiles.UsbSerial = "SYNTHETIC_PENDING";
            await AssertMigrationPreparationBlocked(composition, legacyFile, legacyBytes);
            composition.Profiles.CancelEditorChanges();

            composition.Profiles.BeginNewProfile();
            composition.Profiles.ConnectionEndpoint = "invalid-endpoint";
            Assert.True(composition.Profiles.HasValidation);
            await AssertMigrationPreparationBlocked(composition, legacyFile, legacyBytes);
            composition.Profiles.CancelEditorChanges();

            Assert.True(composition.Configuration.PrepareMigrationCommand.CanExecute(null));
            Assert.Equal(LegacyMigrationStatus.Ready,
                (await composition.Configuration.PrepareMigrationAsync(CancellationToken.None)).Status);
            Assert.Equal(LegacyMigrationStatus.Migrated,
                (await composition.Configuration.CommitMigrationAsync(CancellationToken.None)).Status);
            Assert.Equal(legacyBytes, await File.ReadAllBytesAsync(legacyFile));
            Assert.True(File.Exists(composition.DataPaths.ConfigurationFile));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A prepared migration cannot replace a later valid or invalid profile editor buffer.</summary>
    [AvaloniaFact]
    public async Task MigrationConfirmationPreservesPendingProfileEditor()
    {
        using TemporaryDataRoot root = new();
        string legacyDirectory = CreateSyntheticLegacySource(root.Path);
        string legacyFile = Path.Combine(legacyDirectory, "phone.json");
        byte[] legacyBytes = await File.ReadAllBytesAsync(legacyFile);
        NormalDesktopComposition composition = Create(root.Path, legacyDirectory);
        await composition.InitializeAsync(CancellationToken.None);
        ScriptedCloseWindow window = new(composition.Shell)
        {
            NextDecision = ScriptedCloseWindow.Decision.DiscardAndClose,
        };
        window.AttachNormalComposition(composition);
        window.Show();

        try
        {
            Assert.Equal(LegacyMigrationStatus.Ready,
                (await composition.Configuration.PrepareMigrationAsync(CancellationToken.None)).Status);
            Assert.True(composition.Configuration.HasPreparedMigration);
            composition.Shell.ShowProfiles();

            composition.Profiles.BeginNewProfile();
            composition.Profiles.Alias = "Pending synthetic profile";
            composition.Profiles.UsbSerial = "SYNTHETIC_PENDING";
            await AssertMigrationConfirmationBlocked(composition, legacyFile, legacyBytes);
            composition.Profiles.CancelEditorChanges();

            composition.Profiles.BeginNewProfile();
            composition.Profiles.ConnectionEndpoint = "invalid-endpoint";
            Assert.True(composition.Profiles.HasValidation);
            await AssertMigrationConfirmationBlocked(composition, legacyFile, legacyBytes);
            composition.Profiles.CancelEditorChanges();

            Assert.True(composition.Configuration.CommitMigrationCommand.CanExecute(null));
            Assert.Equal(LegacyMigrationStatus.Migrated,
                (await composition.Configuration.CommitMigrationAsync(CancellationToken.None)).Status);
            Assert.Equal(legacyBytes, await File.ReadAllBytesAsync(legacyFile));
            Assert.True(File.Exists(composition.DataPaths.ConfigurationFile));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Settings actions cannot replace or omit an unstaged profile editor buffer.</summary>
    [AvaloniaFact]
    public async Task SettingsCommandsPreservePendingProfileEdits()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Profiles.BeginNewProfile();
        composition.Profiles.Alias = "Saved profile";
        composition.Profiles.UsbSerial = "SYNTHETIC_SERIAL";
        Assert.True(composition.Profiles.TrySaveToDraft());
        Assert.Equal(ConfigurationSessionApplyStatus.Applied,
            (await composition.Configuration.ApplyAsync(CancellationToken.None)).Status);

        string profileId = composition.Profiles.EditingId!;
        composition.Profiles.Alias = "Pending name";
        Assert.True(composition.Profiles.HasUnstagedChanges);
        Assert.False(composition.Configuration.ReloadCommand.CanExecute(null));
        Assert.False(composition.Configuration.ApplyCommand.CanExecute(null));
        composition.Configuration.ReloadCommand.Execute(null);
        composition.Shell.ShowSettings();
        composition.Shell.ShowProfiles();
        Assert.Equal("Pending name", composition.Profiles.Alias);
        Assert.Equal(profileId, composition.Profiles.EditingId);
        Assert.Equal("Saved profile", Assert.Single(composition.Configuration.Draft!.Profiles).Alias);

        composition.Profiles.ConnectionEndpoint = "invalid-endpoint";
        Assert.True(composition.Profiles.HasValidation);
        Assert.False(composition.Configuration.ReloadCommand.CanExecute(null));
        Assert.Equal("invalid-endpoint", composition.Profiles.ConnectionEndpoint);

        composition.Profiles.CancelEditorChanges();
        composition.Profiles.BeginNewProfile();
        string newProfileId = composition.Profiles.EditingId!;
        Assert.False(composition.Configuration.ReloadCommand.CanExecute(null));
        composition.Configuration.ReloadCommand.Execute(null);
        Assert.Equal(newProfileId, composition.Profiles.EditingId);

        composition.Profiles.CancelEditorChanges();
        composition.Settings.SearchText = "max-size";
        Assert.Single(composition.Settings.VisibleRows).TextValue = "1024";
        Assert.False(composition.Configuration.ReloadCommand.CanExecute(null));
        composition.Profiles.BeginNewProfile();
        composition.Profiles.Alias = "New pending profile";
        composition.Profiles.UsbSerial = "NEW_SYNTHETIC_SERIAL";
        Assert.False(composition.Configuration.ApplyCommand.CanExecute(null));
        Assert.True(composition.Profiles.TrySaveToDraft());
        Assert.True(composition.Configuration.ApplyCommand.CanExecute(null));
    }

    /// <summary>Real window Closing honours the theme group's decision without writing on Stay or Discard.</summary>
    [AvaloniaFact]
    public async Task WindowClosePromptsForSidebarThemeAndPreservesDiscardedFiles()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        ScriptedCloseWindow window = new(composition.Shell);
        window.AttachNormalComposition(composition);
        window.Show();

        composition.Shell.SelectedTheme = Assert.Single(composition.Shell.Themes,
            choice => choice.Theme == AppTheme.Dark);
        Assert.True(composition.HasDirtyGroups);
        Assert.Equal("Desktop appearance and keyboard shortcuts", composition.DirtyGroupsLabel);

        window.NextDecision = ScriptedCloseWindow.Decision.KeepEditing;
        window.Close();
        Assert.True(window.IsVisible);
        Assert.True(composition.Preferences.IsDirty);
        Assert.False(File.Exists(composition.DataPaths.DesktopPreferencesFile));

        window.NextDecision = ScriptedCloseWindow.Decision.DiscardAndClose;
        window.Close();
        Assert.False(window.IsVisible);
        Assert.Equal(2, window.PromptCount);
        Assert.False(File.Exists(composition.DataPaths.DesktopPreferencesFile));
    }

    [AvaloniaFact]
    public async Task IdleWindowCloseWaitsForTheOwnedApplicationSettlementOnce()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await composition.InitializeAsync(cancellationToken);
        MainWindow window = new(composition.Shell);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        window.AttachNormalComposition(composition, () =>
        {
            calls++;
            return release.Task;
        });
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();

        try
        {
            window.Close();
            window.Close();
            Assert.True(window.IsVisible);
            Assert.Equal(1, calls);
        }
        finally
        {
            release.TrySetResult();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        }

        Assert.False(window.IsVisible);
    }

    /// <summary>Repeated close requests share one pending confirmation and leave the editor intact.</summary>
    [AvaloniaFact]
    public async Task RepeatedCloseRequestsDoNotStackConfirmations()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Preferences.Theme = DesktopTheme.Dark;
        ScriptedCloseWindow window = new(composition.Shell);
        window.AttachNormalComposition(composition);
        TaskCompletionSource<ScriptedCloseWindow.Decision> decision = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        window.PendingDecision = decision.Task;
        window.Show();

        window.Close();
        window.Close();
        Assert.Equal(1, window.PromptCount);
        Assert.True(window.IsVisible);
        decision.SetResult(ScriptedCloseWindow.Decision.KeepEditing);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { },
            Avalonia.Threading.DispatcherPriority.Loaded);
        Assert.True(window.IsVisible);
        Assert.True(composition.Preferences.IsDirty);

        window.PendingDecision = null;
        window.NextDecision = ScriptedCloseWindow.Decision.DiscardAndClose;
        window.Close();
        Assert.Equal(2, window.PromptCount);
        Assert.False(File.Exists(composition.DataPaths.DesktopPreferencesFile));
    }

    /// <summary>Dismissing the real close dialog with its title-bar close retains both drafts.</summary>
    [AvaloniaFact]
    public async Task RealCloseDialogTitleBarDismissalKeepsDraft()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Preferences.Theme = DesktopTheme.Dark;
        MainWindow window = new(composition.Shell);
        window.AttachNormalComposition(composition);
        window.Show();

        window.Close();
        Window dialog = Assert.Single(window.OwnedWindows);
        dialog.Close();
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { },
            Avalonia.Threading.DispatcherPriority.Loaded);

        Assert.True(window.IsVisible);
        Assert.True(composition.Preferences.IsDirty);
        Assert.False(File.Exists(composition.DataPaths.DesktopPreferencesFile));
        composition.Preferences.CancelChanges();
        window.Close();
    }

    /// <summary>The real close dialog's Escape path retains drafts when the platform handles it.</summary>
    [AvaloniaFact]
    public async Task RealCloseDialogEscapeKeepsDraft()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Preferences.Theme = DesktopTheme.Dark;
        MainWindow window = new(composition.Shell);
        window.AttachNormalComposition(composition);
        window.Show();

        window.Close();
        Window dialog = Assert.Single(window.OwnedWindows);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { },
            Avalonia.Threading.DispatcherPriority.Loaded);

        Assert.True(window.IsVisible);
        Assert.True(composition.Preferences.IsDirty);
        Assert.False(File.Exists(composition.DataPaths.DesktopPreferencesFile));
        Assert.False(dialog.IsVisible);
        composition.Preferences.CancelChanges();
        window.Close();
    }

    /// <summary>Sequential close saves advance only the successful group's baseline after a preference conflict.</summary>
    [AvaloniaFact]
    public async Task PartialCloseSaveKeepsFailedPreferenceDraft()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Settings.SearchText = "max-size";
        Assert.Single(composition.Settings.VisibleRows).TextValue = "1024";
        composition.Preferences.Theme = DesktopTheme.Dark;
        Assert.Contains("saved devices and mirroring settings", composition.DirtyGroupsLabel);
        Assert.Contains("Desktop appearance and keyboard shortcuts", composition.DirtyGroupsLabel);

        VersionedDesktopPreferencesStore otherWriter = new(composition.DataPaths.DesktopPreferencesFile);
        Assert.Equal(DesktopPreferencesCommitStatus.Committed,
            otherWriter.Commit(null, new DesktopPreferences(), CancellationToken.None).Status);

        Assert.False(await composition.ApplyDirtyGroupsAsync(CancellationToken.None));
        Assert.False(composition.Configuration.IsDirty);
        Assert.True(composition.Preferences.IsDirty);
        Assert.Equal("1024", composition.Configuration.Draft!.Mirroring.Options["max-size"].GetString());
        Assert.True(File.Exists(composition.DataPaths.ConfigurationFile));
        Assert.Equal(DesktopTheme.System,
            (await otherWriter.ReadAsync(CancellationToken.None)).Preferences!.Appearance.Theme);
    }

    /// <summary>Window Save closes only after both files commit and a fresh composition loads them.</summary>
    [AvaloniaFact]
    public async Task WindowSaveAndCloseCommitsBothGroupsBeforeShutdown()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Settings.SearchText = "max-size";
        Assert.Single(composition.Settings.VisibleRows).TextValue = "1024";
        composition.Preferences.Theme = DesktopTheme.Dark;
        ScriptedCloseWindow window = new(composition.Shell);
        window.AttachNormalComposition(composition);
        window.NextDecision = ScriptedCloseWindow.Decision.SaveAndClose;
        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();

        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        NormalDesktopComposition restarted = Create(root.Path);
        await restarted.InitializeAsync(CancellationToken.None);
        Assert.Equal("1024", restarted.Configuration.Draft!.Mirroring.Options["max-size"].GetString());
        Assert.Equal(DesktopTheme.Dark, restarted.Preferences.Theme);
        Assert.Equal(1, window.PromptCount);
    }

    /// <summary>Close-time ownership rejects edits between the two independent commits.</summary>
    [AvaloniaFact]
    public async Task WindowCloseOwnsEditorsAcrossSequentialSaves()
    {
        using TemporaryDataRoot root = new();
        TaskCompletionSource preferencesReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releasePreferences = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int preferencesCommitAttempts = 0;
        NormalDesktopComposition composition = Create(root.Path, beforePreferencesCommit: async _ =>
        {
            Interlocked.Increment(ref preferencesCommitAttempts);
            preferencesReached.TrySetResult();
            await releasePreferences.Task;
        });
        await composition.InitializeAsync(CancellationToken.None);
        composition.Settings.SearchText = "max-size";
        Assert.Single(composition.Settings.VisibleRows).TextValue = "1024";
        composition.Preferences.Theme = DesktopTheme.Dark;
        ScriptedCloseWindow window = new(composition.Shell);
        window.AttachNormalComposition(composition);
        window.NextDecision = ScriptedCloseWindow.Decision.SaveAndClose;
        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();

        window.Close();
        await preferencesReached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        try
        {
            Assert.False(composition.Configuration.IsDirty);
            Assert.True(composition.Preferences.IsBusy);
            Assert.True(window.IsVisible);
            Assert.False(composition.Configuration.CanEdit);
            Assert.False(composition.Profiles.CanEdit);
            Assert.False(composition.Preferences.CanEdit);
            Assert.False(composition.Shell.CanEditTheme);
            Assert.Equal("1024", composition.Configuration.Draft!.Mirroring.Options["max-size"].GetString());
            Assert.Single(composition.Settings.VisibleRows).TextValue = "2048";
            composition.Profiles.BeginNewProfile();
            composition.Profiles.Alias = "Late profile";
            composition.Shell.SelectedTheme = Assert.Single(composition.Shell.Themes,
                choice => choice.Theme == AppTheme.Light);
            window.Close();

            Assert.False(composition.Configuration.IsDirty);
            Assert.False(composition.Profiles.HasUnstagedChanges);
            Assert.True(composition.Preferences.IsDirty);
            Assert.Equal("1024", Assert.Single(composition.Settings.VisibleRows).TextValue);
            Assert.Equal(DesktopTheme.Dark, composition.Preferences.Theme);
            Assert.Equal(1, window.PromptCount);
            Assert.Equal(1, preferencesCommitAttempts);
        }
        finally
        {
            releasePreferences.TrySetResult();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        NormalDesktopComposition restarted = Create(root.Path);
        await restarted.InitializeAsync(CancellationToken.None);
        Assert.Equal("1024", restarted.Configuration.Draft!.Mirroring.Options["max-size"].GetString());
        Assert.Empty(restarted.Configuration.Draft.Profiles);
        Assert.Equal(DesktopTheme.Dark, restarted.Preferences.Theme);
    }

    /// <summary>A close requested during ordinary Apply leaves its in-flight write and window intact.</summary>
    [AvaloniaFact]
    public async Task WindowCloseDuringOrdinaryApplyDoesNotStartAnotherSave()
    {
        using TemporaryDataRoot root = new();
        TaskCompletionSource preferencesReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releasePreferences = new(TaskCreationOptions.RunContinuationsAsynchronously);
        NormalDesktopComposition composition = Create(root.Path, beforePreferencesCommit: async _ =>
        {
            preferencesReached.TrySetResult();
            await releasePreferences.Task;
        });
        await composition.InitializeAsync(CancellationToken.None);
        composition.Preferences.Theme = DesktopTheme.Dark;
        ScriptedCloseWindow window = new(composition.Shell);
        window.AttachNormalComposition(composition);
        window.Show();
        Task<bool> apply = composition.Preferences.ApplyAsync(CancellationToken.None);
        await preferencesReached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        try
        {
            window.Close();
            window.Close();
            Assert.True(window.IsVisible);
            Assert.Equal(0, window.PromptCount);
            Assert.True(composition.Preferences.IsBusy);
        }
        finally
        {
            releasePreferences.TrySetResult();
        }

        Assert.True(await apply.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(window.IsVisible);
        Assert.False(composition.Preferences.IsDirty);
        window.Close();
        Assert.False(window.IsVisible);
    }

    /// <summary>A failed second write keeps the actual close request open and retains its draft.</summary>
    [AvaloniaFact]
    public async Task WindowCloseStaysOpenAfterPartialSave()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Settings.SearchText = "max-size";
        Assert.Single(composition.Settings.VisibleRows).TextValue = "1024";
        composition.Preferences.Theme = DesktopTheme.Dark;
        VersionedDesktopPreferencesStore otherWriter = new(composition.DataPaths.DesktopPreferencesFile);
        otherWriter.Commit(null, new DesktopPreferences(), CancellationToken.None);
        ScriptedCloseWindow window = new(composition.Shell);
        window.AttachNormalComposition(composition);
        window.NextDecision = ScriptedCloseWindow.Decision.SaveAndClose;
        window.Show();

        window.Close();
        await window.FailureShown.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(window.IsVisible);
        Assert.False(composition.Configuration.IsDirty);
        Assert.True(composition.Preferences.IsDirty);
        Assert.True(composition.Configuration.CanEdit);
        Assert.True(composition.Profiles.CanEdit);
        Assert.True(composition.Preferences.CanEdit);
        Assert.Equal(1, window.PromptCount);
        window.NextDecision = ScriptedCloseWindow.Decision.DiscardAndClose;
        window.Close();
        Assert.False(window.IsVisible);
    }

    /// <summary>An invalid unstaged profile prevents close-time writes and keeps its raw editor text.</summary>
    [AvaloniaFact]
    public async Task WindowCloseKeepsInvalidPendingProfileOpen()
    {
        using TemporaryDataRoot root = new();
        NormalDesktopComposition composition = Create(root.Path);
        await composition.InitializeAsync(CancellationToken.None);
        composition.Profiles.BeginNewProfile();
        composition.Profiles.ConnectionEndpoint = "invalid-endpoint";
        string profileId = composition.Profiles.EditingId!;
        ScriptedCloseWindow window = new(composition.Shell);
        window.AttachNormalComposition(composition);
        window.NextDecision = ScriptedCloseWindow.Decision.SaveAndClose;
        window.Show();

        window.Close();
        await window.FailureShown.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(window.IsVisible);
        Assert.Equal(profileId, composition.Profiles.EditingId);
        Assert.Equal("invalid-endpoint", composition.Profiles.ConnectionEndpoint);
        Assert.False(File.Exists(composition.DataPaths.ConfigurationFile));
        window.NextDecision = ScriptedCloseWindow.Decision.DiscardAndClose;
        window.Close();
    }

    /// <summary>Preview composition ignores supplied poisoned data and runtime paths.</summary>
    [Fact]
    public void PreviewDoesNotOpenOrRewriteNearbyConfiguration()
    {
        using TemporaryDataRoot root = new();
        string file = Path.Combine(root.Path, "configuration.v2.json");
        File.WriteAllText(file, "{invalid synthetic document");
        byte[] before = File.ReadAllBytes(file);
        string absentRuntime = Path.Combine(root.Path, "absent runtime");
        DesktopLaunchOptions options = new(true, AppTheme.System, null, true,
            StorageMode: DesktopStorageMode.Development, DevelopmentDataDirectory: root.Path,
            DeviceRuntimeDirectory: absentRuntime);
        ShellViewModel preview = DesktopComposition.Create(options, _ => { });

        Assert.True(preview.IsPreview);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.False(File.Exists(Path.Combine(root.Path, "desktop-preferences.json")));
        Assert.False(Directory.Exists(absentRuntime));
    }

    /// <summary>Every validated shortcut spelling activates the corresponding Avalonia key.</summary>
    [AvaloniaFact]
    public void SavedCommaAndPeriodBindingsBecomeActiveGestures()
    {
        ShellViewModel shell = DesktopComposition.Create(
            new DesktopLaunchOptions(false, AppTheme.System, null, false), _ => { });
        MainWindow window = new(shell);

        try
        {
            window.ApplyShortcuts(new DesktopShortcutPreferences
            {
                Bindings = new Dictionary<string, string>
                {
                    [DesktopCommandIds.FocusSettingsSearch] = "Control+Comma",
                    [DesktopCommandIds.ShowDevices] = "Control+Period",
                    [DesktopCommandIds.ShowSettings] = "Control+2",
                },
            });

            Assert.Contains(window.KeyBindings, binding => binding.Gesture?.Key == Key.OemComma);
            Assert.Contains(window.KeyBindings, binding => binding.Gesture?.Key == Key.OemPeriod);
            Assert.Equal(3, window.KeyBindings.Count);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Normal-mode actions and option viewport remain reachable at enlarged laptop metrics.</summary>
    [AvaloniaFact]
    public async Task NormalSettingsKeepsEditorViewportAtEnlargedMetrics()
    {
        using TemporaryDataRoot root = new();
        App application = Assert.IsType<App>(Avalonia.Application.Current);
        application.ApplyMetricScale(1.5);
        NormalDesktopComposition composition = Create(root.Path);
        MainWindow window = new(composition.Shell) { Width = 800, Height = 500 };

        try
        {
            window.Show();
            await composition.InitializeAsync(CancellationToken.None);
            window.UpdateLayout();
            ScrcpySeamless.Desktop.Views.SettingsView settings = Assert.Single(
                window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
            ScrollViewer options = settings.FindControl<ScrollViewer>("OptionScroll")!;
            Button apply = settings.FindControl<Button>("CompactConfigurationApplyButton")!;
            Button cancel = settings.FindControl<Button>("CompactConfigurationCancelButton")!;
            Grid rootGrid = settings.FindControl<Grid>("SettingsRoot")!;
            Border statusBlock = settings.FindControl<Border>("SettingsStatusBlock")!;
            Assert.True(options.Bounds.Height > 60,
                $"Normal option viewport={options.Bounds.Height}, settings={settings.Bounds.Height}, " +
                $"root={rootGrid.Bounds.Height}, status={statusBlock.Bounds.Height}, columns=" +
                $"{settings.FindControl<Grid>("SettingsColumns")!.Bounds.Height} logical pixels.");
            Assert.True(apply.Bounds.Height > 0);
            Assert.True(cancel.Bounds.Height > 0);
        }
        finally
        {
            window.Close();
            application.ApplyMetricScale(1);
        }
    }

    [AvaloniaFact]
    public async Task SettingsReserveEditingSpaceAcrossScaleAndHeightChanges()
    {
        using TemporaryDataRoot root = new();
        App application = Assert.IsType<App>(Avalonia.Application.Current);
        NormalDesktopComposition composition = Create(root.Path);
        MainWindow window = new(composition.Shell);

        try
        {
            window.Show();
            await composition.InitializeAsync(CancellationToken.None);

            foreach (double scale in new[] { 1.5, 1.25, 1.0 })
            {
                application.ApplyMetricScale(scale);

                foreach ((int width, int height) in new[] { (800, 600), (660, 460), (660, 560), (660, 640), (960, 600), (1080, 720) })
                {
                    window.Width = width;
                    window.Height = height;
                    composition.Settings.ShowMirroringCommand.Execute(null);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.Equal(new Avalonia.Size(width, height), window.ClientSize);
                    var settings = Assert.Single(window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
                    var options = settings.FindControl<ScrollViewer>("OptionScroll")!;
                    Assert.True(options.Viewport.Height >= 120,
                        $"{width}x{height} at {scale}: option viewport {options.Viewport}");
                    composition.Settings.ShowDesktopCommand.Execute(null);
                    window.UpdateLayout();
                    var preferences = Assert.Single(window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.DesktopPreferencesView>());
                    Assert.True(preferences.FindControl<ScrollViewer>("PreferencesScroll")!.Viewport.Height >= 120,
                        $"{width}x{height} at {scale}: preferences viewport is too short");
                    Assert.False(settings.FindControl<Border>("SettingsStatusBlock")!.IsEffectivelyVisible);
                    Assert.False(settings.FindControl<Border>("CompactSettingsToolbar")!.IsEffectivelyVisible);
                    Assert.True(preferences.FindControl<Button>("PreferencesApply")!.IsEffectivelyVisible);
                }
            }
        }
        finally
        {
            window.Close();
            application.ApplyMetricScale(1);
        }
    }

    /// <summary>Keeps saved-configuration actions and the option editor usable at the declared minimum window size.</summary>
    [AvaloniaFact]
    public async Task MinimumNormalWindowKeepsSettingsActionsAndEditorReachableAtEnlargedMetrics()
    {
        using TemporaryDataRoot root = new();
        App application = Assert.IsType<App>(Avalonia.Application.Current);
        application.ApplyMetricScale(1.5);
        NormalDesktopComposition composition = Create(root.Path);
        MainWindow window = new(composition.Shell) { Width = 660, Height = 460 };

        try
        {
            window.Show();
            await composition.InitializeAsync(CancellationToken.None);
            window.UpdateLayout();
            ScrcpySeamless.Desktop.Views.SettingsView settings = Assert.Single(
                window.GetVisualDescendants().OfType<ScrcpySeamless.Desktop.Views.SettingsView>());
            ScrollViewer options = settings.FindControl<ScrollViewer>("OptionScroll")!;
            Button apply = settings.FindControl<Button>("CompactConfigurationApplyButton")!;
            Button cancel = settings.FindControl<Button>("CompactConfigurationCancelButton")!;
            Expander moreActions = settings.FindControl<Expander>("CompactSettingsMoreActions")!;

            Assert.True(options.Viewport.Height > 0,
                $"Options viewport at minimum: {options.Viewport}, settings={settings.Bounds}, " +
                $"root={settings.FindControl<Grid>("SettingsRoot")!.Bounds}, toolbar=" +
                $"{settings.FindControl<Border>("CompactSettingsToolbar")!.Bounds}, columns=" +
                $"{settings.FindControl<Grid>("SettingsColumns")!.Bounds}");
            Assert.True(apply.Bounds.Height > 0 && cancel.Bounds.Height > 0);
            Assert.True(apply.Bounds.Right <= settings.Bounds.Width && cancel.Bounds.Right <= settings.Bounds.Width,
                $"Compact actions exceed Settings width: apply={apply.Bounds}, cancel={cancel.Bounds}, settings={settings.Bounds}");
            moreActions.IsExpanded = true;
            window.UpdateLayout();
            Assert.True(moreActions.Bounds.Bottom <= settings.Bounds.Height,
                $"Expanded secondary actions exceed minimum Settings height: actions={moreActions.Bounds}, settings={settings.Bounds}");
            moreActions.IsExpanded = false;
            window.UpdateLayout();
            Assert.True(options.Viewport.Height > 0);
        }
        finally
        {
            window.Close();
            application.ApplyMetricScale(1);
        }
    }

    /// <summary>Builds a real local settings shell with no native or network adapters.</summary>
    private static NormalDesktopComposition Create(string directory, string? legacyDirectory = null,
        Func<CancellationToken, Task>? beforePreferencesCommit = null)
    {
        DesktopLaunchOptions options = new(false, AppTheme.System, null, true,
            StorageMode: DesktopStorageMode.Development, DevelopmentDataDirectory: directory,
            LegacyDevelopmentDirectory: legacyDirectory);
        return NormalDesktopFactory.Create(options, _ => { }, _ => { }, requested => requested,
            beforePreferencesCommit);
    }

    /// <summary>Creates only the synthetic legacy input used by migration-boundary tests.</summary>
    private static string CreateSyntheticLegacySource(string dataDirectory)
    {
        string legacyDirectory = Path.Combine(dataDirectory, "synthetic-legacy");
        Directory.CreateDirectory(legacyDirectory);
        File.WriteAllText(Path.Combine(legacyDirectory, "phone.json"),
            """{"UsbSerial":"SYNTHETIC_USB","ConnectionMode":"usb"}""");
        return legacyDirectory;
    }

    /// <summary>Proves a blocked preparation retains raw editor and disk state.</summary>
    private static async Task AssertMigrationPreparationBlocked(
        NormalDesktopComposition composition, string legacyFile, byte[] legacyBytes)
    {
        string profileId = composition.Profiles.EditingId!;
        string alias = composition.Profiles.Alias;
        string endpoint = composition.Profiles.ConnectionEndpoint;
        Assert.True(composition.Profiles.HasUnstagedChanges);
        Assert.False(composition.Configuration.CanPrepareMigration);
        Assert.False(composition.Configuration.PrepareMigrationCommand.CanExecute(null));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            composition.Configuration.PrepareMigrationAsync(CancellationToken.None));
        Assert.Equal(profileId, composition.Profiles.EditingId);
        Assert.Equal(alias, composition.Profiles.Alias);
        Assert.Equal(endpoint, composition.Profiles.ConnectionEndpoint);
        Assert.Empty(composition.Configuration.Draft!.Profiles);
        Assert.Equal(legacyBytes, await File.ReadAllBytesAsync(legacyFile));
        Assert.False(File.Exists(composition.DataPaths.ConfigurationFile));
    }

    /// <summary>Proves a blocked confirmation keeps its proposal and editor intact.</summary>
    private static async Task AssertMigrationConfirmationBlocked(
        NormalDesktopComposition composition, string legacyFile, byte[] legacyBytes)
    {
        string profileId = composition.Profiles.EditingId!;
        string alias = composition.Profiles.Alias;
        string endpoint = composition.Profiles.ConnectionEndpoint;
        Assert.True(composition.Profiles.HasUnstagedChanges);
        Assert.False(composition.Configuration.CommitMigrationCommand.CanExecute(null));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            composition.Configuration.CommitMigrationAsync(CancellationToken.None));
        Assert.True(composition.Configuration.HasPreparedMigration);
        Assert.Equal(profileId, composition.Profiles.EditingId);
        Assert.Equal(alias, composition.Profiles.Alias);
        Assert.Equal(endpoint, composition.Profiles.ConnectionEndpoint);
        Assert.Empty(composition.Configuration.Draft!.Profiles);
        Assert.Equal(legacyBytes, await File.ReadAllBytesAsync(legacyFile));
        Assert.False(File.Exists(composition.DataPaths.ConfigurationFile));
    }

    /// <summary>Feeds deterministic confirmation results through the actual window Closing handler.</summary>
    private sealed class ScriptedCloseWindow(ShellViewModel shell) : MainWindow(shell)
    {
        private readonly TaskCompletionSource failureShown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public enum Decision { KeepEditing, DiscardAndClose, SaveAndClose }

        public Decision NextDecision { get; set; }
        public Task<Decision>? PendingDecision { get; set; }
        public bool UpdateErrorShown { get; private set; }

        internal override Task<bool> ShowUpdateDialogAsync(string message, bool canInstall = false)
        {
            UpdateErrorShown = true;
            return Task.FromResult(false);
        }

        public int PromptCount { get; private set; }
        public Task FailureShown => failureShown.Task;

        protected override async Task<CloseDecision> AskCloseDecisionAsync(string groups)
        {
            PromptCount++;
            Decision decision = PendingDecision is null ? NextDecision : await PendingDecision;
            return decision switch
            {
                Decision.SaveAndClose => CloseDecision.Apply,
                Decision.DiscardAndClose => CloseDecision.Discard,
                _ => CloseDecision.Stay,
            };
        }

        protected override Task ShowCloseFailureAsync()
        {
            failureShown.TrySetResult();
            return Task.CompletedTask;
        }
    }

    /// <summary>Creates inert, hash-consistent component files for Desktop composition only.</summary>
    private static string CreateSyntheticRuntime(string dataRoot, bool machineCompatible)
    {
        string directory = Path.Combine(dataRoot, "synthetic runtime with spaces");
        Directory.CreateDirectory(directory);
        string[] fileNames =
        [
            "scrcpy.exe", "scrcpy-server", "adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll",
            "SDL3.dll", "avcodec-63.dll", "avformat-63.dll", "avutil-61.dll",
            "swresample-7.dll", "scrcpy.png", "disconnected.png",
        ];
        Dictionary<string, string> hashes = new(StringComparer.Ordinal);
        Dictionary<string, string> origins = new(StringComparer.Ordinal);

        foreach (string fileName in fileNames)
        {
            byte[] bytes = Encoding.UTF8.GetBytes("inert component: " + fileName);
            File.WriteAllBytes(Path.Combine(directory, fileName), bytes);
            hashes[fileName] = Convert.ToHexString(SHA256.HashData(bytes));
            origins[fileName] = fileName is "scrcpy.exe" or "scrcpy-server"
                ? "source-built"
                : "reviewed-import";
        }

        DeviceRuntimeManifest manifest = new()
        {
            SchemaVersion = 1,
            SourceSha = new string('a', 40),
            NativeSourceFingerprint = new string('b', 64),
            ServerSourceFingerprint = new string('c', 64),
            Files = hashes,
            Origins = origins,
            MachineContract = machineCompatible ? new MachineRuntimeContract
            {
                ConnectionPlanVersion = DeviceRuntimeBundle.RequiredConnectionPlanVersion,
                    ShortcutBindingsVersion = DeviceRuntimeBundle.RequiredShortcutBindingsVersion,
                Product = ProtocolCompatibility.Product,
                ProtocolMajor = ProtocolCompatibility.Major,
                ProtocolMinor = ProtocolCompatibility.Minor,
                Capabilities = ProtocolCompatibility.RequiredCapabilities.ToArray(),
            } : null,
        };
        File.WriteAllText(Path.Combine(directory, DeviceRuntimeBundle.ManifestFileName),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            }));
        return directory;
    }

    /// <summary>Owns only synthetic test state and removes it after assertions.</summary>
    private sealed class TemporaryDataRoot : IDisposable
    {
        public TemporaryDataRoot()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "scrcpy-p05b-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
