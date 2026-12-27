using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ScrcpySeamless.Core.Adb;

namespace ScrcpySeamless.Infrastructure.Adb;

public sealed record PhoneApp(string Package, string Name, byte[]? Pixels)
{
    public const int IconWidth = 24;
}

public sealed class PhoneTools(IAdbProcessRunner runner, string serverPath)
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(25);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public async Task<IReadOnlyList<PhoneApp>> ReadAppsAsync(AdbDevice device, CancellationToken token)
    {
        string remote = $"/data/local/tmp/seamless-catalog-{Guid.NewGuid():N}.jar";
        try
        {
            await RunAsync(device, ["push", serverPath, remote], token);
            string output = await RunAsync(device, ["shell", $"CLASSPATH={remote}", "app_process", "/",
                "com.genymobile.scrcpy.Server", "5.1", "list_apps=desktop", "log_level=error"], token);
            return Parse(output);
        }
        finally
        {
            // The server normally unlinks itself. A failed transfer can leave a partial file.
            await RunAsync(device, ["shell", "rm", "-f", remote], CancellationToken.None);
        }
    }

    public async Task SendImageAsync(AdbDevice device, byte[] png, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string local = Path.Combine(Path.GetTempPath(), $"Seamless-{Guid.NewGuid():N}.png");
        FileStream image = UserDataFile.CreateNew(local, FileOptions.Asynchronous);

        try
        {
            await using (image)
            {
                await image.WriteAsync(png, token);
            }

            await RunAsync(device, ["push", local, "/sdcard/Download/" + Path.GetFileName(local)], token);
        }
        finally
        {
            File.Delete(local);
        }
    }

    private async Task<string> RunAsync(AdbDevice device, string[] arguments, CancellationToken token)
    {
        if (device.State != AdbDeviceState.Device || device.TransportId is not > 0)
        {
            throw new InvalidOperationException("Select a current ADB transport.");
        }

        var result = await runner.RunAsync(["-t", device.TransportId.Value.ToString(CultureInfo.InvariantCulture), .. arguments],
            Budget, token).ConfigureAwait(false);

        if (result.ExitCode != 0 || result.OutputTruncated)
        {
            throw new IOException("Phone command did not complete.");
        }

        return result.StandardOutput;
    }

    internal static IReadOnlyList<PhoneApp> Parse(string output)
    {
        var apps = new List<PhoneApp>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            string[] fields = line.Split('\t');

            if (fields is ["[server] END1", var count] && count == apps.Count.ToString(CultureInfo.InvariantCulture))
            {
                return apps.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }

            if (fields.Length != 4 || fields[0] != "[server] APP1" || fields[1].Length > 255 ||
                !Regex.IsMatch(fields[1], @"\A[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)*\z") ||
                !seen.Add(fields[1]) || fields[2].Length > 4096 || apps.Count >= 4096)
            {
                throw new InvalidDataException("Invalid Android app catalog.");
            }

            string name = StrictUtf8.GetString(Convert.FromBase64String(fields[2]));
            var pixels = fields[3].Length == 0 ? null : Convert.FromBase64String(fields[3]);

            if (pixels is not null && pixels.Length != PhoneApp.IconWidth * PhoneApp.IconWidth * 4)
            {
                throw new InvalidDataException("Invalid Android icon size.");
            }

            string label = string.Concat(name.Where(c => !char.IsControl(c) &&
                CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)).Trim();
            apps.Add(new(fields[1], label.Length == 0 ? fields[1] : label, pixels));
        }

        throw new InvalidDataException("Missing Android app catalog footer.");
    }
}
