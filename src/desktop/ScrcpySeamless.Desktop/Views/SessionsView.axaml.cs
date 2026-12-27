using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ScrcpySeamless.Core.Application.NativeHost;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Infrastructure.NativeHost;

namespace ScrcpySeamless.Desktop.Views;

public partial class SessionsView : UserControl
{
    private sealed record Tile(DeviceSessionViewModel Entry, INativeSession Session,
        Button Button, Grid Preview, TextBlock Name, TextBlock Placeholder, MirrorThumbnail Thumbnail) : IDisposable
    {
        private LinuxMirrorThumbnail? capture;
        private Image? image;
        private WriteableBitmap? bitmap;
        private bool sampling;

        internal async Task RefreshLinuxAsync(int width, int height)
        {
            if (sampling)
            {
                return;
            }

            capture ??= LinuxMirrorThumbnail.Create(Session);

            if (capture is null)
            {
                return;
            }

            sampling = true;
            var current = capture;
            LinuxMirrorThumbnail.Frame? frame;

            try
            {
                frame = await current.CaptureAsync(width, height);
            }
            finally
            {
                sampling = false;
            }

            if (capture != current || Session.Completion.IsCompleted || Entry.PreviewSource != Session)
            {
                return;
            }

            Placeholder.IsVisible = frame is null;

            if (frame is null)
            {
                ClearImage();
                return;
            }

            if (image is null)
            {
                image = new Image { Stretch = Stretch.Uniform };
                Preview.Children.Add(image);
            }

            PixelSize size = new(frame.Width, frame.Height);

            if (bitmap?.PixelSize != size)
            {
                ClearImage();
                bitmap = new(size, new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Opaque);
                image.Source = bitmap;
            }

            using var buffer = bitmap.Lock();
            int stride = frame.Width * 4;

            for (int row = 0; row < frame.Height; ++row)
            {
                Marshal.Copy(frame.Bgra, row * stride, buffer.Address + row * buffer.RowBytes, stride);
            }

            image.InvalidateVisual();
        }

        private void ClearImage()
        {
            if (image is not null)
            {
                image.Source = null;
            }

            bitmap?.Dispose();
            bitmap = null;
        }

        public void Dispose()
        {
            capture?.Dispose();
            capture = null;
            ClearImage();
            Thumbnail.Dispose();
        }
    }

    // DWM updates continuously. Linux grabs at most one scaled mirror frame per tile per tick.
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly List<Tile> tiles = [];

    public SessionsView()
    {
        InitializeComponent();
        refresh.Tick += (_, _) => RefreshGrid();
        DetachedFromVisualTree += (_, _) => HideGrid();
        DataContextChanged += (_, _) => HideGrid();
        SizeChanged += (_, _) => RefreshGrid();
        KeyDown += (_, args) =>
        {
            if (Gallery.IsVisible && args.Key == Key.Escape)
            {
                args.Handled = true;
                CloseGridClicked(this, args);
            }
        };
    }

    private void OpenGridClicked(object? sender, RoutedEventArgs args)
    {
        SessionDetails.IsVisible = false;
        Gallery.IsVisible = true;
        refresh.Start();
        RefreshGrid();
        CloseGrid.Focus();
    }

    private void CloseGridClicked(object? sender, RoutedEventArgs args)
    {
        HideGrid();
        OpenGrid.Focus();
    }

    private void HideGrid()
    {
        refresh.Stop();
        RemoveTiles();
        Gallery.IsVisible = false;
        SessionDetails.IsVisible = true;
    }

    private void RemoveTiles()
    {
        foreach (var tile in tiles)
        {
            tile.Dispose();
        }

        tiles.Clear();
        Tiles.Children.Clear();
    }

    internal void RefreshGrid()
    {
        if (!Gallery.IsVisible || DataContext is not SessionsWorkspaceViewModel workspace ||
            TopLevel.GetTopLevel(this) is not { } target)
        {
            return;
        }

        var sources = workspace.Entries.Select(entry => (Entry: entry, Session: entry.PreviewSource))
            .Where(item => item.Session is { Completion.IsCompleted: false }).ToArray();

        if (sources.Length != tiles.Count || sources.Where((source, index) =>
            !ReferenceEquals(tiles[index].Session, source.Session)).Any())
        {
            RemoveTiles();

            foreach (var (entry, session) in sources)
            {
                AddTile(workspace, entry, session!);
            }
        }

        EmptyGrid.IsVisible = tiles.Count == 0;
        Tiles.Columns = tiles.Count switch { 0 or 1 => 1, <= 4 => 2, <= 6 when Bounds.Width > 720 => 3, <= 6 => 2, _ => 4 };
        nint handle = target.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } platform ? platform.Handle : 0;
        double scale = target.RenderScaling;

        foreach (var tile in tiles)
        {
            tile.Name.Text = tile.Entry.SessionLabel;
            AutomationProperties.SetName(tile.Button, $"{tile.Entry.FocusLabel} · {tile.Name.Text}");
            tile.Placeholder.Text = workspace.PreviewUnavailable;
            tile.Button.Classes.Set("primary", tile.Entry == workspace.SelectedSession);
            var view = tile.Preview;
            var point = view.TranslatePoint(default, target);

            if (point is not { } origin || !IsEffectivelyVisible)
            {
                tile.Dispose();
                continue;
            }

            int width = (int)Math.Floor(view.Bounds.Width * scale);
            int height = (int)Math.Floor(view.Bounds.Height * scale);

            if (OperatingSystem.IsLinux())
            {
                _ = tile.RefreshLinuxAsync(width, height);
                continue;
            }

            bool shown = tile.Thumbnail.Update(tile.Session, handle,
                (int)Math.Ceiling(origin.X * scale), (int)Math.Ceiling(origin.Y * scale), width, height);
            tile.Placeholder.IsVisible = !shown;
        }
    }

    private void AddTile(SessionsWorkspaceViewModel workspace, DeviceSessionViewModel entry, INativeSession session)
    {
        var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };
        var unavailable = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        };
        var preview = new Grid { Background = Brushes.Black, Children = { unavailable } };
        unavailable.Foreground = Brushes.White;
        Grid.SetRow(title, 1);
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(3),
            Padding = new Thickness(5),
            Content = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 4, Children = { preview, title } },
        };
        button.Click += async (_, _) =>
        {
            if (entry.PreviewSource == session && !session.Completion.IsCompleted)
            {
                workspace.SelectedSession = entry;
                await workspace.FocusSessionAsync(session.SessionId);
            }
        };

        tiles.Add(new Tile(entry, session, button, preview, title, unavailable, new MirrorThumbnail()));
        Tiles.Children.Add(button);
    }
}
