using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScrcpySeamless.Infrastructure.NativeProtocol;

namespace ScrcpySeamless.Infrastructure.Runtime;

/// <summary>Result of validating a packaged or development runtime.</summary>
public enum RuntimeBundleStatus
{
    Ready,
    Missing,
    InvalidManifest,
    MissingComponent,
    HashMismatch,
    IncompatibleMachineContract,
}

/// <summary>Resolved files or a structured reason to keep device launch unavailable.</summary>
public sealed record RuntimeBundleResult(DeviceRuntimeBundle? Bundle, RuntimeBundleStatus Status, string? Component);

/// <summary>Hashed runtime inputs and component provenance.</summary>
public sealed class DeviceRuntimeManifest
{
    public int SchemaVersion { get; init; }
    public string SourceSha { get; init; } = string.Empty;
    public string NativeSourceFingerprint { get; init; } = string.Empty;
    public string ServerSourceFingerprint { get; init; } = string.Empty;
    public Dictionary<string, string> Files { get; init; } = [];
    public Dictionary<string, string> Origins { get; init; } = [];
    public MachineRuntimeContract? MachineContract { get; init; }
}

/// <summary>Describes the native machine contract claimed by a hashed runtime bundle.</summary>
public sealed class MachineRuntimeContract
{
    public string Product { get; init; } = string.Empty;
    public int ProtocolMajor { get; init; }
    public int ProtocolMinor { get; init; }
    public int ConnectionPlanVersion { get; init; }
    public int ShortcutBindingsVersion { get; init; }
    public string[]? Capabilities { get; init; }
}

/// <summary>Validates the exact files selected for a device-enabled Desktop session.</summary>
public sealed class DeviceRuntimeBundle
{
    public const string ManifestFileName = "runtime-dev-manifest.json";
    public const string ProductionManifestFileName = "runtime-manifest.json";
    private const int MaximumManifestBytes = 32 * 1024;
    private const int HashReadBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    public const int RequiredConnectionPlanVersion = 1;
    public const int RequiredShortcutBindingsVersion = 1;
    private static readonly string NativeFile = OperatingSystem.IsLinux() ? "scrcpy" : "scrcpy.exe";
    private static readonly string AdbFile = OperatingSystem.IsLinux() ? "adb" : "adb.exe";

    // A null digest denotes one of the source-built artifacts, verified against this build's manifest.
    internal static IReadOnlyDictionary<string, string?> RequiredFiles { get; } = LoadCatalog();

    private static IReadOnlyDictionary<string, string?> LoadCatalog()
    {
        string fileName = OperatingSystem.IsLinux() ? "portable-runtime-linux-x64.json" : "portable-runtime.json";
        using Stream catalog = typeof(DeviceRuntimeBundle).Assembly.GetManifestResourceStream(
            "ScrcpySeamless.Infrastructure.Runtime." + fileName)
            ?? throw new InvalidDataException("Missing runtime catalog.");
        using JsonDocument document = JsonDocument.Parse(catalog);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);

        foreach (var name in document.RootElement.GetProperty("SourceBinaries").EnumerateArray())
        {
            files.Add(name.GetString()!, null);
        }

        foreach (var entry in document.RootElement.GetProperty("Imports").EnumerateObject())
        {
            files.Add(entry.Name, entry.Value.GetProperty("Sha256").GetString()
                ?? throw new InvalidDataException("Missing reviewed import digest."));
        }

        return files.AsReadOnly();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private DeviceRuntimeBundle(string directory, DeviceRuntimeManifest manifest)
    {
        Directory = directory;
        Manifest = manifest;
    }

    public string Directory { get; }
    public DeviceRuntimeManifest Manifest { get; }
    public string NativeExecutablePath => Path.Combine(Directory, NativeFile);
    public string ServerPath => Path.Combine(Directory, "scrcpy-server");
    public string AdbExecutablePath => Path.Combine(Directory, AdbFile);
    public string AdbSha256 => Manifest.Files[AdbFile];

