using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using ScrcpySeamless.Core.Application.Updates;

namespace ScrcpySeamless.Infrastructure.Updates;

/// <summary>Validates an authenticated Linux archive and pins its complete installed inventory.</summary>
[SupportedOSPlatform("linux")]
internal static class LinuxPortablePackage
{
    internal const string Executable = "ScrcpySeamless.Desktop";
    internal const string Inventory = "SHA256SUMS";
    internal const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const int MaxEntries = 1024;
    private const long MaxFileBytes = 128L * 1024 * 1024;
    private const long MaxPackageBytes = 512L * 1024 * 1024;
    private const int MaxMetadataBytes = 256 * 1024;
    private const int DigestLength = 64;
    private const int MaxDepth = 16;
    private static readonly string[] Programs = [Executable, "runtime/adb", "runtime/scrcpy", "ocr/tesseract"];

    internal static string Extract(string archive, string staged, string version, PortableReleaseAsset asset,
        CancellationToken token)
    {
        using var input = File.OpenRead(archive);

        if (!SemanticVersion.TryParse(version, out _) || input.Length != asset.Size ||
            !string.Equals(Hash(input), asset.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Invalid package identity.");
        }

        input.Position = 0;
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        string prefix = $"scrcpy-seamless-{version}-linux-x64/";
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        long remaining = MaxPackageBytes;

        if (Path.Exists(staged))
        {
            throw new IOException("Staging directory already exists.");
        }

        Directory.CreateDirectory(staged, PrivateDirectory);

        while (tar.GetNextEntry() is { } entry)
        {
            token.ThrowIfCancellationRequested();

            if (names.Count >= MaxEntries || !entry.Name.StartsWith(prefix, StringComparison.Ordinal) ||
                !names.Add(entry.Name.TrimEnd('/')) || entry.Length is < 0 or > MaxFileBytes || entry.Length > remaining)
            {
                throw new InvalidDataException("Invalid archive entry or expansion limit.");
            }

            string name = entry.Name[prefix.Length..];

            if (entry.EntryType == TarEntryType.Directory)
            {
                if (name.Length != 0)
                {
                    ValidateName(name.TrimEnd('/'));
                }

                continue;
            }

            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                throw new InvalidDataException("Links and special entries are not supported.");
            }

            ValidateName(name);
            string file = Path.Combine(staged, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!, PrivateDirectory);
            remaining -= entry.Length;
            using var output = UserDataFile.CreateNew(file);
            entry.DataStream?.CopyTo(output);

            if (output.Length != entry.Length)
            {
                throw new InvalidDataException("Incomplete archive entry.");
            }

            if (Programs.Contains(name) || name == "createdump")
            {
                if (!entry.Mode.HasFlag(UnixFileMode.UserExecute))
                {
                    throw new InvalidDataException("Missing executable permission.");
                }

                File.SetUnixFileMode(file, PrivateDirectory);
            }
        }

        return Verify(staged, version, token);
    }

    private static void ValidateName(string name)
    {
        string[] parts = name.Split('/');

        if (name.Length is 0 or > 512 || name.Contains('\\') || name.Any(char.IsControl) ||
            parts.Length > MaxDepth || parts.Any(part => part is "" or "." or "..") ||
            string.Equals(parts[0], "data", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Invalid portable package path.");
        }
    }

    internal static string Verify(string directory, string? version, CancellationToken token = default)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        long remaining = MaxPackageBytes;
        byte[]? inventory = null;

        foreach (var item in Walk(directory, skipData: version is null))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetRelativePath(directory, item.FullName);
            ValidateName(name);

            if (files.Count >= MaxEntries || item.Length > MaxFileBytes || item.Length > remaining)
            {
                throw new InvalidDataException("Package exceeds the installation limits.");
            }

            remaining -= item.Length;
            if (name == Inventory)
            {
                inventory = ReadMetadata(item.FullName);
                continue;
            }

            if (Programs.Contains(name) && !File.GetUnixFileMode(item.FullName).HasFlag(UnixFileMode.UserExecute))
            {
                throw new InvalidDataException("Missing executable permission.");
            }

            using var stream = item.OpenRead();
            files.Add(name, Hash(stream));
        }

        if (inventory is null || !Programs.All(files.ContainsKey) || !files.ContainsKey("runtime/scrcpy-server") ||
            !files.ContainsKey(Executable + ".dll") || !files.ContainsKey("build-provenance.json") ||
            !files.ContainsKey("runtime/runtime-manifest.json"))
        {
            throw new InvalidDataException("Incomplete Linux package.");
        }

