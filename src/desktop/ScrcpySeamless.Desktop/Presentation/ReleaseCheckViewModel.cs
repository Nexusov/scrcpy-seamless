using System.Globalization;
using System.Windows.Input;
using ScrcpySeamless.Core.Application.Updates;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed class ReleaseChannelChoice(ReleaseChannel value, PresentationText text, string key) : LocalizedChoice(text, key)
{
    public ReleaseChannel Channel { get; } = value;
}

/// <summary>One bounded check at a time, shared by startup and manual checks.</summary>
public sealed class ReleaseCheckViewModel : ObservableViewModel
{
    private const string ReleasePath = "/Nexusov/scrcpy-seamless/releases/tag/";
    private readonly IReleaseChecker checker;
    private readonly PresentationText text;
    private readonly Func<Uri, CancellationToken, Task> openReleaseLink;
    private readonly Func<string, PortableReleaseAsset?, CancellationToken, Task>? installUpdate;
    private readonly AsyncActionCommand checkCommand;
    private readonly AsyncActionCommand cancelCommand;
    private readonly AsyncActionCommand openCommand;
    private readonly AsyncActionCommand updateCommand;
    private CancellationTokenSource? requestCancellation;
    private CancellationTokenSource? navigationCancellation;
    private Task activeCheck = Task.CompletedTask;
    private Task activeNavigation = Task.CompletedTask;
    private ReleaseChannelChoice channel;
    private ReleaseCheckStatus? resultStatus;
    private Uri? releaseUri;
    private string releaseVersion = string.Empty;
    private PortableReleaseAsset? portableAsset;
    private bool checking;
    private bool cancelling;
    private bool opening;
    private bool installing;
    private bool closed;
    private bool updateAvailable;

    public ReleaseCheckViewModel(IReleaseChecker checker, string currentProductVersion,
        PresentationText text, Func<Uri, CancellationToken, Task> openReleaseLink,
        Func<string, PortableReleaseAsset?, CancellationToken, Task>? installUpdate = null)
    {
        this.checker = checker;
        this.text = text;
        text.Track(this);
        this.openReleaseLink = openReleaseLink;
        this.installUpdate = installUpdate;
        CurrentVersion = currentProductVersion;
        Channels = Array.AsReadOnly(new[]
        {
            new ReleaseChannelChoice(ReleaseChannel.Stable, text, "releaseCheck.channel.stable"),
            new ReleaseChannelChoice(ReleaseChannel.Prerelease, text, "releaseCheck.channel.prerelease"),
        });
        bool validVersion = SemanticVersion.TryParse(CurrentVersion, out SemanticVersion? version);
        channel = version?.IsPrerelease == true ? Channels[1] : Channels[0];
        checkCommand = new AsyncActionCommand(CheckAsync, () => CanCheck, ReportUnexpectedFailure);
        cancelCommand = new AsyncActionCommand(() => { CancelCheck(); return Task.CompletedTask; },
            () => CanCancel, ReportUnexpectedFailure);
        openCommand = new AsyncActionCommand(OpenReleaseAsync, () => CanOpenRelease, ReportUnexpectedFailure);
        updateCommand = new AsyncActionCommand(() => OpenReleaseAsync(install: installUpdate is not null),
            () => UpdateAvailable && CanOpenRelease, ReportUnexpectedFailure);

        if (!validVersion)
        {
            resultStatus = ReleaseCheckStatus.InvalidRequest;
        }
    }