    // access(X_OK) checks the launching user's permissions and the mount's noexec flag.
    private const int ExecuteAccess = 1;
    [DllImport("libc", EntryPoint = "access")]
    private static extern int Access(string path, int mode);

    /// <summary>Reads only a caller-selected directory and checks every required component before ADB or native launch.</summary>
    public static RuntimeBundleResult Validate(string directory, CancellationToken cancellationToken = default) =>
        Validate(directory, ManifestFileName, RequiredFiles, cancellationToken);

    /// <summary>Requires the canonical product manifest at the adjacent runtime root.</summary>
    public static RuntimeBundleResult ValidateProduction(string directory, CancellationToken cancellationToken = default) =>
        Validate(directory, ProductionManifestFileName, RequiredFiles, cancellationToken);

    internal static RuntimeBundleResult Validate(string directory, string manifestFileName,
        IReadOnlyDictionary<string, string?> requiredFiles, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            return new RuntimeBundleResult(null, RuntimeBundleStatus.InvalidManifest, null);
        }

        string fullDirectory;

        try
        {
            fullDirectory = Path.GetFullPath(directory);
        }
        catch (ArgumentException)
        {
            return new RuntimeBundleResult(null, RuntimeBundleStatus.InvalidManifest, null);
        }
        string manifestPath = Path.Combine(fullDirectory, manifestFileName);

        if (!File.Exists(manifestPath))
        {
            return new RuntimeBundleResult(null, RuntimeBundleStatus.Missing, manifestFileName);
        }

        DeviceRuntimeManifest? manifest;
        bool machineContractDeclared = false;

        try
        {
            using FileStream stream = File.OpenRead(manifestPath);
            byte[] bytes = new byte[MaximumManifestBytes + 1];
            int length = stream.ReadAtLeast(bytes, bytes.Length, false);

            if (length > MaximumManifestBytes)
            {
                return new RuntimeBundleResult(null, RuntimeBundleStatus.InvalidManifest, manifestFileName);
            }

            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> json = bytes.AsSpan(0, length);
            string manifestJson = StrictUtf8.GetString(json.StartsWith(Encoding.UTF8.Preamble) ? json[3..] : json);
            using JsonDocument document = JsonDocument.Parse(manifestJson);
            machineContractDeclared = document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(nameof(DeviceRuntimeManifest.MachineContract), out _);
            manifest = JsonSerializer.Deserialize<DeviceRuntimeManifest>(manifestJson, JsonOptions);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new RuntimeBundleResult(null, RuntimeBundleStatus.InvalidManifest, manifestFileName);
        }

        if (manifest?.Files?.ContainsKey(OperatingSystem.IsLinux() ? "libavcodec.so.62" : "avcodec-62.dll") == true)
        {
            return new RuntimeBundleResult(null, RuntimeBundleStatus.IncompatibleMachineContract, manifestFileName);
        }

