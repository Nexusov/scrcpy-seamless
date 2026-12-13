using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ScrcpySeamless.Core.Configuration;
using ScrcpySeamless.Desktop.Presentation;

namespace ScrcpySeamless.Desktop;

public partial class MainWindow
{
    private DesktopShortcutPreferences? assignedKeys;

    private void OnCommandGesture(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.K || args.KeyModifiers != KeyModifiers.Control ||
            KeyBindings.Any(binding => binding.Gesture?.Matches(args) == true))
        {
            return;
        }

        args.Handled = true;
        OpenCommands(sender, args);
    }

    private async void OpenCommands(object? sender, RoutedEventArgs args)
    {
        var shell = (ShellViewModel)DataContext!;
        var query = new TextBox { PlaceholderText = shell.CommandsLabel };
        var results = new ListBox();
        AutomationProperties.SetName(query, shell.CommandsLabel);
        AutomationProperties.SetName(results, shell.CommandsLabel);
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(12), RowSpacing = 8 };
        Grid.SetRow(results, 1);
        body.Children.Add(query);
        body.Children.Add(results);
        var dialog = new Window
        {
            Title = shell.CommandsLabel,
            Width = 540,
            Height = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = body,
        };
        var index = BuildCommandIndex(shell).ToList();
        List<SearchEntry> visible = [];
        void Filter()
        {
            string term = query.Text?.Trim() ?? "";
            visible = index.Where(entry => entry.Label.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            results.ItemsSource = visible.Select(entry => entry.Label).ToArray();
            results.SelectedIndex = visible.Count == 0 ? -1 : 0;
        }

        void Choose()
        {
            int selected = results.SelectedIndex;

            if (selected >= 0 && selected < visible.Count)
            {
                dialog.Close(visible[selected]);
            }
        }

        query.TextChanged += (_, _) => Filter();
        results.DoubleTapped += (_, _) => Choose();
        dialog.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.Key == Key.Escape)
            {
                key.Handled = true;
                dialog.Close();
            }

            if (key.Key == Key.Enter)
            {
                key.Handled = true;
                Choose();
            }

            if (query.IsFocused && visible.Count > 0 && key.Key is Key.Down or Key.Up)
            {
                key.Handled = true;
                int next = results.SelectedIndex + (key.Key == Key.Down ? 1 : -1);
                results.SelectedIndex = Math.Clamp(next, 0, visible.Count - 1);
                results.ScrollIntoView(results.SelectedIndex);
            }
        }, RoutingStrategies.Tunnel);
        dialog.Opened += (_, _) => query.Focus();
        Filter();
        var selected = await dialog.ShowDialog<SearchEntry?>(this);
        selected?.Execute();
    }

    internal sealed record SearchEntry(string Label, Action Execute);

    internal IEnumerable<SearchEntry> BuildCommandIndex(ShellViewModel shell)
    {
        string WithKey(string title, string command) => assignedKeys?.EffectiveBinding(command) is { Length: > 0 } key
            ? $"{title} · {key}" : title;
        yield return new(WithKey(shell.DevicesLabel, DesktopCommandIds.ShowDevices), shell.ShowDevices);
        yield return new(WithKey(shell.SettingsLabel, DesktopCommandIds.ShowSettings), shell.ShowSettings);
        yield return new(WithKey(shell.Settings.SearchLabel, DesktopCommandIds.FocusSettingsSearch), FocusSettingsSearch);

        if (shell.IsProfilesAvailable)
        {
            yield return new(shell.ProfilesLabel, shell.ShowProfiles);
        }

        if (shell.IsDiagnosticsAvailable)
        {
            yield return new(shell.DiagnosticsLabel, shell.ShowDiagnostics);
        }

        if (shell.IsSessionsAvailable)
        {
            yield return new(shell.SessionsLabel, shell.ShowSessions);
        }

        var devices = shell.Devices;
        if (devices.SessionActions is { } session)
        {
            string hint = session.MirrorAction.Enabled ? "" : $" · {session.MirrorAction.Hint}";
            yield return new(session.StartLabel + hint, shell.ShowDevices);
        }

        foreach (var device in devices.ObservedDevices)
        {
            yield return new(device.Label, () =>
            {
                shell.ShowDevices();

                if (devices.ObservedDevices.Contains(device))
                {
                    devices.SelectedDeviceChoice = device;
                }
            });
        }

        if (devices.LaunchTools is { } tools)
        {
            foreach (var app in tools.Matches)
            {
                yield return new($"{app.Label} · {app.Package}", () =>
                {
                    shell.ShowDevices();
                    tools.Chosen = app;
                });
            }
        }

        foreach (var row in shell.Settings.SearchableOptions)
        {
            yield return new($"{row.Label} · --{row.Id}", () =>
            {
                shell.ShowSettings();
                shell.Settings.ShowMirroringCommand.Execute(null);
                shell.Settings.SelectedCategory = shell.Settings.Categories[0];
                shell.Settings.SearchText = row.Id;
            });
        }
    }
}
