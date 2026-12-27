using System.Runtime.InteropServices;
using ScrcpySeamless.Core.Application.NativeHost;
using static ScrcpySeamless.Infrastructure.NativeHost.Xcb;

namespace ScrcpySeamless.Infrastructure.NativeHost;

/// <summary>One grid tile's X11 connection. Only named mirror pixmaps are read, never the desktop.</summary>
public sealed class LinuxMirrorThumbnail : IDisposable
{
    private const int MaximumSide = 480;
    private const int MaximumWindows = 4096;
    private const uint Cardinal = 6, Window = 33, LocalPid = 2;
    private const byte DirectFormat = 1, SourceCopy = 1, ZPixmap = 2;
    private const int FixedOne = 1 << 16;
    private readonly int pid;
    private readonly Func<bool> isAlive;
    private Task<Frame?>? pending;
    private byte[] pixels = [];
    private nint connection;
    private uint mirror;
    private uint marker;
    private uint rgb24;
    private uint rgb32;
    private bool disposed;
    private bool unsupported;

    public sealed record Frame(int Width, int Height, byte[] Bgra);

    internal LinuxMirrorThumbnail(int pid, Func<bool> isAlive)
    {
        this.pid = pid;
        this.isAlive = isAlive;
    }

    public static LinuxMirrorThumbnail? Create(INativeSession session) =>
        OperatingSystem.IsLinux() && session is MachineNativeSession owned
            ? new(owned.ProcessId, owned.HasLiveMirrorProcess)
            : null;

    /// <summary>Called on the UI thread. Copy the borrowed pixels before requesting the next sample.</summary>
    public Task<Frame?> CaptureAsync(int width, int height)
    {
        if (disposed || width <= 0 || height <= 0)
        {
            return Task.FromResult<Frame?>(null);
        }

        if (pending is not { IsCompleted: false })
        {
            pending = Task.Run(() => Capture(width, height));
        }

        return pending;
    }

    private Frame? Capture(int width, int height)
    {
        if (unsupported || !isAlive())
        {
            return null;
        }

        try
        {
            if (connection == 0 && !Connect())
            {
                Disconnect();
                return null;
            }

            var sample = ReadImage(width, height);

            if (sample is null)
            {
                Disconnect();
            }

            return sample;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            unsupported = true;
            Disconnect();
            return null;
        }
    }

    private bool Connect()
    {
        connection = xcb_connect(0, out int screen);

        if (connection == 0 || xcb_connection_has_error(connection) != 0)
        {
            return false;
        }

        var roots = xcb_setup_roots_iterator(xcb_get_setup(connection));

        while (screen-- > 0 && roots.Remaining > 0)
        {
            xcb_screen_next(ref roots);
        }

        using var composite = Wait(xcb_composite_query_version(connection, 0, 4));
        using var res = Wait(xcb_res_query_version(connection, 1, 2));

        if (roots.Remaining == 0 || !composite.Valid || composite.Word(12) < 2 ||
            !res.Valid || res.Short(8) != 1 || res.Short(10) < 2 || !ReadFormats())
        {
            return false;
        }

        marker = Atom("_SCRCPY_SEAMLESS_MIRROR");
        uint root = (uint)Marshal.ReadInt32(roots.Data);
        mirror = FindMirror(root);
        return mirror != 0 && Check(xcb_composite_redirect_window_checked(connection, mirror, 0));
    }

    private uint Atom(string name)
    {
        using var atom = Wait(xcb_intern_atom(connection, 1, (ushort)name.Length, name));
        return atom.Valid ? atom.Word(8) : 0;
    }

    private uint FindMirror(uint root)
    {
        if (marker == 0)
        {
            return 0;
        }

        uint clients = Atom("_NET_CLIENT_LIST");
        using var windows = Wait(clients != 0
            ? xcb_get_property(connection, 0, root, clients, Window, 0, MaximumWindows)
            : xcb_query_tree(connection, root));

        if (!windows.Valid || windows.Length > MaximumWindows ||
            clients != 0 && (windows.Byte(1) != 32 || windows.Word(8) != Window))
        {
            return 0;
        }

        for (int index = 0; index < windows.Length; ++index)
        {
            uint candidate = (uint)Marshal.ReadInt32(windows.Data, index * sizeof(uint));

            if (candidate != 0 && IsOwner(candidate))
            {
                return candidate;
            }
        }

        return 0;
    }

