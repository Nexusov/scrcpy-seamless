using System.Net;
using System.Text.Json;
using System.Windows.Input;
using ScrcpySeamless.Infrastructure.Localization;

namespace ScrcpySeamless.Desktop.Presentation;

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
                    text.ApplyLanguage(messages);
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
    }

    private static IReadOnlyList<LanguagePack> LoadCatalog()
    {
        using var stream = typeof(LanguageSettingsViewModel).Assembly.GetManifestResourceStream(
            "ScrcpySeamless.Desktop.Resources.LanguageCatalog.json")!;
        return JsonSerializer.Deserialize<LanguagePack[]>(stream)!;
    }

    public IReadOnlyList<LanguagePack> Choices { get; }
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
    public string Current => string.Format(text.Get("language.active"), Choices.Single(p => p.Locale == active).Name);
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
            text.ApplyLanguage(messages);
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
            Update();
        }
    }

    private IReadOnlyDictionary<string, string>? InspectSelected()
    {
        if (selected.Locale == English)
        {
            installation = Installation.Installed;
            return null;
        }

        installation = Installation.Missing;

        if (store.ReadInstalled(selected.Locale) is { } bytes &&
            PresentationText.TryReadPack(bytes, selected.Locale, out var messages))
        {
            installation = Installation.Installed;
            return messages;
        }

        if (store.Exists(selected.Locale))
        {
            installation = Installation.Damaged;
        }

        return null;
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
