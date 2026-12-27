using Avalonia;
using ScrcpySeamless.Infrastructure.Updates;

namespace ScrcpySeamless.Desktop;

/// <summary>Starts the desktop control center or its explicit development preview.</summary>
internal static class Program
{
    internal static bool InstallationBusy { get; private set; }

    /// <summary>Starts a classic desktop lifetime.</summary>
    [STAThread]
    public static void Main(string[] arguments)
    {
        if (PortableUpdateOperation.TryRunInstaller(arguments))
        {
            return;
        }

        InstallationBusy = !PortableUpdateOperation.TryHoldInstallation(AppContext.BaseDirectory, out FileStream? lease);
        using (lease)
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(arguments);
        }
    }

    /// <summary>Creates the platform-specific application builder.</summary>
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>().UsePlatformDetect();
    }
}
