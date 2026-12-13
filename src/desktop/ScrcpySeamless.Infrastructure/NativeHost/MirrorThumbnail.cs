using System.Runtime.InteropServices;
using ScrcpySeamless.Core.Application.NativeHost;

namespace ScrcpySeamless.Infrastructure.NativeHost;

/// <summary>One UI-thread DWM registration. It owns neither the window nor the session.</summary>
public sealed class MirrorThumbnail : IDisposable
{
    private nint thumbnail;
    private nint source;
    private nint destination;

    public bool Update(INativeSession session, nint target, int left, int top, int width, int height)
    {
        if (!OperatingSystem.IsWindows() || target == 0 || width <= 0 || height <= 0 ||
            session is not MachineNativeSession owned)
        {
            return Clear();
        }

        nint window = owned.GetLiveMirrorWindow();
        if (window == 0 || window == target || !IsWindowVisible(window) || IsIconic(window) ||
            !GetClientRect(window, out var client) || client.Right <= 0 || client.Bottom <= 0 ||
            !IsOwned(window, owned))
        {
            return Clear();
        }

        if (source != window || destination != target)
        {
            Clear();

            if (DwmRegisterThumbnail(target, window, out thumbnail) < 0)
            {
                thumbnail = 0;
                return false;
            }

            // Registration starts hidden. Recheck ownership before making it visible.
            if (!IsOwned(window, owned))
            {
                return Clear();
            }

            source = window;
            destination = target;
        }

        var area = Fit(left, top, width, height, client.Right, client.Bottom);
        ThumbnailProperties properties = new()
        {
            Flags = DestinationRect | Visible | SourceClientAreaOnly,
            Destination = new Rect(area.X, area.Y, area.X + area.Width, area.Y + area.Height),
            Show = 1,
            ClientOnly = 1,
        };

        if (DwmUpdateThumbnailProperties(thumbnail, in properties) < 0)
        {
            return Clear();
        }

        return true;
    }

    private static bool IsOwned(nint window, MachineNativeSession session) =>
        GetWindowThreadProcessId(window, out uint pid) != 0 && pid == session.ProcessId && !session.Completion.IsCompleted;

    internal static (int X, int Y, int Width, int Height) Fit(int left, int top, int width, int height, int videoWidth, int videoHeight)
    {
        double scale = Math.Min((double)width / videoWidth, (double)height / videoHeight);
        int w = Math.Max(1, (int)Math.Round(videoWidth * scale));
        int h = Math.Max(1, (int)Math.Round(videoHeight * scale));
        return (left + (width - w) / 2, top + (height - h) / 2, w, h);
    }

    private bool Clear()
    {
        if (thumbnail != 0)
        {
            DwmUnregisterThumbnail(thumbnail);
            source = destination = thumbnail = 0;
        }

        return false;
    }

    public void Dispose() => Clear();

    private const uint DestinationRect = 1, Visible = 8, SourceClientAreaOnly = 16;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Rect(int Left, int Top, int Right, int Bottom);

    // dwmapi.h uses one-byte packing, including both BOOLs after opacity.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ThumbnailProperties
    {
        internal uint Flags;
        internal Rect Destination;
        internal Rect Source;
        internal byte Opacity;
        internal int Show;
        internal int ClientOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(nint thumbnail, in ThumbnailProperties properties);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);
}
