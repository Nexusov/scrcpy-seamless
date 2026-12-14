using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ScrcpySeamless.Desktop;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

/// <summary>Exercises the custom caption without controlling a user's desktop.</summary>
public sealed class WindowCaptionTests
{
    [AvaloniaFact]
    public void CompactCaptionExposesDragRoleAndKeyboardWindowActions()
    {
        ShellViewModel shell = DesktopComposition.Create(
            new DesktopLaunchOptions(true, AppTheme.System, null, false), _ => { });
        MainWindow window = new(shell) { Width = 660, Height = 460 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Assert.Equal(WindowDecorations.BorderOnly, window.WindowDecorations);
            Assert.True(window.ExtendClientAreaToDecorationsHint);
            Assert.True(window.CanResize);
            Assert.Equal(WindowDecorationsElementRole.TitleBar,
                WindowDecorationProperties.GetElementRole(window.FindControl<Border>("TitleDragArea")!));
            Button maximize = window.FindControl<Button>("MaximizeWindowButton")!;
            Assert.Equal(WindowDecorationsElementRole.MaximizeButton, WindowDecorationProperties.GetElementRole(maximize));
            Assert.Equal(shell.Text.Get("window.maximize"), AutomationProperties.GetName(maximize));
            Assert.True(maximize.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(WindowState.Maximized, window.WindowState);
            Assert.Equal(shell.Text.Get("window.restore"), AutomationProperties.GetName(maximize));
            Assert.True(window.FindControl<PathIcon>("RestoreGlyph")!.IsVisible);
            Assert.False(window.FindControl<PathIcon>("MaximizeGlyph")!.IsVisible);

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(WindowState.Normal, window.WindowState);
            Assert.Equal(shell.Text.Get("window.maximize"), AutomationProperties.GetName(maximize));
            Button minimize = window.FindControl<Button>("MinimizeWindowButton")!;
            Assert.Equal(shell.Text.Get("window.minimize"), AutomationProperties.GetName(minimize));
            Assert.True(minimize.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(WindowState.Minimized, window.WindowState);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CloseButtonRespectsCancellationThroughNormalWindowClosing()
    {
        ShellViewModel shell = DesktopComposition.Create(
            new DesktopLaunchOptions(true, AppTheme.System, null, false), _ => { });
        MainWindow window = new(shell);
        bool requested = false;
        void CancelClose(object? sender, WindowClosingEventArgs args)
        {
            requested = true;
            args.Cancel = true;
        }

        window.Show();
        window.Closing += CancelClose;
        try
        {
            window.UpdateLayout();
            Button close = window.FindControl<Button>("CloseWindowButton")!;
            Assert.Equal(shell.Text.Get("window.close"), AutomationProperties.GetName(close));
            Assert.True(close.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.True(requested);
            Assert.True(window.IsVisible);
        }
        finally
        {
            window.Closing -= CancelClose;
            window.Close();
        }
    }
}
