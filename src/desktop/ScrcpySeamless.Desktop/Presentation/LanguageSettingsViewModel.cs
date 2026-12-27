using System.Net;
using System.Text.Json;
using System.Windows.Input;
using ScrcpySeamless.Infrastructure.Localization;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed class LanguageRow(LanguagePack pack) : ObservableViewModel
{
    public LanguagePack Pack => pack;
    public bool Active { get; private set; }
    public bool Downloaded { get; private set; }
    public string State { get; private set; } = "";

    internal void Update(bool active, bool downloaded, string state)
    {
        Active = active;
        Downloaded = downloaded;
        State = state;
        OnPropertyChanged(string.Empty);
    }
}

public sealed class LanguageSettingsViewModel : ObservableViewModel
{
    private enum Installation { Missing, Installed, Damaged }

    private const string English = "en";
    private readonly PresentationText text;
    private readonly LanguagePackStore store;
    private Installation installation = Installation.Installed;
    private LanguagePack selected;
    private string active = English;
    private string? notice;
    private string? saved;
    private bool confirming;
    private bool closed;
    private int progress;
    private CancellationTokenSource? operation;
    private Task pending = Task.CompletedTask;

    internal static IReadOnlyList<LanguagePack> Catalog { get; } = LoadCatalog();

    internal LanguageSettingsViewModel(PresentationText text, string dataRoot, HttpClient? client = null)
    {
        this.text = text;
        store = new(dataRoot, Catalog, (bytes, locale) => PresentationText.TryReadPack(bytes, locale, out _), client);
        Choices = [new(English, "English", 0, ""), .. Catalog];
        Rows = Choices.Select(pack => new LanguageRow(pack)).ToArray();
        selected = Choices[0];
        UseCommand = new AsyncActionCommand(UseAsync, () => CanUse, ReportError);
        CancelCommand = new ActionCommand(() => operation?.Cancel());
        RemoveCommand = new ActionCommand(() => ConfirmRemoval(CanRemove));
        KeepCommand = new ActionCommand(() => ConfirmRemoval(false));
        ConfirmCommand = new ActionCommand(Remove);

        try
        {
            saved = store.SelectedLocale;

            selected = Choices.Single(pack => pack.Locale == saved);

            if (saved != English)
            {
                if (InspectSelected() is { } messages)
                {
                    active = saved;
                    text.ApplyLanguage(active, messages);
                }
                else
                {
                    notice = "language.fallback";
                }
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            ReportError(error);
        }

        UpdateRow(SelectedRow, installation);
    }

    private static IReadOnlyList<LanguagePack> LoadCatalog()
    {
        using var stream = typeof(LanguageSettingsViewModel).Assembly.GetManifestResourceStream(
            "ScrcpySeamless.Desktop.Resources.LanguageCatalog.json")!;
        return JsonSerializer.Deserialize<LanguagePack[]>(stream)!;
    }

    public IReadOnlyList<LanguagePack> Choices { get; }
    public IReadOnlyList<LanguageRow> Rows { get; }
    public LanguageRow SelectedRow
    {
        get => Rows.Single(row => row.Pack == Selected);
        set
        {
            if (value is not null)
            {
                Selected = value.Pack;
            }
        }
    }

    internal void RefreshRows()
    {
        foreach (var row in Rows)
        {
            Installation status;
            try
            {
                status = InspectPack(row.Pack.Locale, out _);
            }
            catch (Exception error) when (IsFileError(error))
            {
                status = Installation.Damaged;
            }

            UpdateRow(row, status);
        }
    }

    private void UpdateRow(LanguageRow row, Installation status)
    {
        string locale = row.Pack.Locale;
        string key = status switch
        {
            Installation.Damaged => "language.repair",
            Installation.Missing => "launchUi.download",
            _ when locale == active => "language.current",
            _ when locale == English => "language.builtIn",
            _ => "language.installed",
        };
        row.Update(locale == active, locale != English && status == Installation.Installed, text.Get(key));
    }

    public LanguagePack Selected
    {
        get => selected;
        set
        {
            if (Busy || closed || value is null || !Choices.Contains(value) || value == selected)
            {
                return;
            }

            selected = value;
            confirming = false;
            notice = null;

            try
            {
                InspectSelected();
            }
            catch (Exception error) when (IsFileError(error))
            {
                ReportError(error);
            }

            Update();
        }
    }

    public AsyncActionCommand UseCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ConfirmCommand { get; }
    public ICommand KeepCommand { get; }
    public string Title => text.Get("language.title");
    public string Hint => text.Get(selected.Locale != English && selected.Locale == active
        ? "language.chooseOther" : "language.hint");
    public bool ShowCurrent => selected.Locale != active;
    internal LanguagePack ActivePack => Choices.Single(pack => pack.Locale == active);
    public string ActiveName => ActivePack.Name;
    public string Current => string.Format(text.Get("language.active"), ActiveName);
    public string SearchLabel => text.Get("launchUi.searchLanguage");
    public string NoMatchesLabel => text.Get("launchUi.noLanguages");
    public string CloseLabel => text.Get("window.close");
    public string ChooseLabel => text.Get("language.choose");
    public string UseLabel => text.Get(installation switch
    {
        Installation.Installed => "language.use",
        Installation.Damaged => "language.repair",
        _ when notice is "language.offline" or "language.timeout" or "language.denied" or "language.invalid"
            or "language.unpublished" => "language.retry",
        _ => "language.download",
    });
    public string RemoveLabel => text.Get("language.remove");
    public string ConfirmLabel => text.Get("language.confirm");
    public string CancelLabel => text.Get("language.cancel");
    public string ConfirmText => string.Format(text.Get("language.removeConfirm"), selected.Name);
    public string State => text.Get(installation switch
    {
        Installation.Missing => "language.missing",
        Installation.Damaged => "language.damaged",
        _ when selected.Locale == English => "language.builtIn",
        _ when selected.Locale == active => "language.current",
        _ => "language.installed",
    });
    public bool Confirming => confirming;
    public bool Busy => operation is not null;
    public int Progress => progress;
    public bool CanUse => !closed && !Busy && !confirming &&
        (selected.Locale != active || selected.Locale != saved || installation != Installation.Installed);
    public bool CanRemove => !closed && !Busy && !confirming && selected.Locale != English &&
        selected.Locale != active && selected.Locale != saved &&
        installation != Installation.Missing;
    public string Status => Busy
        ? progress >= 99 ? text.Get("language.verifying") : string.Format(text.Get("language.downloading"), selected.Name, progress)
        : notice is not null ? string.Format(text.Get(notice), selected.Name) : "";
    public bool HasStatus => Status.Length != 0;

    internal Task UseAsync()
    {
        if (!CanUse)
        {
            return pending;
        }

        pending = InstallOrSelectAsync();
        return pending;
    }

    private async Task InstallOrSelectAsync()
    {
        using var current = new CancellationTokenSource();
        operation = current;
        string locale = selected.Locale;
        notice = null;
        progress = 0;
        Update();

        try
        {
            if (installation != Installation.Installed)
            {
                var reporter = new Progress<int>(value =>
                {
                    if (operation == current && value > progress)
                    {
                        progress = value;
                        OnPropertyChanged(nameof(Progress));
                        OnPropertyChanged(nameof(Status));
                    }
                });
                await store.DownloadAsync(locale, reporter, current.Token);
            }

            current.Token.ThrowIfCancellationRequested();
            var messages = InspectSelected();

            if (locale != English && messages is null)
            {
                throw new InvalidDataException();
            }

            store.Select(locale);
            saved = active = locale;
            text.ApplyLanguage(active, messages);
        }
        catch (OperationCanceledException)
        {
            notice = current.IsCancellationRequested ? "language.cancelled" : "language.timeout";
        }
        catch (Exception error) when (IsFileError(error) || error is HttpRequestException)
        {
            ReportError(error);
        }
        finally
        {
            operation = null;
            RefreshRows();
            Update();
        }
    }

    private IReadOnlyDictionary<string, string>? InspectSelected()
    {
        installation = Installation.Missing;
        installation = InspectPack(selected.Locale, out var bytes);
        return bytes is not null && PresentationText.TryReadPack(bytes, selected.Locale, out var messages)
            ? messages : null;
    }

    private Installation InspectPack(string locale, out byte[]? bytes)
    {
        bytes = store.ReadInstalled(locale);

        if (locale == English || bytes is not null)
        {
            return Installation.Installed;
        }

        return store.Exists(locale) ? Installation.Damaged : Installation.Missing;
    }

    private void ConfirmRemoval(bool value)
    {
        confirming = value;
        Update();
    }

    private void Remove()
    {
        if (!confirming || closed || Busy)
        {
            return;
        }

        confirming = false;

        try
        {
            store.Remove(selected.Locale);
            installation = Installation.Missing;
            UpdateRow(SelectedRow, installation);
            notice = "language.removed";
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidOperationException)
        {
            ReportError(error);
        }

        Update();
    }

    private static bool IsFileError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException;

    private void ReportError(Exception error)
    {
        notice = error switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout } => "language.timeout",
            HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "language.unpublished",
            HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "language.denied",
            HttpRequestException => "language.offline",
            InvalidDataException => "language.invalid",
            _ => "language.io",
        };
        Update();
    }

    private void Update()
    {
        OnPropertyChanged(string.Empty);
        UseCommand.NotifyCanExecuteChanged();
    }

    internal async Task CloseAsync()
    {
        closed = true;
        operation?.Cancel();
        await pending;
        store.Dispose();
    }
}
