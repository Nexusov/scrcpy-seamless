using System.Collections.ObjectModel;
using System.Windows.Input;
using ScrcpySeamless.Core;
using ScrcpySeamless.Core.Application.Activation;
using ScrcpySeamless.Core.Application.NativeHost;

namespace ScrcpySeamless.Desktop.Presentation;

/// <summary>Owns bounded independent child entries; selection never transfers lifetime ownership.</summary>
public sealed class SessionsWorkspaceViewModel : ObservableViewModel
{
    public const int MaximumEntries = 8;
    private readonly ControlCenterSessions registry = new();
    private readonly Func<DeviceSessionViewModel> createSession;
    private readonly Action<DeviceSessionViewModel?> selectSession;
    private readonly PresentationText text;
    private readonly ObservableCollection<DeviceSessionViewModel> entries = [];
    private DeviceSessionViewModel? selectedSession;
    private bool shuttingDown;
    private string? statusKey;

    public SessionsWorkspaceViewModel(Func<DeviceSessionViewModel> createSession,
        Action<DeviceSessionViewModel?> selectSession, PresentationText text)
    {
        this.createSession = createSession;
        this.selectSession = selectSession;
        this.text = text;
        text.Track(this);
        Entries = new ReadOnlyObservableCollection<DeviceSessionViewModel>(entries);
        NewSessionCommand = new ActionCommand(() => AddSession());
        RemoveSessionCommand = new ActionCommand(() => RemoveSelected());
        AddSession();
    }

    internal event Action? OtherSessionOwnershipChanged;
    public ReadOnlyObservableCollection<DeviceSessionViewModel> Entries { get; }
    public ICommand NewSessionCommand { get; }
    public ICommand RemoveSessionCommand { get; }
    public string GridLabel => text.Get("grid.open");
    public string DetailsLabel => text.Get("grid.close");
    public string GridHint => text.Get("grid.hint");
    public string GridEmpty => text.Get("grid.empty");
    public string PreviewUnavailable => text.Get("grid.unavailable");
    public string Title => text.Get("sessions.title");
    public string Description => text.Get(Entries.Count == 0 ? "sessions.empty" : "sessions.description");
    public string SelectionLabel => text.Get("sessions.selection");
    public string NewLabel => text.Get("sessions.new");
    public string RemoveLabel => text.Get("sessions.remove");
    public string Status => statusKey is null ? string.Empty : text.Get(statusKey);
    public bool HasStatus => statusKey is not null;
    public bool CanAdd => !shuttingDown && Entries.Count < MaximumEntries;
    public bool CanRemove => !shuttingDown && SelectedSession is { HasOwnedSession: false };

    public DeviceSessionViewModel? SelectedSession
    {
        get => selectedSession;
        set
        {
            if (value is null && Entries.Count > 0 || value is not null && !Entries.Contains(value))
            {
                return;
            }

            if (!SetProperty(ref selectedSession, value))
            {
                return;
            }

            selectSession(value);

            OnPropertyChanged(nameof(CanRemove));
        }
    }

    private void SetStatus(string? key)
    {
        statusKey = key;
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(HasStatus));
    }

    public DeviceSessionViewModel? AddSession()
    {
        if (!CanAdd)
        {
            return null;
        }

        DeviceSessionViewModel entry = createSession();
        entry.AttachOwnershipRegistry(registry);
        entry.PropertyChanged += EntryChanged;
        entries.Add(entry);
        SelectedSession = entry;
        SetStatus(CanAdd ? null : "sessions.limit");
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(CanAdd));
        return entry;
    }

    public bool RemoveSelected()
    {
        if (!CanRemove || SelectedSession is not { } entry)
        {
            return false;
        }

        entry.PropertyChanged -= EntryChanged;
        entries.Remove(entry);
        SelectedSession = Entries.FirstOrDefault();

        if (statusKey == "sessions.limit")
        {
            SetStatus(null);
        }

        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(SelectedSession));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(CanRemove));
        return true;
    }

    private void EntryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(DeviceSessionViewModel.HasOwnedSession))
        {
            OnPropertyChanged(nameof(CanRemove));
            if (!ReferenceEquals(sender, SelectedSession))
            {
                OtherSessionOwnershipChanged?.Invoke();
            }
        }
    }

    public Task<NativeFocusOutcome> FocusSessionAsync(SessionId sessionId, CancellationToken cancellationToken = default)
    {
        DeviceSessionViewModel? entry = Entries.FirstOrDefault(item => item.CurrentSessionId == sessionId);
        return entry?.FocusSessionAsync(sessionId, cancellationToken)
            ?? Task.FromResult(NativeFocusOutcome.InvalidState);
    }

    public async Task<bool> ShutdownAsync()
    {
        shuttingDown = true;
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(CanRemove));
        bool[] settled = await Task.WhenAll(Entries.Select(SettleEntryAsync));
        bool success = settled.All(item => item);
        SetStatus(success ? "sessions.closed" : "sessions.cleanupPending");
        return success;
    }

    private static async Task<bool> SettleEntryAsync(DeviceSessionViewModel entry)
    {
        try
        {
            return await entry.ShutdownAsync();
        }
        catch
        {
            // An unexpected adapter fault never releases the retained entry.
            return false;
        }
    }

    public void ResumeAfterFailedShutdown()
    {
        shuttingDown = false;
        foreach (DeviceSessionViewModel entry in Entries)
        {
            entry.ResumeAfterFailedShutdown();
        }

        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(CanRemove));
    }
}