    public string CurrentVersion { get; }
    public string Title => text.Get("releaseCheck.title");
    public string Description => text.Get("releaseCheck.description");
    public string CurrentVersionLabel => string.Format(CultureInfo.CurrentCulture, text.Get("releaseCheck.current"), CurrentVersion);
    public string InstalledVersionLabel => string.Format(CultureInfo.CurrentCulture,
        text.Get("releaseCheck.current"), CurrentVersion.Split('+', 2)[0]);
    public string ChannelLabel => text.Get("releaseCheck.channel");
    public string CheckLabel => text.Get("releaseCheck.check");
    public string CancelLabel => text.Get("releaseCheck.cancel");
    public string OpenLabel => text.Get("releaseCheck.open");
    public string UpdateLabel => text.Get(installing ? "releaseCheck.preparing" : "releaseCheck.available");
    public string InstallLabel => text.Get(portableAsset is null ? "releaseCheck.installHelp" : "releaseCheck.installAction");
    public string PublishedVersionLabel => string.Format(CultureInfo.CurrentCulture, text.Get("releaseCheck.published"), ReleaseVersion);
    public bool ShowInstall => installUpdate is not null && UpdateAvailable;
    public bool UpdateAvailable => updateAvailable;
    public string ReleaseVersion => releaseVersion;
    public bool HasReleaseVersion => releaseVersion.Length != 0;
    public IReadOnlyList<ReleaseChannelChoice> Channels { get; }
    public ICommand CheckCommand => checkCommand;
    public ICommand CancelCommand => cancelCommand;
    public ICommand OpenReleaseCommand => openCommand;
    public ICommand UpdateCommand => updateCommand;
    public bool IsChecking => checking;
    public bool CanChooseChannel => !checking && !opening && !closed;
    public bool CanCheck => !closed && !checking && !opening && SemanticVersion.TryParse(CurrentVersion, out _);
    public bool CanCancel => checking && !cancelling && !closed;
    public bool CanOpenRelease => !closed && !checking && !opening && releaseUri is not null;
    public ReleaseCheckStatus? ResultStatus => resultStatus;
    public string Status => text.Get(installing ? "releaseCheck.installing" : checking
        ? cancelling ? "releaseCheck.cancelling" : "releaseCheck.checking"
        : resultStatus is { } status ? $"releaseCheck.status.{status}" : "releaseCheck.idle");

    public ReleaseChannelChoice SelectedChannel
    {
        get => channel;
        set
        {
            if (CanChooseChannel && Channels.Contains(value) && SetProperty(ref channel, value))
            {
                ClearRelease();
                NotifyState();
            }
        }
    }

    /// <summary>Repeated command delivery joins the active request, never starts another check.</summary>
    public Task CheckAsync()
    {
        if (checking)
        {
            return activeCheck;
        }

        if (!CanCheck)
        {
            return Task.CompletedTask;
        }
        CancellationTokenSource cancellation = new();
        requestCancellation = cancellation;
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        activeCheck = completion.Task;
        checking = true;
        cancelling = false;
        ClearRelease();
        NotifyState();
        _ = CompleteCheckAsync(cancellation, SelectedChannel.Channel, completion);
        return completion.Task;
    }

    private void ClearRelease()
    {
        releaseUri = null;
        releaseVersion = string.Empty;
        portableAsset = null;
        updateAvailable = false;
        resultStatus = SemanticVersion.TryParse(CurrentVersion, out _) ? null : ReleaseCheckStatus.InvalidRequest;
    }