        VerifyProvenance(directory, version, files);
        using var lines = new StringReader(System.Text.Encoding.UTF8.GetString(inventory));

        while (lines.ReadLine() is { } line)
        {
            if (line.Length <= DigestLength + 2 || line.AsSpan(DigestLength, 2) is not "  " ||
                !files.Remove(line[(DigestLength + 2)..], out var actual) || actual != line[..DigestLength])
            {
                throw new InvalidDataException("Portable package content differs from its inventory.");
            }
        }

        if (files.Count != 0)
        {
            throw new InvalidDataException("Unlisted file in portable package.");
        }

        return Convert.ToHexString(SHA256.HashData(inventory));
    }

    private static void VerifyProvenance(string directory, string? version, Dictionary<string, string> files)
    {
        using var provenance = JsonDocument.Parse(ReadMetadata(Path.Combine(directory, "build-provenance.json")));
        using var runtime = JsonDocument.Parse(ReadMetadata(Path.Combine(directory, "runtime/runtime-manifest.json")));
        var build = provenance.RootElement;
        string? revision = build.GetProperty("SourceSha").GetString();

        if (revision is not { Length: 40 } || !revision.All(Uri.IsHexDigit) ||
            runtime.RootElement.GetProperty("SourceSha").GetString() != revision ||
            build.GetProperty("RuntimeIdentifier").GetString() != "linux-x64" ||
            !SemanticVersion.TryParse(build.GetProperty("Version").GetString(), out var actual) ||
            version is not null && actual!.Value != version ||
            build.GetProperty("TesseractSha256").GetString() != files["ocr/tesseract"])
        {
            throw new InvalidDataException("Invalid package provenance.");
        }

        var runtimeFiles = files.Keys.Where(name => name.StartsWith("runtime/", StringComparison.Ordinal)).ToHashSet();
        runtimeFiles.Remove("runtime/runtime-manifest.json");

        foreach (var entry in runtime.RootElement.GetProperty("Files").EnumerateObject())
        {
            string path = "runtime/" + entry.Name;

            if (!runtimeFiles.Remove(path) || files[path] != entry.Value.GetString())
            {
                throw new InvalidDataException("Incorrect runtime hash.");
            }
        }

        if (runtimeFiles.Count != 0)
        {
            throw new InvalidDataException("Incomplete runtime inventory.");
        }
    }

    private static byte[] ReadMetadata(string path) => new FileInfo(path).Length <= MaxMetadataBytes
        ? File.ReadAllBytes(path)
        : throw new InvalidDataException("Oversized package metadata.");

    private static string Hash(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));

    internal static void CopyData(string source, string destination)
    {
        if (!Path.Exists(source))
        {
            return;
        }

        foreach (var item in Walk(source, skipData: false))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, item.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!, PrivateDirectory);
            using (var input = item.OpenRead())
            using (var output = UserDataFile.CreateNew(target))
            {
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }

            using var original = item.OpenRead();
            using var copy = File.OpenRead(target);

            if (Hash(original) != Hash(copy))
            {
                throw new IOException("A user data file changed during the update.");
            }
        }
    }

    private static IEnumerable<FileInfo> Walk(string directory, bool skipData, int depth = 0)
    {
        if (depth > MaxDepth || !HasType(directory, DirectoryType))
        {
            throw new IOException("Invalid update directory.");
        }

        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo nested)
            {
                if (skipData && depth == 0 && nested.Name == "data" && HasType(nested.FullName, DirectoryType))
                {
                    continue;
                }

                foreach (var child in Walk(nested.FullName, skipData, depth + 1))
                {
                    yield return child;
                }
            }
            else if (HasType(entry.FullName, RegularFileType))
            {
                yield return (FileInfo)entry;
            }
            else
            {
                throw new IOException("Special files and links cannot be migrated.");
            }
        }
    }

    // Reject FIFOs, sockets and devices before opening them. FileAttributes alone cannot distinguish them.
    private const ushort RegularFileType = 0x8000;
    private const ushort DirectoryType = 0x4000;
    private const int CurrentDirectory = -100;
    private const int NoFollow = 0x100;
    private const uint StatType = 1;

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatInfo
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
    }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Stat(int dir, string path, int flags, uint mask, out StatInfo info);

    private static bool HasType(string path, ushort type) =>
        Stat(CurrentDirectory, path, NoFollow, StatType, out var info) == 0 &&
        (info.Mask & StatType) != 0 && (info.Mode & 0xf000) == type;
}
