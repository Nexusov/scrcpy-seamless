using System.Runtime.InteropServices;

namespace ScrcpySeamless.Infrastructure.Runtime;

/// <summary>Reads the client-area animation preference without changing system settings.</summary>
public static class DesktopMotionPreference
{
    private const uint GetClientAreaAnimation = 0x1042;

    public static bool IsEnabled() => OperatingSystem.IsLinux()
        ? ReadLinuxAnimations()
        : OperatingSystem.IsWindows() && SystemParametersInfoW(GetClientAreaAnimation, 0, out int enabled, 0) && enabled != 0;

    private static bool ReadLinuxAnimations()
    {
        const string key = "enable-animations";
        const string desktop = "org.gnome.desktop.interface";
        nint source;

        try
        {
            source = g_settings_schema_source_get_default();
        }
        catch (DllNotFoundException)
        {
            // Minimal X11 installations can run without GNOME preferences.
            return true;
        }

        nint schema = source == 0 ? 0 : g_settings_schema_source_lookup(source, desktop, 1);

        if (schema == 0)
        {
            return true;
        }

        try
        {
            if (g_settings_schema_has_key(schema, key) == 0)
            {
                return true;
            }

            nint settings = g_settings_new_full(schema, 0, 0);

            try
            {
                return g_settings_get_boolean(settings, key) != 0;
            }
            finally
            {
                g_object_unref(settings);
            }
        }
        finally
        {
            g_settings_schema_unref(schema);
        }
    }

    private const string Gio = "libgio-2.0.so.0";
    [DllImport(Gio)] private static extern nint g_settings_schema_source_get_default();
    [DllImport(Gio)] private static extern nint g_settings_schema_source_lookup(nint source, string id, int recursive);
    [DllImport(Gio)] private static extern int g_settings_schema_has_key(nint schema, string key);
    [DllImport(Gio)] private static extern nint g_settings_new_full(nint schema, nint backend, nint path);
    [DllImport(Gio)] private static extern int g_settings_get_boolean(nint settings, string key);
    [DllImport(Gio)] private static extern void g_settings_schema_unref(nint schema);
    [DllImport("libgobject-2.0.so.0")] private static extern void g_object_unref(nint handle);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, out int value, uint flags);
}
