using System.Runtime.InteropServices;

namespace ScrcpySeamless.Infrastructure.Runtime;

/// <summary>Reads the client-area animation preference without changing system settings.</summary>
public static class DesktopMotionPreference
{
    private const uint GetClientAreaAnimation = 0x1042;

    public static bool IsEnabled() =>
        OperatingSystem.IsWindows() &&
        SystemParametersInfoW(GetClientAreaAnimation, 0, out int enabled, 0) &&
        enabled != 0;

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, out int value, uint flags);
}
