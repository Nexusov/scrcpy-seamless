using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Desktop.Views;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed class SettingsNavigationTests
{
    [AvaloniaFact]
    public void TabTraversalKeepsTheOptionOrderAcrossVirtualPages()
    {
        var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, null, true), _ => { });
        var window = new MainWindow(shell) { Width = 800, Height = 500 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var view = Assert.Single(window.GetVisualDescendants().OfType<SettingsView>());
            var search = view.FindControl<TextBox>("OptionSearch")!;
            var cards = view.GetVisualDescendants().OfType<OptionRowView>();
            Assert.True(search.Focus());
            const int sampleSize = 12;
            var rows = shell.Settings.VisibleRows.Take(sampleSize).ToArray();
            Assert.True(cards.Count() < rows.Length);

            void MoveTo(OptionRowViewModel target, RawInputModifiers modifiers)
            {
                var current = cards.SingleOrDefault(card => card.IsKeyboardFocusWithin)?.DataContext;
                const int maxStopsPerCard = 5;

                for (int step = 0; step < maxStopsPerCard; step++)
                {
                    window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                    window.UpdateLayout();

                    if (!cards.Any(card => card.DataContext == current && card.IsKeyboardFocusWithin))
                    {
                        break;
                    }
                }

                Assert.Same(target, Assert.Single(cards, card => card.IsKeyboardFocusWithin).DataContext);
            }

            foreach (var row in rows)
            {
                MoveTo(row, RawInputModifiers.None);
            }

            foreach (var row in rows.Reverse().Skip(1))
            {
                MoveTo(row, RawInputModifiers.Shift);
            }

            window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
            window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
            Assert.True(search.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsVirtualizeCardsWithoutLosingDraftOrHelpState()
    {
        var shell = DesktopComposition.Create(new DesktopLaunchOptions(true, AppTheme.System, null, false), _ => { });
        var window = new MainWindow(shell) { Width = 1080, Height = 720 };
        window.Show();
        try
        {
            shell.ShowSettings();
            window.UpdateLayout();
            var view = Assert.Single(window.GetVisualDescendants().OfType<SettingsView>());
            var scroll = view.FindControl<ScrollViewer>("OptionScroll")!;
            var rows = shell.Settings.VisibleRows;
            var realized = view.GetVisualDescendants().OfType<OptionRowView>();
            Assert.InRange(realized.Count(), 1, rows.Count / 2);
            var first = Assert.Single(realized, card => card.DataContext == rows[0]);
            first.FindControl<TextBox>("OptionEditor")!.Text = "1024";
            window.UpdateLayout();
            Assert.Single(first.GetVisualDescendants().OfType<Expander>()).IsExpanded = true;
            window.UpdateLayout();
            scroll.ScrollToEnd();
            window.UpdateLayout();
            Assert.Contains(realized, card => card.DataContext == rows[^1]);
            Assert.All(realized.Where(card => card.IsVisible && card.DataContext != rows[0]), card =>
                Assert.False(Assert.Single(card.GetVisualDescendants().OfType<Expander>()).IsExpanded));
            scroll.ScrollToHome();
            window.UpdateLayout();
            var restored = Assert.Single(realized, card => card.DataContext == rows[0]);
            Assert.True(Assert.Single(restored.GetVisualDescendants().OfType<Expander>()).IsExpanded);
            Assert.Equal("1024", restored.FindControl<TextBox>("OptionEditor")!.Text);
        }
        finally
        {
            window.Close();
        }
    }
}
