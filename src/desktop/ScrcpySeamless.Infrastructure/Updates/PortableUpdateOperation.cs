using System.Diagnostics;
using ScrcpySeamless.Core.Application.Updates;

namespace ScrcpySeamless.Infrastructure.Updates;

/// <summary>Owns one verified package staging directory and the exact installer process.</summary>
public sealed class PortableUpdateOperation
{
    private const string DesktopExecutable = "ScrcpySeamless.Desktop.exe";
    private const string PackageManifest = "package-manifest.json";
    private const string InstallerResource = "ScrcpySeamless.Infrastructure.Updates.install-portable-update.ps1";
    private static readonly TimeSpan PrepareTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ReadyPollInterval = TimeSpan.FromMilliseconds(75);
    private readonly string installation;
    private readonly string work;
    private readonly string version;
    private readonly PortableReleaseAsset asset;
    private Process? applyHelper;
    private bool handedToInstaller;

    internal PortableUpdateOperation(string installation, string version, PortableReleaseAsset asset)
    {
        this.installation = installation;
        this.version = version;
        this.asset = asset;
        work = installation + ".update-" + Guid.NewGuid().ToString("N");
    }

    public static bool IsSupportedInstallation(string directory) => OperatingSystem.IsWindows() &&
        IsDesktopExecutable(directory) && File.Exists(Path.Combine(directory, PackageManifest));

    /// <summary>Holds a read lease on the packaged files across all Desktop modes.</summary>
    public static bool TryHoldInstallation(string directory, out FileStream? lease)
    {
        lease = null;

        if (!OperatingSystem.IsWindows() || !IsDesktopExecutable(directory))
        {
            return true;
        }

        if (IsApplying(directory))
        {
            return false;
        }

        try
        {
            lease = File.Open(Path.Combine(directory, PackageManifest), FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException)
        {
            // Unpackaged source/DEV binaries have no portable installation lease.
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        if (!IsApplying(directory))
        {
            return true;
        }

        lease?.Dispose();
        lease = null;
        return false;
    }

    private static bool IsDesktopExecutable(string directory) => string.Equals(Environment.ProcessPath,
        Path.Combine(directory, DesktopExecutable), StringComparison.OrdinalIgnoreCase);

    private static bool IsApplying(string directory)
    {
        string path = Path.TrimEndingDirectorySeparator(directory) + ".update-lock";

        try
        {
            using var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static async Task<PortableUpdateOperation> PrepareAsync(GitHubReleaseChecker checker,
        string directory, string version, PortableReleaseAsset asset, CancellationToken cancellationToken)
    {
        if (!IsSupportedInstallation(directory))
        {
            throw new InvalidOperationException("Portable package layout is required for updates.");
        }

        string installation = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        AssertPlainDirectory(installation);
        var update = new PortableUpdateOperation(installation, version, asset);
        Directory.CreateDirectory(update.work);
        AssertPlainDirectory(update.work);
        string archive = Path.Combine(update.work, "package.zip");

        try
        {
            await using (var destination = new FileStream(archive, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await checker.DownloadAsync(asset, destination, cancellationToken).ConfigureAwait(false);
            }

            using Stream installer = typeof(PortableUpdateOperation).Assembly.GetManifestResourceStream(InstallerResource)
                ?? throw new InvalidOperationException("The portable updater resource is missing.");
            await using (var script = new FileStream(update.ScriptPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await installer.CopyToAsync(script, cancellationToken).ConfigureAwait(false);
            }

            await update.ValidateAsync(cancellationToken).ConfigureAwait(false);
            File.Delete(archive);
            return update;
        }
        catch
        {
            update.Cancel();
            throw;
        }
    }

    /// <summary>Starts the helper and waits for its receipt before allowing application shutdown.</summary>
    public async Task ArmAsync()
    {
        using Process parent = Process.GetCurrentProcess();
        Process helper = Start("Apply", parent);
        handedToInstaller = true;
        applyHelper = helper;
        using CancellationTokenSource readyDeadline = new(ReadyTimeout);

        while (!File.Exists(Path.Combine(work, "ready")))
        {
            if (helper.HasExited)
            {
                throw new IOException("The portable update helper could not be started.");
            }

            await Task.Delay(ReadyPollInterval, readyDeadline.Token).ConfigureAwait(false);
        }
    }

    public void Authorize()
    {
        if (applyHelper is null || applyHelper.HasExited)
        {
            throw new IOException("The portable update helper exited before authorization.");
        }

        WriteReceipt("commit");
        applyHelper.Dispose();
        applyHelper = null;
    }

    public void Cancel()
    {
        // Once Apply starts, only the installer owns staging and any backup.
        if (!handedToInstaller && Directory.Exists(work))
        {
            try
            {
                AssertPlainDirectory(work);

                if (!Directory.Exists(Path.Combine(work, "backup")))
                {
                    Directory.Delete(work, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Could not remove unused update staging: {0}", exception.GetType().Name);
            }
        }

        if (applyHelper is { } helper)
        {
            applyHelper = null;
            using (helper)
            {
                if (!helper.HasExited)
                {
                    WriteReceipt("cancel");
                }
            }
        }
    }

    internal string StagingDirectory => work;

    private string ScriptPath => Path.Combine(work, "install-portable-update.ps1");

    private void WriteReceipt(string name)
    {
        using var receipt = File.Open(Path.Combine(work, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        receipt.Flush(flushToDisk: true);
    }

    private async Task ValidateAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(PrepareTimeout);
        using Process helper = Start("Prepare");

        try
        {
            await helper.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!helper.HasExited)
            {
                helper.Kill();
            }

            await helper.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }

        if (helper.ExitCode != 0)
        {
            throw new InvalidDataException("The portable archive or installation failed validation.");
        }
    }

    private Process Start(string mode, Process? parent = null)
    {
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = work,
        };
        info.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory,
            "WindowsPowerShell", "v1.0", "Modules");

        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
            "-File", ScriptPath, "-Mode", mode, "-InstallDirectory", installation, "-WorkDirectory", work,
            "-ExpectedSha256", asset.Sha256, "-ExpectedSize", asset.Size.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-ExpectedVersion", version })
        {
            info.ArgumentList.Add(argument);
        }

        if (parent is not null)
        {
            info.ArgumentList.Add("-ShowErrors");
            info.ArgumentList.Add("-ParentId");
            info.ArgumentList.Add(parent.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            info.ArgumentList.Add("-ParentStartUtcTicks");
            info.ArgumentList.Add(parent.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return Process.Start(info) ?? throw new IOException("Windows did not start the portable update helper.");
    }

    private static void AssertPlainDirectory(string path)
    {
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Portable update paths must be ordinary directories.");
            }
        }
    }
}