    private async Task CompleteCheckAsync(CancellationTokenSource cancellation,
        ReleaseChannel selectedChannel, TaskCompletionSource completion)
    {
        try
        {
            await RunCheckAsync(cancellation, selectedChannel);
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    public void CancelCheck()
    {
        if (!CanCancel)
        {
            return;
        }
        cancelling = true;
        NotifyState();
        requestCancellation?.Cancel();
    }

    private async Task RunCheckAsync(CancellationTokenSource cancellation, ReleaseChannel selectedChannel)
    {
        ReleaseCheckResult result;

        try
        {
            result = cancellation.IsCancellationRequested ? new(ReleaseCheckStatus.Cancelled)
                : await checker.CheckAsync(new(CurrentVersion, selectedChannel), cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            result = new(ReleaseCheckStatus.Cancelled);
        }
        catch (Exception)
        {
            result = new(ReleaseCheckStatus.Unavailable);
        }

        if (!closed && !cancellation.IsCancellationRequested)
        {
            bool hasRelease = result.Status is ReleaseCheckStatus.UpdateAvailable or ReleaseCheckStatus.NoNewerRelease;
            bool valid = Enum.IsDefined(result.Status) && (!hasRelease || IsTrustedRelease(result));
            resultStatus = valid ? result.Status : ReleaseCheckStatus.InvalidResponse;

            if (valid && hasRelease)
            {
                releaseUri = result.ReleaseUri;
                releaseVersion = result.Version!;
                updateAvailable = result.Status == ReleaseCheckStatus.UpdateAvailable;
                portableAsset = result.PortableAsset;
            }
        }
        else
        {
            resultStatus = ReleaseCheckStatus.Cancelled;
        }
        requestCancellation = null;
        cancellation.Dispose();
        checking = false;
        cancelling = false;
        NotifyState();
    }

    /// <summary>Only a click can hand a validated repository release URL to the platform adapter.</summary>
    public Task OpenReleaseAsync() => OpenReleaseAsync(install: false);

    private Task OpenReleaseAsync(bool install)
    {
        if (!CanOpenRelease)
        {
            return activeNavigation;
        }
        Uri uri = releaseUri!;
        CancellationTokenSource cancellation = new();
        navigationCancellation = cancellation;
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        activeNavigation = completion.Task;
        opening = true;
        installing = install;
        NotifyState();
        _ = CompleteNavigationAsync(uri, install, cancellation, completion);
        return completion.Task;
    }

    private async Task CompleteNavigationAsync(Uri uri, bool install, CancellationTokenSource cancellation,
        TaskCompletionSource completion)
    {
        try
        {
            await RunNavigationAsync(uri, install, cancellation);
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    private async Task RunNavigationAsync(Uri uri, bool install, CancellationTokenSource cancellation)
    {
        try
        {
            if (!cancellation.IsCancellationRequested)
            {
                if (install)
                {
                    await installUpdate!(releaseVersion, portableAsset, cancellation.Token);
                }
                else
                {
                    await openReleaseLink(uri, cancellation.Token);
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!closed)
            {
                resultStatus = ReleaseCheckStatus.Unavailable;
            }
        }
        navigationCancellation = null;
        cancellation.Dispose();
        opening = false;
        installing = false;
        NotifyState();
    }

    /// <summary>The composition must await this before disposing the checker or releasing the window owner.</summary>
    public async Task CloseAsync()
    {
        if (!closed)
        {
            closed = true;
            requestCancellation?.Cancel();
            navigationCancellation?.Cancel();
            releaseUri = null;
            updateAvailable = false;
            NotifyState();
        }

        await Task.WhenAll(activeCheck, activeNavigation);
    }

    private static bool IsTrustedRelease(ReleaseCheckResult result)
    {
        Uri? uri = result.ReleaseUri;

        if (!SemanticVersion.TryParse(result.Version, out _) || uri is null || !uri.IsAbsoluteUri ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.AbsolutePath.StartsWith(ReleasePath, StringComparison.Ordinal))
        {
            return false;
        }
        string tag = Uri.UnescapeDataString(uri.AbsolutePath[ReleasePath.Length..]);
        string version = tag.StartsWith('v') ? tag[1..] : tag;
        Uri expected = new("https://github.com" + ReleasePath + Uri.EscapeDataString(tag));
        return version == result.Version && uri.AbsoluteUri == expected.AbsoluteUri;
    }

    private void ReportUnexpectedFailure(Exception exception)
    {
        _ = exception;
        resultStatus = ReleaseCheckStatus.Unavailable;
        NotifyState();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(ResultStatus));
        OnPropertyChanged(nameof(IsChecking));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanChooseChannel));
        OnPropertyChanged(nameof(CanOpenRelease));
        OnPropertyChanged(nameof(ReleaseVersion));
        OnPropertyChanged(nameof(PublishedVersionLabel));
        OnPropertyChanged(nameof(InstallLabel));
        OnPropertyChanged(nameof(HasReleaseVersion));
        OnPropertyChanged(nameof(UpdateAvailable));
        OnPropertyChanged(nameof(UpdateLabel));
        OnPropertyChanged(nameof(ShowInstall));
        checkCommand.NotifyCanExecuteChanged();
        cancelCommand.NotifyCanExecuteChanged();
        openCommand.NotifyCanExecuteChanged();
        updateCommand.NotifyCanExecuteChanged();
    }
}
