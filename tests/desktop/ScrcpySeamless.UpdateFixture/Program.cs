using System.Security.Cryptography;
using ScrcpySeamless.Core.Application.Updates;
using ScrcpySeamless.Infrastructure.Updates;

// Only copied fixtures have these files. The fixture never contacts GitHub or launches a mirror.
string installation = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
string root = Path.GetDirectoryName(installation)!;

if (!OperatingSystem.IsLinux() || !File.Exists(Path.Combine(root, "fixture.marker")))
{
    return 2;
}

if (PortableUpdateOperation.TryRunInstaller(args))
{
    return Environment.ExitCode;
}

if (!PortableUpdateOperation.TryHoldInstallation(installation, out var lease) || lease is null)
{
    return 3;
}

using (lease)
{
    if (args.Length == 0)
    {
        string receipt = Path.Combine(root, "restarted");
        string version = File.ReadAllText(Path.Combine(installation, "version"));
        string failure = PortableUpdateOperation.ConsumeRestartFailure() ? ":failed" : "";
        if (PortableUpdateOperation.ConsumeRestartFailure())
        {
            return 5;
        }

        File.WriteAllText(receipt + ".tmp", version + failure);
        File.Move(receipt + ".tmp", receipt);
        return 0;
    }

    var content = File.ReadAllBytes(Path.Combine(root, "next.tar.gz"));
    using GitHubReleaseChecker checker = new(new Download(content), TimeProvider.System, TimeSpan.FromSeconds(10));
    PortableReleaseAsset asset = new(new Uri("https://api.github.com/repos/Nexusov/scrcpy-seamless/releases/assets/42"),
        content.Length, Convert.ToHexString(SHA256.HashData(content)));
    var update = await PortableUpdateOperation.PrepareAsync(checker, installation, "2.3.0", asset, CancellationToken.None);
    await update.ArmAsync();
    File.WriteAllText(Path.Combine(installation, "data", "saved at close"), "saved");
    File.WriteAllText(Path.Combine(root, "armed"), update.StagingDirectory);

    switch (args[0])
    {
        case "failed":
            File.AppendAllText(Path.Combine(update.StagingDirectory, "staged", "version"), "changed");
            Directory.CreateDirectory(Path.Combine(update.StagingDirectory, "result"));
            update.Authorize();
            break;
        case "commit":
            update.Authorize();
            break;
        case "cancel":
            update.Cancel();
            break;
        case "exit":
            break;
        default:
            return 4;
    }

    return 0;
}

file sealed class Download(byte[] content) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
}