    private bool IsOwner(uint window)
    {
        using var property = Wait(xcb_get_property(connection, 0, window, marker, Cardinal, 0, 1));

        if (!property.Valid || property.Byte(1) != 32 || property.Word(8) != Cardinal ||
            property.Word(12) != 0 || property.Length != 1 || property.Word(32) != pid)
        {
            return false;
        }

        // X properties are writable by other clients. Require XRes's local client PID too.
        using var ids = Wait(xcb_res_query_client_ids(connection, 1, new Client(window, LocalPid)));
        return ids.Valid && ids.Length == 4 && ids.Word(8) == 1 && ids.Word(36) == LocalPid &&
            ids.Word(40) == sizeof(uint) && ids.Word(44) == pid && isAlive();
    }

    private bool ReadFormats()
    {
        using var formats = Wait(xcb_render_query_pict_formats(connection));
        int size = Marshal.SizeOf<Format>();

        if (!formats.Valid || formats.Word(8) > formats.Length * 4L / size)
        {
            return false;
        }

        rgb24 = rgb32 = 0;

        for (int index = 0; index < formats.Word(8); ++index)
        {
            var format = Marshal.PtrToStructure<Format>(formats.Data + index * size);

            if (format is not { Type: DirectFormat, RedShift: 16, GreenShift: 8, BlueShift: 0,
                RedMask: 255, GreenMask: 255, BlueMask: 255 })
            {
                continue;
            }

            if (format.Depth == 24)
            {
                rgb24 = format.Id;
            }

            if (format is { Depth: 32, AlphaShift: 24, AlphaMask: 255 })
            {
                rgb32 = format.Id;
            }
        }

        return rgb24 != 0;
    }

    private Frame? ReadImage(int maxWidth, int maxHeight)
    {
        // A resize replaces the backing pixmap. Name the current one and validate before reading.
        uint source = xcb_generate_id(connection);

        if (!Check(xcb_composite_name_window_pixmap_checked(connection, mirror, source)) || !IsOwner(mirror))
        {
            return null;
        }

        using var geometry = Wait(xcb_get_geometry(connection, source));

        if (!geometry.Valid)
        {
            return null;
        }

        uint format = geometry.Byte(1) switch { 24 => rgb24, 32 => rgb32, _ => 0 };
        int width = geometry.Short(16);
        int height = geometry.Short(18);

        if (format == 0 || width is 0 or > 32767 || height is 0 or > 32767)
        {
            return null;
        }

        var area = MirrorThumbnail.Fit(0, 0, Math.Min(maxWidth, MaximumSide), Math.Min(maxHeight, MaximumSide), width, height);
        ushort w = (ushort)area.Width, h = (ushort)area.Height;
        uint target = xcb_generate_id(connection);
        uint from = xcb_generate_id(connection);
        uint to = xcb_generate_id(connection);
        Transform scale = new(width * FixedOne / w, 0, 0, 0, height * FixedOne / h, 0, 0, 0, FixedOne);

        // Scale at the server. An error disconnects this tile, releasing all partially created resources.
        if (!Check(xcb_create_pixmap_checked(connection, 24, target, source, w, h)) ||
            !Check(xcb_render_create_picture_checked(connection, from, source, format, 0, 0)) ||
            !Check(xcb_render_create_picture_checked(connection, to, target, rgb24, 0, 0)) ||
            !Check(xcb_render_set_picture_transform_checked(connection, from, scale)) ||
            !Check(xcb_render_composite_checked(connection, SourceCopy, from, 0, to, 0, 0, 0, 0, 0, 0, w, h)))
        {
            return null;
        }

        using var image = Wait(xcb_get_image(connection, ZPixmap, target, 0, 0, w, h, uint.MaxValue));

        if (!image.Valid || image.Length != w * h || !isAlive())
        {
            return null;
        }

        xcb_render_free_picture(connection, from);
        xcb_render_free_picture(connection, to);
        xcb_free_pixmap(connection, source);
        xcb_free_pixmap(connection, target);
        int length = w * h * 4;

        if (pixels.Length != length)
        {
            pixels = new byte[length];
        }

        Marshal.Copy(image.Data, pixels, 0, pixels.Length);
        return new(w, h, pixels);
    }

    private Reply Wait(uint sequence) => new(xcb_wait_for_reply(connection, sequence, 0));

    private bool Check(uint sequence)
    {
        using Reply error = new(xcb_request_check(connection, sequence));
        return !error.Valid && xcb_connection_has_error(connection) == 0;
    }

    private void Disconnect()
    {
        if (connection != 0)
        {
            xcb_disconnect(connection);
            connection = 0;
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;

        if (pending is { IsCompleted: false })
        {
            _ = pending.ContinueWith(_ => Disconnect(), TaskScheduler.Default);
            return;
        }

        Disconnect();
    }
}
