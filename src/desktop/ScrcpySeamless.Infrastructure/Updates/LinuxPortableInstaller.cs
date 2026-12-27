using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ScrcpySeamless.Core.Application.Updates;
using ScrcpySeamless.Infrastructure.NativeHost;

namespace ScrcpySeamless.Infrastructure.Updates;

/// <summary>Runs from the current installation, never from the newly downloaded package.</summary>
[SupportedOSPlatform("linux")]
internal sealed record LinuxPortableInstaller(string Installation, string Work, string Version, string Previous, string Next)
{
    internal const string Switch = "--apply-linux-update";
    private const int CurrentDirectory = -100;
    private const uint Exchange = 2;
    private const int CancellationPollMs = 250;
    private const int Interrupted = 4;
    private const short Readable = 1;
    private static readonly TimeSpan ExitBudget = TimeSpan.FromMinutes(2);
    private string Staged => Path.Combine(Work, "staged");

    internal static Task<LinuxPortableInstaller> PrepareAsync(string installation, string work, string version,
        PortableReleaseAsset asset, string archive, CancellationToken token) => Task.Run(() =>
    {
        string previous = LinuxPortablePackage.Verify(installation, null, token);
        string next = LinuxPortablePackage.Extract(archive, Path.Combine(work, "staged"), version, asset, token);
        return new LinuxPortableInstaller(installation, work, version, previous, next);
    }, token);

    internal Process Arm()
    {
        var info = new ProcessStartInfo(Path.Combine(Installation, LinuxPortablePackage.Executable))
        {
            UseShellExecute = false,
            WorkingDirectory = Work,
            ArgumentList =
            {
                Switch, Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                MachineNativeHost.ParseLinuxStartTime(File.ReadAllText("/proc/self/stat")).ToString(CultureInfo.InvariantCulture),
                Work[(Installation.Length + ".update-".Length)..], Version, Previous, Next,
            },
        };
        return Process.Start(info) ?? throw new IOException("Unable to start the update helper.");
    }

    internal static int Run(string[] arguments)
    {
        if (arguments is not [Switch, var parent, var started, var nonce, var version, var previous, var next] ||
            !int.TryParse(parent, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 1 ||
            !long.TryParse(started, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) ||
            !Guid.TryParseExact(nonce, "N", out _) || !SemanticVersion.TryParse(version, out _))
        {
            return 1;
        }

        string installation = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string work = installation + ".update-" + nonce;
        string executable = Path.Combine(installation, LinuxPortablePackage.Executable);

        if (getppid() != pid || Environment.ProcessPath != executable || Environment.CurrentDirectory != work ||
            File.ResolveLinkTarget($"/proc/{pid}/exe", false)?.FullName != executable ||
            MachineNativeHost.ParseLinuxStartTime(File.ReadAllText($"/proc/{pid}/stat")) != ticks)
        {
            return 1;
        }

        using var owner = new Microsoft.Win32.SafeHandles.SafeFileHandle(pidfd_open(pid, 0), ownsHandle: true);

        if (owner.IsInvalid || getppid() != pid)
        {
            return 1;
        }

        var update = new LinuxPortableInstaller(installation, work, version, previous, next);
        return update.Apply(owner);
    }

    private int Apply(Microsoft.Win32.SafeHandles.SafeFileHandle owner)
    {
        bool installed = false;
        using (var gate = File.Open(Installation + ".update-lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            WriteResult("ready", "Ready");

            if (!WaitForAuthorization(owner))
            {
                WriteResult("result", "Cancelled");
                return 0;
            }

            try
            {
                Replace();
                installed = true;
            }
            catch (Exception exception) when (IsFileError(exception))
            {
                try
                {
                    WriteResult("result", "Failed");
                }
                catch (Exception receiptError) when (IsFileError(receiptError))
                {
                    // Even a full staging volume must not prevent restarting the intact package.
                    Trace.TraceError("Update receipt unavailable: {0}", receiptError.GetType().Name);
                }

                if (LinuxPortablePackage.Verify(Installation, null) != Previous)
                {
                    return 1;
                }
            }
        }

        try
        {
            var start = new ProcessStartInfo(Path.Combine(Installation, LinuxPortablePackage.Executable))
            {
                UseShellExecute = false,
                WorkingDirectory = Installation,
            };

            if (!installed)
            {
                start.Environment[PortableUpdateOperation.RestartFailureFlag] = "1";
            }

            using var child = Process.Start(start) ?? throw new IOException("Restart failed.");
        }
        catch (Exception exception) when (IsFileError(exception) || exception is System.ComponentModel.Win32Exception)
        {
            if (installed)
            {
                WriteResult("result", "InstalledRestartFailed");
            }

            return 1;
        }

        if (installed)
        {
            WriteResult("result", "Installed");
        }

        return installed ? 0 : 1;
    }

    private bool WaitForAuthorization(Microsoft.Win32.SafeHandles.SafeFileHandle owner)
    {
        var descriptor = new PollFd { File = owner.DangerousGetHandle().ToInt32(), Events = Readable };
        var wait = Stopwatch.StartNew();

        while (wait.Elapsed < ExitBudget)
        {
            int result = poll(ref descriptor, 1, CancellationPollMs);

            int error = Marshal.GetLastPInvokeError();

            if (File.Exists(Path.Combine(Work, "cancel")))
            {
                return false;
            }

            if (result > 0)
            {
                return (descriptor.Returned & descriptor.Events) != 0 && File.Exists(Path.Combine(Work, "commit"));
            }

            if (result < 0 && error != Interrupted)
            {
                throw new IOException("Could not observe the update owner.");
            }
        }

        return false;
    }

    internal void Replace()
    {
        string backup = Path.Combine(Work, "backup");
        // The sibling gate denies new owners. Probe for older owners before opening the inventory again.
        File.Open(Path.Combine(Installation, LinuxPortablePackage.Inventory),
            FileMode.Open, FileAccess.Read, FileShare.None).Dispose();

        if (Path.Exists(backup) || LinuxPortablePackage.Verify(Installation, null) != Previous ||
            LinuxPortablePackage.Verify(Staged, Version) != Next)
        {
            throw new InvalidDataException("The update changed after preparation.");
        }

        LinuxPortablePackage.CopyData(Path.Combine(Installation, "data"), Path.Combine(Staged, "data"));
        Directory.Move(Staged, backup);

        // Both trees stay on the same filesystem. A failed exchange leaves the live installation untouched.
        if (renameat2(CurrentDirectory, Installation, CurrentDirectory, backup, Exchange) != 0)
        {
            throw new IOException("This filesystem cannot atomically exchange the packages.");
        }
    }

    private void WriteResult(string name, string status) => PortableUpdateOperation.WriteReceipt(Work, name, status);

    internal static bool IsFileError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int File;
        public short Events;
        public short Returned;
    }

    [DllImport("libc")]
    private static extern int getppid();

    [DllImport("libc")]
    private static extern int pidfd_open(int pid, uint flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int poll(ref PollFd descriptor, nuint count, int timeout);

    [DllImport("libc")]
    private static extern int renameat2(int oldDir, string oldPath, int newDir, string newPath, uint flags);
}
