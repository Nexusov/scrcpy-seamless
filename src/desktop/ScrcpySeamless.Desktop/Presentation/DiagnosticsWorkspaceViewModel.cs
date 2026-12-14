using System.Collections.ObjectModel;
using System.Windows.Input;
using ScrcpySeamless.Core.Application.Diagnostics;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed record SessionDiagnosticRow(string Label, IReadOnlyList<StatusMetric> Facts);

/// <summary>Explicit bounded snapshots over existing owners, never another protocol consumer.</summary>
public sealed class DiagnosticsWorkspaceViewModel : ObservableViewModel
{
    private readonly SessionsWorkspaceViewModel? sessions;
    private readonly PresentationText text;
    private readonly ObservableCollection<SessionDiagnosticRow> rows = [];

    public DiagnosticsWorkspaceViewModel(SessionsWorkspaceViewModel? sessions, PresentationText text,
        DiagnosticExportViewModel? export = null)
    {
        this.sessions = sessions;
        this.text = text;
        text.Track(this);
        Export = export;
        Rows = new ReadOnlyObservableCollection<SessionDiagnosticRow>(rows);
        RefreshCommand = new ActionCommand(Refresh);
    }

    public ReadOnlyObservableCollection<SessionDiagnosticRow> Rows { get; }
    public DiagnosticExportViewModel? Export { get; private set; }
    public bool HasExport => Export is not null;
    public ICommand RefreshCommand { get; }
    public string Title => text.Get("diagnostics.title");
    public string Description => text.Get("diagnostics.description");
    public string RefreshLabel => text.Get("diagnostics.refresh");
    public string EmptyLabel => text.Get("diagnostics.empty");
    public bool IsEmpty => rows.Count == 0;

    /// <summary>Explicit detached capture over the existing projections, without another lifecycle reader.</summary>
    public IReadOnlyList<SessionEvidenceSnapshot> CaptureSnapshots() =>
        sessions is null ? [] : Array.AsReadOnly(sessions.Entries.Select(entry => entry.CaptureSessionEvidence()).ToArray());

    public void AttachExport(ILocalDiagnosticWriter writer, Func<CancellationToken, Task<string?>> chooseNewDestination)
    {
        if (Export is not null)
        {
            throw new InvalidOperationException("The diagnostic exporter is already attached.");
        }
        Export = new(CaptureSnapshots, writer, chooseNewDestination, text);
        OnPropertyChanged(nameof(Export));
        OnPropertyChanged(nameof(HasExport));
    }

    internal override void RefreshLanguage()
    {
        Refresh();
        base.RefreshLanguage();
    }

    public void Refresh()
    {
        rows.Clear();

        if (sessions is null)
        {
            return;
        }

        foreach (DeviceSessionViewModel entry in sessions.Entries)
        {
            SessionEvidenceSnapshot evidence = entry.CaptureSessionEvidence();
            StatusMetric stage = new("diagnostics.owner", text.Get("diagnostics.owner"),
                text.Get($"diagnostics.stage.{evidence.ObservationStage}"));

            if (evidence.ObservationStage == SessionObservationStage.NoSession)
            {
                rows.Add(new SessionDiagnosticRow(entry.SessionLabel, [stage]));
                continue;
            }

            string result = evidence.TerminalResult is { } terminal
                ? text.Get($"diagnostics.reason.{terminal.Reason}")
                : text.Get($"diagnostics.result.{evidence.CompletionState}");
            rows.Add(new SessionDiagnosticRow(entry.SessionLabel,
            [
                stage,
                new("diagnostics.completion", text.Get("diagnostics.completion"), result),
                new("diagnostics.cleanup", text.Get("diagnostics.cleanup"),
                    text.Get($"diagnostics.cleanup.{evidence.Cleanup.State}")),
                new("diagnostics.video", text.Get("devices.video"), entry.VideoEvidence),
                new("diagnostics.audio", text.Get("devices.audio"), entry.AudioEvidence),
                new("diagnostics.control", text.Get("devices.control"), entry.ControlEvidence),
            ]));
        }

        OnPropertyChanged(nameof(IsEmpty));
    }
}
