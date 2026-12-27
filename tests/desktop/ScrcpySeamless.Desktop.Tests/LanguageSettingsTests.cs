using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Desktop.Views;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed class LanguageSettingsTests
{
    private static byte[] Pack(string locale)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);

        while (root is not null && !File.Exists(Path.Combine(root.FullName, "ScrcpySeamless.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        return File.ReadAllBytes(Path.Combine(root.FullName, "lang", $"{locale}.json"));
    }

    [Fact]
    public void PinnedPacksIncludeVirtualDisplayTextWithoutEmbeddingFullTranslations()
    {
        var catalog = LanguageSettingsViewModel.Catalog;
        Assert.Equal("cs da de es fr ja ko pl pt-BR ru sv tr uk zh-Hans", string.Join(" ", catalog.Select(p => p.Locale)));
        var resources = typeof(PresentationText).Assembly.GetManifestResourceNames();
        PresentationText english = new();

        foreach (var pack in catalog)
        {
            var bytes = Pack(pack.Locale);
            Assert.Equal(pack.Bytes, bytes.Length);
            Assert.Equal(pack.Sha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            Assert.True(PresentationText.TryReadPack(bytes, pack.Locale, out var messages), pack.Locale);
            Assert.NotNull(messages);
            var localized = new PresentationText(messages);
            Assert.EndsWith("ALT+F8", localized.PanelLabels()["hide"]);
            Assert.DoesNotContain("MOD", localized.Get("shortcuts.editor.help"));
            Assert.Contains("ALT", localized.Get("shortcuts.modifier.legend"));
            Assert.DoesNotContain("MOD", localized.Get("options.keyboard.description"));
            Assert.NotEqual("Hide pairing code", messages["devices.live.codeVisibility.hide"]);
            Assert.NotEqual("Already paired? Connect instead", messages["devices.flow.skip"]);
            Assert.NotEqual("Save this phone", messages["devices.flow.save"]);
            Assert.NotEqual("Show pairing code", messages["devices.live.codeVisibility.show"]);
            Assert.NotEqual(messages["devices.live.codeVisibility.hide"], messages["devices.live.codeVisibility.show"]);
            Assert.NotEqual("Mirroring mode", messages["launchUi.mode"]);
            Assert.NotEqual("Choose an app", messages["launchUi.choose"]);
            Assert.NotEqual("Search languages", messages["launchUi.searchLanguage"]);

            foreach (string key in new[] { "linux.noText", "linux.ocrFailed", "linux.installUnavailable", "linux.focusApplied" })
            {
                Assert.NotEqual(english.Get(key), messages[key]);
                Assert.DoesNotContain("Windows", messages[key]);
            }

            Assert.NotEqual("Virtual display name", messages["options.vd-name.label"]);
            Assert.Contains("scrcpy", messages["options.vd-name.description"]);
            Assert.NotEmpty(messages["options.vd-name.argument"]);
            Assert.DoesNotContain(resources, name => name.EndsWith($".{pack.Locale}.json", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void InstalledPacksDescribeCurrentTransportModesAndRejectIncompleteSets()
    {
        PresentationText english = new();

        foreach (var pack in LanguageSettingsViewModel.Catalog)
        {
            var bytes = Pack(pack.Locale);
            Assert.True(PresentationText.TryReadPack(bytes, pack.Locale, out var messages), pack.Locale);
            Assert.NotNull(messages);
            using var document = System.Text.Json.JsonDocument.Parse(bytes);
            var original = document.RootElement.GetProperty("messages");

            foreach (string key in new[]
            {
                "profiles.transport", "profiles.transport.automatic", "profiles.transport.usb",
                "profiles.transport.network", "profiles.transport.manual", "profiles.transport.autoHint",
                "profiles.transport.usbHint", "profiles.transport.networkHint", "profiles.transport.manualHint",
                "profiles.transport.missingUsb", "profiles.transport.missingNetwork",
                "doctor.usbOnly", "doctor.networkOnly", "doctor.single", "doctor.matched",
            })
            {
                Assert.False(string.IsNullOrWhiteSpace(messages[key]));
                Assert.NotEqual(english.Get(key), messages[key]);

                if (original.TryGetProperty(key, out var oldLabel))
                {
                    Assert.NotEqual(oldLabel.GetString(), messages[key]);
                }
            }

            string partial = Encoding.UTF8.GetString(bytes).Replace("\"messages\": {",
                "\"messages\": {\"doctor.usbOnly\":\"Partial\",");
            Assert.False(PresentationText.TryReadPack(Encoding.UTF8.GetBytes(partial), pack.Locale, out _));
        }
    }

    [Theory]
    [InlineData("devices.live.watchUsb", false)]
    [InlineData("panel.back", true)]
    public void OfflineUpgradeOnlyAcceptsPinnedCompletePreviousPacks(string firstAddition, bool fromRc5)
    {
        using var root = new PreferencesTestDirectory();
        var catalog = LanguageSettingsViewModel.Catalog;
        using var store = new ScrcpySeamless.Infrastructure.Localization.LanguagePackStore(root.Path, catalog,
            (bytes, locale) => PresentationText.TryReadPack(bytes, locale, out _));
        string folder = Path.Combine(root.Path, "translations");
        Directory.CreateDirectory(folder);

        foreach (var pack in catalog)
        {
            string json = Encoding.UTF8.GetString(Pack(pack.Locale));
            int split = json.IndexOf($",\n    \"{firstAddition}\"", StringComparison.Ordinal);
            var prior = Encoding.UTF8.GetBytes(json[..split] + "\n  }\n}\n");
            Assert.Equal(fromRc5 ? pack.Rc5Sha256 : pack.PreviousSha256, Convert.ToHexStringLower(SHA256.HashData(prior)));
            string path = Path.Combine(folder, pack.Locale + ".json");
            File.WriteAllBytes(path, prior);
            var restored = store.ReadInstalled(pack.Locale);
            Assert.NotNull(restored);
            Assert.True(PresentationText.TryReadPack(restored, pack.Locale, out var messages));
            Assert.True(PresentationText.TryReadPack(Pack(pack.Locale), pack.Locale, out var current));
            Assert.Equal(current!["tools.title"], messages!["tools.title"]);
            Assert.Equal(current["launchUi.mode"], messages["launchUi.mode"]);
            Assert.Equal(current["profiles.transport.autoHint"], messages["profiles.transport.autoHint"]);
            Assert.Equal(current["doctor.single"], messages["doctor.single"]);
            var panel = new PresentationText(messages).PanelLabels();
            Assert.Equal(47, panel.Count);
            Assert.Equal(current["panel.back"], panel["back"]);
            Assert.All(panel, pair =>
            {
                Assert.All(pair.Key, letter => Assert.True(char.IsAsciiLetterOrDigit(letter)));
                Assert.InRange(pair.Value.Length, 1, 60);
                Assert.DoesNotContain(pair.Value, char.IsControl);
            });
            File.AppendAllText(path, " ");
            Assert.Null(store.ReadInstalled(pack.Locale));
        }
    }

    [Fact]
    public void RejectsWrongLocaleMissingKeyUnexpectedFormatAndDuplicateProperty()
    {
        string json = Encoding.UTF8.GetString(Pack("ru"));
        Assert.False(PresentationText.TryReadPack(Pack("ru"), "de", out _));

        foreach (string invalid in new[]
        {
            json.Replace("nav.settings", "nav.missing"),
            json.Replace("\"messages\": {", "\"messages\": {\"options.vd-name.label\":\"Partial\","),
            json.Replace("\"messages\": {", "\"messages\": {\"launchUi.mode\":\"Partial\","),
            json.Replace("{0}", "{2}"),
            json.Replace("\"messages\": {", "\"messages\": {\"nav.settings\":\"Duplicate\","),
            "{}",
        })
        {
            Assert.False(PresentationText.TryReadPack(Encoding.UTF8.GetBytes(invalid), "ru", out _));
        }
    }

    [Fact]
    public async Task SwitchesLiveWithoutLosingDraftThenRestoresOfflineAndRemovesOnlyInactivePack()
    {
        using var root = new PreferencesTestDirectory();
        using var handler = new DownloadHandler((request, _) =>
        {
            Assert.EndsWith("/lang/ru.json", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Pack("ru")) });
        });
        using var client = new HttpClient(handler);
        PresentationText text = new();
        LanguageSettingsViewModel languages = new(text, root.Path, client);
        var settings = new SettingsViewModel(text, new InMemoryOptionDraft());
        var audio = settings.Categories.Single(category => category.Id == "Audio");
        settings.SelectedCategory = audio;
        settings.SearchText = "audio";
        var home = settings.ShortcutEditor.Rows.Single(row => row.Id == "home");
        home.ModeIndex = 1;
        home.Gesture = "F12";

        Assert.Equal("en", languages.Selected.Locale);
        Assert.False(languages.CanRemove);
        languages.Selected = languages.Choices.Single(pack => pack.Locale == "ru");
        Assert.Equal(0, handler.Count);
        Assert.False(languages.SelectedRow.Downloaded);
        await languages.UseAsync();
        Assert.True(languages.SelectedRow.Downloaded);
        Assert.True(languages.SelectedRow.Active);
        Assert.Equal("Настройки", text.Get("nav.settings"));
        Assert.Equal("ru", text.ActiveLocale);
        Assert.Same(audio, settings.SelectedCategory);
        Assert.Equal("Звук", audio.Label);
        Assert.Equal("audio", settings.SearchText);
        Assert.Equal(1, home.ModeIndex);
        Assert.Equal("F12", home.Gesture);
        Assert.False(languages.CanRemove);
        Assert.False(languages.CanUse);
        await languages.CloseAsync();

        PresentationText restarted = new();
        languages = new(restarted, root.Path, client);
        Assert.Equal("Настройки", restarted.Get("nav.settings"));
        Assert.Equal("ru", restarted.ActiveLocale);
        var russian = languages.Selected;
        var russianRow = languages.SelectedRow;
        Assert.True(russianRow.Downloaded);
        var english = languages.Choices.Single(pack => pack.Locale == "en");
        languages.Selected = english;
        await languages.UseAsync();
        Assert.False(languages.SelectedRow.Downloaded);
        Assert.False(russianRow.Active);
        Assert.Equal("Installed", russianRow.State);
        Assert.Equal("Settings", restarted.Get("nav.settings"));
        Assert.Equal("en", restarted.ActiveLocale);
        languages.Selected = russian;
        await languages.UseAsync();
        Assert.Equal(1, handler.Count);
        languages.Selected = english;
        await languages.UseAsync();
        languages.Selected = russian;
        Assert.True(languages.CanRemove);
        languages.RemoveCommand.Execute(null);
        languages.KeepCommand.Execute(null);
        Assert.True(languages.CanRemove);
        languages.RemoveCommand.Execute(null);
        languages.ConfirmCommand.Execute(null);
        Assert.False(languages.CanRemove);
        Assert.False(russianRow.Downloaded);
        Assert.Equal("Download", russianRow.State);
        Assert.False(File.Exists(Path.Combine(root.Path, "translations", "ru.json")));
        Assert.Equal(1, handler.Count);
        await languages.CloseAsync();
    }

    [Theory]
    [InlineData(0, "offline")]
    [InlineData(403, "denied")]
    [InlineData(404, "unpublished")]
    [InlineData(200, "invalid")]
    [InlineData(408, "timeout")]
    public async Task FailedRepairKeepsEnglishUsableAndPreservesSavedChoice(int status, string message)
    {
        using var root = new PreferencesTestDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(root.Path, "translations")).FullName;
        File.WriteAllText(Path.Combine(folder, "selected.txt"), "de");
        File.WriteAllText(Path.Combine(folder, "de.json"), "{}");
        using var client = new HttpClient(new DownloadHandler((_, _) => status switch
        {
            0 => throw new HttpRequestException(),
            408 => throw new TaskCanceledException(),
            _ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent([1, 2]) }),
        }));
        PresentationText text = new();
        LanguageSettingsViewModel languages = new(text, root.Path, client);
        Assert.Equal(text.Get("language.fallback"), languages.Status);
        Assert.Equal(text.Get("language.repair"), languages.UseLabel);
        await languages.UseAsync();
        Assert.Equal(text.Get($"language.{message}"), languages.Status);
        Assert.Equal("Settings", text.Get("nav.settings"));
        Assert.Equal("de", File.ReadAllText(Path.Combine(folder, "selected.txt")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(folder, "de.json")));
        languages.Selected = languages.Choices.First();
        await languages.UseAsync();
        Assert.Equal("en", File.ReadAllText(Path.Combine(folder, "selected.txt")));
        await languages.CloseAsync();
    }

    [Fact]
    public async Task SelectionWriteFailureKeepsTheOldLanguageAndReusesVerifiedBytesOnRetry()
    {
        using var root = new PreferencesTestDirectory();
        using var handler = new DownloadHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Pack("ru")) }));
        using var client = new HttpClient(handler);
        PresentationText text = new();
        LanguageSettingsViewModel languages = new(text, root.Path, client);
        languages.Selected = languages.Choices.Single(pack => pack.Locale == "ru");
        string blocked = Directory.CreateDirectory(Path.Combine(root.Path, "translations", "selected.txt")).FullName;
        await languages.UseAsync();
        Assert.Equal("Settings", text.Get("nav.settings"));
        Assert.Equal(text.Get("language.io"), languages.Status);
        Assert.Equal(text.Get("language.use"), languages.UseLabel);
        Directory.Delete(blocked);
        await languages.UseAsync();
        Assert.Equal("Настройки", text.Get("nav.settings"));
        Assert.Equal(1, handler.Count);
        await languages.CloseAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrCloseSettlesTheSingleDownloadAndPreventsLateLanguageChanges(bool close)
    {
        using var root = new PreferencesTestDirectory();
        using var handler = new DownloadHandler(async (_, token) =>
        {
            var delivery = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => delivery.TrySetCanceled(token));
            return await delivery.Task;
        });
        using var client = new HttpClient(handler);
        PresentationText text = new();
        LanguageSettingsViewModel languages = new(text, root.Path, client);
        languages.Selected = languages.Choices[1];
        var pending = languages.UseAsync();
        Assert.True(languages.Busy);
        Assert.Contains("0%", languages.Status);
        languages.Selected = languages.Choices[2];
        Assert.Equal(languages.Choices[1], languages.Selected);
        Assert.Same(pending, languages.UseAsync());

        if (close)
        {
            await languages.CloseAsync();
        }
        else
        {
            languages.CancelCommand.Execute(null);
        }

        await pending;
        Assert.Equal(1, handler.Count);
        Assert.False(languages.Busy);
        Assert.Equal(text.Get("language.cancelled"), languages.Status);
        Assert.Equal("Settings", text.Get("nav.settings"));
        Assert.False(Directory.Exists(Path.Combine(root.Path, "translations")));

        if (!close)
        {
            await languages.CloseAsync();
        }
    }

    [AvaloniaFact]
    public async Task SidebarFiltersAndActivatesAnInstalledLanguageWithoutLeavingTheDraft()
    {
        using var root = new PreferencesTestDirectory();
        var options = new DesktopLaunchOptions(false, AppTheme.System, null, true,
            StorageMode: DesktopStorageMode.Development, DevelopmentDataDirectory: root.Path);
        var composition = NormalDesktopFactory.Create(options, _ => { }, _ => { }, font => font);
        await composition.InitializeAsync(CancellationToken.None);
        var languages = composition.Preferences.Languages!;
        string folder = Directory.CreateDirectory(Path.Combine(composition.DataPaths.Directory, "translations")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "ru.json"), Pack("ru"));
        languages.Selected = languages.Choices.Single(pack => pack.Locale == "ru");
        Assert.Equal("Use this language", languages.UseLabel);
        composition.Settings.SearchText = "buffer";
        composition.Preferences.ScalePercent = 125;
        MainWindow window = new(composition.Shell) { Width = 660, Height = 460 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var button = Assert.IsType<Button>(window.FindControl<Button>("LanguageButton"));
            Assert.Contains("English", AutomationProperties.GetName(button));
            Assert.True(button.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            var picker = Assert.Single(window.OwnedWindows);
            Assert.Equal(WindowStartupLocation.CenterOwner, picker.WindowStartupLocation);
            Assert.Same(languages, picker.DataContext);
            var query = picker.FindControl<TextBox>("Search")!;
            Assert.True(query.IsFocused);
            var matches = picker.FindControl<ItemsControl>("Matches")!;
            Assert.Equal(languages.Choices.Count, matches.ItemCount);
            var active = Assert.Single(matches.GetVisualDescendants().OfType<Button>(), row => row.Classes.Contains("active"));
            Assert.Equal("English", AutomationProperties.GetName(active));
            query.Text = "not-a-language";
            Dispatcher.UIThread.RunJobs();
            Assert.True(picker.FindControl<TextBlock>("Empty")!.IsVisible);
            query.Text = "ru";
            Dispatcher.UIThread.RunJobs();
            picker.UpdateLayout();
            var russian = Assert.Single(matches.GetVisualDescendants().OfType<Button>());
            Assert.Equal("Русский", AutomationProperties.GetName(russian));
            picker.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.True(russian.IsFocused);
            picker.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(window.OwnedWindows);
            Assert.Equal("Настройки", composition.Shell.SettingsLabel);
            Assert.Contains("Русский", AutomationProperties.GetName(button));
            Assert.Same(composition.Settings, composition.Shell.CurrentPage);
            Assert.Equal("buffer", composition.Settings.SearchText);
            Assert.Equal(125, composition.Preferences.ScalePercent);
            Assert.True(composition.Preferences.IsDirty);
            Assert.False(File.Exists(composition.DataPaths.DesktopPreferencesFile));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            var reopened = Assert.Single(window.OwnedWindows);
            Assert.True(string.IsNullOrEmpty(reopened.FindControl<TextBox>("Search")!.Text));
            Assert.Equal("Русский", AutomationProperties.GetName(Assert.Single(
                reopened.GetVisualDescendants().OfType<Button>(), row => row.Classes.Contains("active"))));
            reopened.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(window.OwnedWindows);
            Assert.True(button.IsFocused);
        }
        finally
        {
            window.Close();
            await languages.CloseAsync();
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheLanguagePickerCancelsItsDownloadWithoutChangingLanguage()
    {
        using var root = new PreferencesTestDirectory();
        using var handler = new DownloadHandler(async (_, token) =>
        {
            var result = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => result.TrySetCanceled(token));
            return await result.Task;
        });
        using var client = new HttpClient(handler);
        var languages = new LanguageSettingsViewModel(new PresentationText(), root.Path, client);
        var owner = new Window();
        owner.Show();
        try
        {
            var picker = new SidebarLanguagePicker { DataContext = languages };
            var closed = picker.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();
            var row = Assert.Single(picker.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Русский");
            row.RaiseEvent(new(Button.ClickEvent));
            Assert.True(languages.Busy);
            var pending = languages.UseAsync();
            picker.FindControl<Button>("Dismiss")!.RaiseEvent(new(Button.ClickEvent));
            await closed;
            await pending;
            Assert.Equal(1, handler.Count);
            Assert.Equal("English", languages.ActiveName);
            Assert.False(languages.Busy);
            Assert.False(Directory.Exists(Path.Combine(root.Path, "translations")));
        }
        finally
        {
            owner.Close();
            await languages.CloseAsync();
        }
    }

    [AvaloniaFact]
    public async Task LanguageBackdropConsumesOutsidePressAndMarksOnlyVerifiedTranslations()
    {
        using var root = new PreferencesTestDirectory();
        var options = new DesktopLaunchOptions(false, AppTheme.System, null, false,
            StorageMode: DesktopStorageMode.Development, DevelopmentDataDirectory: root.Path);
        var composition = NormalDesktopFactory.Create(options, _ => { }, _ => { }, font => font);
        await composition.InitializeAsync(CancellationToken.None);
        var languages = composition.Preferences.Languages!;
        string folder = Directory.CreateDirectory(Path.Combine(composition.DataPaths.Directory, "translations")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "ru.json"), Pack("ru"));
        File.WriteAllText(Path.Combine(folder, "de.json"), "{}");
        MainWindow window = new(composition.Shell) { Width = 1080, Height = 720 };
        window.Show();
        try
        {
            var button = window.FindControl<Button>("LanguageButton")!;
            button.RaiseEvent(new(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var picker = Assert.Single(window.OwnedWindows);
            var labels = picker.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
            Assert.Single(labels, label => label == "Installed");
            Assert.Contains("Download again", labels);
            Assert.Equal("ru", Assert.Single(languages.Rows, row => row.Downloaded).Pack.Locale);
            var search = picker.FindControl<TextBox>("Search")!;
            var inside = search.TranslatePoint(new(16, 16), picker)!.Value;
            picker.MouseDown(inside, MouseButton.Left);
            picker.MouseUp(inside, MouseButton.Left);
            Assert.Single(window.OwnedWindows);
            var outside = button.TranslatePoint(new(8, 8), window)!.Value;
            picker.MouseDown(outside, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.MouseUp(outside, MouseButton.Left);
            Assert.Empty(window.OwnedWindows);
            Assert.True(button.IsFocused);
            Assert.Equal("English", languages.ActiveName);
            Assert.False(composition.HasDirtyGroups);
        }
        finally
        {
            window.Close();
            await languages.CloseAsync();
        }
    }

    [AvaloniaFact]
    public async Task AppearanceListShowsDownloadedPacksWithoutApplyingThem()
    {
        using var root = new PreferencesTestDirectory();
        var options = new DesktopLaunchOptions(false, AppTheme.System, null, false,
            StorageMode: DesktopStorageMode.Development, DevelopmentDataDirectory: root.Path);
        var composition = NormalDesktopFactory.Create(options, _ => { }, _ => { }, font => font);
        await composition.InitializeAsync(CancellationToken.None);
        var languages = composition.Preferences.Languages!;
        string folder = Directory.CreateDirectory(Path.Combine(root.Path, "translations")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "ru.json"), Pack("ru"));
        var window = new Window
        {
            Width = 760,
            Height = 520,
            Content = new DesktopPreferencesView { DataContext = composition.Preferences },
        };
        window.Show();
        try
        {
            var list = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(),
                control => AutomationProperties.GetAutomationId(control) == "language.choice");
            list.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            var installed = Assert.Single(list.Items.OfType<LanguageRow>(), row => row.Downloaded);
            Assert.Equal("ru", installed.Pack.Locale);
            list.SelectedItem = installed;
            Assert.Equal("ru", languages.Selected.Locale);
            Assert.Equal("English", languages.ActiveName);
            Assert.True(languages.CanRemove);
            Assert.False(File.Exists(Path.Combine(folder, "selected.txt")));
        }
        finally
        {
            window.Close();
            await languages.CloseAsync();
        }
    }

    private sealed class DownloadHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            return send(request, cancellationToken);
        }
    }
}
