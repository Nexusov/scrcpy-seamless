using System.Runtime.InteropServices;

namespace ScrcpySeamless.Infrastructure.NativeHost;

// XCB cookies are single uint sequences. Replies belong to the caller, including checked errors.
internal static class Xcb
{
    private const string Core = "libxcb.so.1";
    private const string Res = "libxcb-res.so.0";
    private const string Composite = "libxcb-composite.so.0";
    private const string Render = "libxcb-render.so.0";

    [StructLayout(LayoutKind.Sequential)]
    internal struct Iterator
    {
        internal nint Data;
        internal int Remaining;
        internal int Index;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Client(uint Window, uint Mask);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Transform(int X, int XY, int XW, int YX, int Y, int YW, int WX, int WY, int W);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Format(uint Id, byte Type, byte Depth, ushort Padding,
        ushort RedShift, ushort RedMask, ushort GreenShift, ushort GreenMask, ushort BlueShift, ushort BlueMask,
        ushort AlphaShift, ushort AlphaMask, uint Colormap);

    internal readonly struct Reply(nint value) : IDisposable
    {
        internal bool Valid => value != 0;
        internal nint Data => value + 32;
        internal byte Byte(int offset) => Marshal.ReadByte(value, offset);
        internal ushort Short(int offset) => (ushort)Marshal.ReadInt16(value, offset);
        internal uint Word(int offset) => (uint)Marshal.ReadInt32(value, offset);
        internal uint Length => Word(4);
        public void Dispose() => free(value);
    }

    [DllImport("libc")] private static extern void free(nint memory);
    [DllImport(Core)] internal static extern nint xcb_connect(nint display, out int screen);
    [DllImport(Core)] internal static extern int xcb_connection_has_error(nint connection);
    [DllImport(Core)] internal static extern void xcb_disconnect(nint connection);
    [DllImport(Core)] internal static extern nint xcb_get_setup(nint connection);
    [DllImport(Core)] internal static extern Iterator xcb_setup_roots_iterator(nint setup);
    [DllImport(Core)] internal static extern void xcb_screen_next(ref Iterator screen);
    [DllImport(Core)] internal static extern nint xcb_wait_for_reply(nint connection, uint request, nint error);
    [DllImport(Core)] internal static extern nint xcb_request_check(nint connection, uint request);
    [DllImport(Core)] internal static extern uint xcb_generate_id(nint connection);
    [DllImport(Core)] internal static extern uint xcb_intern_atom(nint connection, byte existing, ushort length, string name);
    [DllImport(Core)] internal static extern uint xcb_get_property(nint connection, byte delete, uint window,
        uint atom, uint type, uint offset, uint length);
    [DllImport(Core)] internal static extern uint xcb_query_tree(nint connection, uint window);
    [DllImport(Core)] internal static extern uint xcb_get_geometry(nint connection, uint drawable);
    [DllImport(Core)] internal static extern uint xcb_create_pixmap_checked(nint connection, byte depth,
        uint pixmap, uint drawable, ushort width, ushort height);
    [DllImport(Core)] internal static extern uint xcb_free_pixmap(nint connection, uint pixmap);
    [DllImport(Core)] internal static extern uint xcb_get_image(nint connection, byte format, uint drawable,
        short x, short y, ushort width, ushort height, uint planeMask);

    [DllImport(Res)] internal static extern uint xcb_res_query_version(nint connection, byte major, byte minor);
    [DllImport(Res)] internal static extern uint xcb_res_query_client_ids(nint connection, uint count, in Client client);
    [DllImport(Composite)] internal static extern uint xcb_composite_query_version(nint connection, uint major, uint minor);
    [DllImport(Composite)] internal static extern uint xcb_composite_redirect_window_checked(nint connection, uint window, byte update);
    [DllImport(Composite)] internal static extern uint xcb_composite_name_window_pixmap_checked(nint connection,
        uint window, uint pixmap);

    [DllImport(Render)] internal static extern uint xcb_render_query_pict_formats(nint connection);
    [DllImport(Render)] internal static extern uint xcb_render_create_picture_checked(nint connection,
        uint picture, uint drawable, uint format, uint mask, nint values);
    [DllImport(Render)] internal static extern uint xcb_render_set_picture_transform_checked(nint connection,
        uint picture, Transform transform);
    [DllImport(Render)] internal static extern uint xcb_render_composite_checked(nint connection, byte op,
        uint source, uint mask, uint destination, short sx, short sy, short mx, short my, short dx, short dy,
        ushort width, ushort height);
    [DllImport(Render)] internal static extern uint xcb_render_free_picture(nint connection, uint picture);
}