        bool invalidManifest = manifest is null || manifest.SchemaVersion != 1 ||
            manifest.SourceSha is not { Length: 40 } || !manifest.SourceSha.All(Uri.IsHexDigit) ||
            manifest.NativeSourceFingerprint is not { Length: 64 } ||
            !manifest.NativeSourceFingerprint.All(Uri.IsHexDigit) ||
            manifest.ServerSourceFingerprint is not { Length: 64 } ||
            !manifest.ServerSourceFingerprint.All(Uri.IsHexDigit) ||
            manifest.Files is null || manifest.Origins is null ||
            manifest.Files.Count != requiredFiles.Count || manifest.Origins.Count != requiredFiles.Count ||
            requiredFiles.Any(file => !manifest.Files.TryGetValue(file.Key, out string? hash) ||
                hash is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit) ||
                !manifest.Origins.TryGetValue(file.Key, out string? origin) ||
                origin != (file.Value is null ? "source-built" : "reviewed-import"));

        if (invalidManifest)
        {
            return new RuntimeBundleResult(null, RuntimeBundleStatus.InvalidManifest, manifestFileName);
        }

        byte[] hashBuffer = new byte[HashReadBytes];
        foreach (var (name, reviewedHash) in requiredFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.Combine(fullDirectory, name);
            bool needsExecute = OperatingSystem.IsLinux() && (name == NativeFile || name == AdbFile);

            if (!File.Exists(path) || (needsExecute && Access(path, ExecuteAccess) != 0))
            {
                return new RuntimeBundleResult(null, RuntimeBundleStatus.MissingComponent, name);
            }

            try
            {
                using FileStream stream = File.OpenRead(path);
                using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                int count;
                while ((count = stream.Read(hashBuffer)) != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    hash.AppendData(hashBuffer, 0, count);
                }

                string actual = Convert.ToHexString(hash.GetHashAndReset());

                bool unreviewedImport = manifestFileName == ProductionManifestFileName && reviewedHash is not null &&
                    !string.Equals(actual, reviewedHash, StringComparison.OrdinalIgnoreCase);

                if (unreviewedImport || !string.Equals(actual, manifest!.Files![name], StringComparison.OrdinalIgnoreCase))
                {
                    return new RuntimeBundleResult(null, RuntimeBundleStatus.HashMismatch, name);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return new RuntimeBundleResult(null, RuntimeBundleStatus.MissingComponent, name);
            }
        }

        // A schema-v1 manifest without this later claim remains a recognizable legacy-only bundle.
        MachineRuntimeContract? contract = manifest!.MachineContract;

        if (contract is null)
        {
            RuntimeBundleStatus status = machineContractDeclared
                ? RuntimeBundleStatus.InvalidManifest
                : RuntimeBundleStatus.IncompatibleMachineContract;
            return new RuntimeBundleResult(null, status, manifestFileName);
        }

        bool malformedContract = string.IsNullOrWhiteSpace(contract.Product) ||
            Encoding.UTF8.GetByteCount(contract.Product) > 256 || contract.Product.Contains('\0') ||
            contract.ProtocolMajor is < 0 or > ushort.MaxValue ||
            contract.ProtocolMinor is < 0 or > ushort.MaxValue ||
            contract.ConnectionPlanVersion is < 0 or > ushort.MaxValue ||
            contract.ShortcutBindingsVersion is < 0 or > ushort.MaxValue ||
            contract.Capabilities is null || contract.Capabilities.Length is < 1 or > 16 ||
            contract.Capabilities.Any(capability => string.IsNullOrEmpty(capability) ||
                Encoding.UTF8.GetByteCount(capability) > 64 || capability.Contains('\0')) ||
            contract.Capabilities.Distinct(StringComparer.Ordinal).Count() != contract.Capabilities.Length;

        if (malformedContract)
        {
            return new RuntimeBundleResult(null, RuntimeBundleStatus.InvalidManifest, manifestFileName);
        }

        bool compatibleContract = contract.Product == ProtocolCompatibility.Product &&
            contract.ProtocolMajor == ProtocolCompatibility.Major &&
            contract.ProtocolMinor >= ProtocolCompatibility.Minor &&
            contract.ConnectionPlanVersion == RequiredConnectionPlanVersion &&
            contract.ShortcutBindingsVersion == RequiredShortcutBindingsVersion &&
            ProtocolCompatibility.RequiredCapabilities.All(capability =>
                contract.Capabilities!.Contains(capability, StringComparer.Ordinal));

        if (!compatibleContract)
        {
            return new RuntimeBundleResult(null, RuntimeBundleStatus.IncompatibleMachineContract, manifestFileName);
        }

        return new RuntimeBundleResult(new DeviceRuntimeBundle(fullDirectory, manifest), RuntimeBundleStatus.Ready, null);
    }
}
