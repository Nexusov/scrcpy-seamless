[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('Prepare', 'Apply')][string] $Mode,
    [Parameter(Mandatory = $true)][string] $InstallDirectory,
    [Parameter(Mandatory = $true)][string] $WorkDirectory,
    [Parameter(Mandatory = $true)][ValidatePattern('(?-i)^[a-f0-9]{64}$')][string] $ExpectedSha256,
    [Parameter(Mandatory = $true)][long] $ExpectedSize,
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9A-Za-z.+-]{1,128}$')][string] $ExpectedVersion,
    [int] $ParentId,
    [long] $ParentStartUtcTicks,
    [switch] $ShowErrors
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression

$archiveLimit = 512MB
$expandedLimit = 512MB
$entryLimit = 128MB
$fileCountLimit = 1024
$inventoryName = 'package-manifest.json'
$desktopName = 'ScrcpySeamless.Desktop.exe'
$desktopAssembly = 'ScrcpySeamless.Desktop.dll'
$install = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd('\')
$work = [IO.Path]::GetFullPath($WorkDirectory).TrimEnd('\')
$lockPath = "$install.update-lock"
$staged = Join-Path $work 'staged'
$backup = Join-Path $work 'backup'
$prepared = Join-Path $work 'prepared.json'
$zipPath = Join-Path $work 'package.zip'
$resultPath = Join-Path $work 'result.txt'
$commit = Join-Path $work 'commit'
$cancel = Join-Path $work 'cancel'

if ($install -notmatch '^[a-z]:\\' -or -not ([IO.Path]::GetFileName($work) -cmatch ('^' + [Regex]::Escape([IO.Path]::GetFileName($install)) +
    '\.update-[a-f0-9]{32}$')) -or [IO.Path]::GetDirectoryName($install) -ine [IO.Path]::GetDirectoryName($work) -or
    -not [IO.Path]::GetDirectoryName($install) -or $ExpectedSize -le 0 -or $ExpectedSize -gt $archiveLimit) {
    throw 'Invalid portable update paths or package size.'
}

function Assert-PlainPath([string] $Path) {
    for ($current = $Path; $current; $current = [IO.Path]::GetDirectoryName($current)) {
        $item = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue

        if ($null -ne $item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Reparse point in portable update path.'
        }
    }
}

function Assert-PackageName([string] $Name) {
    if ($Name.Length -gt 180) {
        throw 'Portable update path exceeds its size limit.'
    }

    $segments = $Name.Split('/')

    foreach ($segment in $segments) {
        if ($segment -cnotmatch '^[A-Za-z0-9][A-Za-z0-9_.-]*$' -or $segment.EndsWith('.') -or
            $segment -match '^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)') {
            throw 'Unsafe portable update package path.'
        }
    }

    if ($segments.Count -gt 1 -and
        [string]::Join('/', $segments, 0, $segments.Length - 1) -cnotin @('runtime', 'licenses', 'licenses/dotnet')) {
        throw 'Unexpected portable update package directory.'
    }
}

function Get-LowerHash([string] $Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Read-PackageJson([string] $Path) {
    if ((Get-Item -LiteralPath $Path -Force).Length -gt 4MB) {
        throw 'Portable metadata exceeds its size limit.'
    }

    Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Assert-PortableFolder([string] $Directory, [string] $Version, [switch] $AllowLocalData) {
    $files = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    $directories = [Collections.Generic.Stack[string]]::new()
    $directories.Push($Directory)
    $size = 0L

    while ($directories.Count -ne 0) {
        $current = $directories.Pop()

        foreach ($item in [IO.DirectoryInfo]::new($current).EnumerateFileSystemInfos()) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Non-regular item in portable update folder.'
            }

            $name = $item.FullName.Substring($Directory.Length + 1).Replace('\', '/')

            if ($item.Attributes -band [IO.FileAttributes]::Directory) {
                if ($AllowLocalData -and $name -ceq 'data') {
                    continue
                }

                if ($name -cnotin @('runtime', 'licenses', 'licenses/dotnet')) {
                    throw 'Unexpected directory in portable installation.'
                }

                $directories.Push($item.FullName)
                continue
            }

            Assert-PackageName $name

            if ($files.Count -ge $fileCountLimit -or $item.Length -gt $entryLimit -or
                $item.Length -gt ($expandedLimit - $size) -or $files.ContainsKey($name)) {
                throw 'Portable update file set exceeds its limits or contains duplicate paths.'
            }

            $files.Add($name, $item.FullName)
            $size += $item.Length
        }
    }

    foreach ($required in @($desktopName, $desktopAssembly, 'ScrcpySeamless.Core.dll',
        'ScrcpySeamless.Infrastructure.dll', 'ScrcpySeamless.Desktop.deps.json',
        'ScrcpySeamless.Desktop.runtimeconfig.json', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll',
        'runtime/runtime-manifest.json', 'runtime/scrcpy.exe', 'runtime/scrcpy-server',
        'build-provenance.json', 'sbom.json', $inventoryName)) {
        if (-not $files.ContainsKey($required)) {
            throw 'Required application file is missing from the portable package.'
        }
    }

    $inventory = Read-PackageJson $files[$inventoryName]
    $provenance = Read-PackageJson $files['build-provenance.json']
    $runtime = Read-PackageJson $files['runtime/runtime-manifest.json']
    $productVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($files[$desktopAssembly]).ProductVersion
    $source = $inventory.SourceSha
    $payload = @($inventory.Files.PSObject.Properties)

    if ($inventory.SchemaVersion -ne 1 -or $source -cnotmatch '^[a-f0-9]{40}$' -or
        $provenance.RuntimeIdentifier -cne 'win-x64' -or $provenance.SourceSha -cne $source -or
        $runtime.SchemaVersion -ne 1 -or $runtime.SourceSha -cne $source -or
        $runtime.NativeSourceFingerprint -cnotmatch '^[a-f0-9]{64}$' -or
        $runtime.ServerSourceFingerprint -cnotmatch '^[a-f0-9]{64}$' -or
        $provenance.NativeFingerprint -cne $runtime.NativeSourceFingerprint -or
        $provenance.ServerFingerprint -cne $runtime.ServerSourceFingerprint -or
        $provenance.Version -cnotmatch '^[0-9A-Za-z.+-]{1,128}$' -or
        $productVersion -cne "$($provenance.Version)+$source" -or
        ($Version -and $provenance.Version -cne $Version) -or
        $payload.Count -ne ($files.Count - 1)) {
        throw 'Portable package inventory, provenance or version did not match.'
    }

    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)

    foreach ($entry in $payload) {
        Assert-PackageName $entry.Name

        if ($entry.Name -ieq $inventoryName -or -not $names.Add($entry.Name) -or
            -not $files.ContainsKey($entry.Name) -or $entry.Value -cnotmatch '^[a-f0-9]{64}$' -or
            $entry.Value -cne (Get-LowerHash $files[$entry.Name])) {
            throw 'Portable package inventory does not match its files.'
        }
    }

    # Let future packages carry different DLL versions. Check their declared set against the verified bytes.
    $components = @($runtime.Files.PSObject.Properties)
    $runtimePaths = @($names | Where-Object { $_ -clike 'runtime/*' -and $_ -cne 'runtime/runtime-manifest.json' })

    if ($runtime.MachineContract.Product -cne 'scrcpy-seamless' -or
        $components.Count -ne $runtimePaths.Count -or
        $components.Count -ne @($runtime.Origins.PSObject.Properties).Count -or
        'adb.exe' -cnotin $components.Name) {
        throw 'Portable runtime inventory is incomplete.'
    }

    foreach ($component in $components) {
        $path = "runtime/$($component.Name)"
        $expectedOrigin = if ($component.Name -cin @('scrcpy.exe', 'scrcpy-server')) { 'source-built' } else { 'reviewed-import' }

        if ($path -cnotin $runtimePaths -or
            $component.Value -cne $inventory.Files.PSObject.Properties[$path].Value -or
            $runtime.Origins.PSObject.Properties[$component.Name].Value -cne $expectedOrigin) {
            throw 'Portable runtime inventory disagrees with the verified package.'
        }
    }

    # The target release specifies its own ABI. Older installed copies may predate this field.
    if ($Version -or $provenance.PSObject.Properties['RuntimeRequirements']) {
        $requirements = $provenance.PSObject.Properties['RuntimeRequirements']
        if (!$requirements) {
            throw 'Missing portable runtime requirements.'
        }

        $layout = $requirements.Value
        $imports = @($layout.Imports.PSObject.Properties)
        if (($layout.SourceBinaries -join '/') -cne 'scrcpy.exe/scrcpy-server' -or
            ($imports.Count + $layout.SourceBinaries.Count) -ne $components.Count -or
            (ConvertTo-Json $layout.MachineContract -Depth 10 -Compress) -cne
            (ConvertTo-Json $runtime.MachineContract -Depth 10 -Compress)) {
            throw 'Portable runtime requirements disagree with the manifest.'
        }

        foreach ($import in $imports) {
            if ($import.Name -cnotin $components.Name -or $import.Name -cin $layout.SourceBinaries -or
                $runtime.Files.PSObject.Properties[$import.Name].Value -cne $import.Value) {
                throw 'Portable runtime requirements disagree with the reviewed imports.'
            }
        }
    }

    Get-LowerHash $files[$inventoryName]
}

function Expand-VerifiedPackage {
    Assert-PlainPath $zipPath
    $stream = [IO.File]::Open($zipPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)

    try {
        if ($stream.Length -ne $ExpectedSize -or
            (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash.ToLowerInvariant() -cne $ExpectedSha256) {
            throw 'Downloaded portable ZIP size or SHA-256 does not match the release.'
        }

        $stream.Position = 0
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)

        try {
            if ($archive.Entries.Count -gt $fileCountLimit) {
                throw 'Portable ZIP contains too many entries.'
            }

            $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $size = 0L
            $nonFile = [int]([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory)

            foreach ($entry in $archive.Entries) {
                Assert-PackageName $entry.FullName
                $type = ($entry.ExternalAttributes -shr 16) -band 0xf000

                if ($entry.Length -lt 0 -or $entry.Length -gt $entryLimit -or
                    $entry.Length -gt ($expandedLimit - $size) -or
                    -not $names.Add($entry.FullName) -or $type -notin @(0, 0x8000) -or
                    ($entry.ExternalAttributes -band $nonFile)) {
                    throw 'Portable ZIP contains an invalid entry or exceeds its expansion limits.'
                }

                $size += $entry.Length
            }

            [IO.Directory]::CreateDirectory($staged) | Out-Null
            $buffer = [byte[]]::new(64KB)

            foreach ($entry in $archive.Entries) {
                $destination = Join-Path $staged $entry.FullName
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
                $inputStream = $entry.Open()

                try {
                    $output = [IO.File]::Open($destination, [IO.FileMode]::CreateNew)

                    try {
                        $remaining = $entry.Length

                        while ($remaining -gt 0) {
                            $read = $inputStream.Read($buffer, 0, [int][Math]::Min($remaining, $buffer.Length))

                            if ($read -eq 0) {
                                throw 'Portable ZIP entry ended before its declared length.'
                            }

                            $output.Write($buffer, 0, $read)
                            $remaining -= $read
                        }

                        if ($inputStream.ReadByte() -ne -1) {
                            throw 'Portable ZIP entry exceeded its declared length.'
                        }
                    }
                    finally {
                        $output.Dispose()
                    }
                }
                finally {
                    $inputStream.Dispose()
                }
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function Copy-PortableData([string] $Source, [string] $Target) {
    if (-not [IO.Directory]::Exists($Source)) {
        return
    }

    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Source)

    while ($pending.Count -ne 0) {
        $current = $pending.Pop()
        Assert-PlainPath $current
        $directory = $Target + $current.Substring($Source.Length)
        [IO.Directory]::CreateDirectory($directory) | Out-Null

        foreach ($item in [IO.DirectoryInfo]::new($current).EnumerateFileSystemInfos()) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Portable data contains a linked file or directory.'
            }

            if ($item.Attributes -band [IO.FileAttributes]::Directory) {
                $pending.Push($item.FullName)
                continue
            }

            $copy = Join-Path $directory $item.Name
            [IO.File]::Copy($item.FullName, $copy, $false)

            if ((Get-LowerHash $item.FullName) -cne (Get-LowerHash $copy)) {
                throw 'A portable data file changed while copying.'
            }
        }
    }
}

function Write-Receipt([string] $Path, [string] $Value) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($Value)
    $file = [IO.File]::Open($Path, [IO.FileMode]::CreateNew)

    try {
        $file.Write($bytes, 0, $bytes.Length)
        $file.Flush($true)
    }
    finally {
        $file.Dispose()
    }
}

function Start-PortableDesktop {
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $install $desktopName))
    $start.WorkingDirectory = $install
    $start.UseShellExecute = $false
    $process = [Diagnostics.Process]::Start($start)

    try {
        if ($null -eq $process) {
            throw 'Portable Desktop did not restart.'
        }
    }
    finally {
        if ($null -ne $process) {
            $process.Dispose()
        }
    }
}

function Show-UpdateProblem([string] $Message) {
    if (-not $ShowErrors) {
        Write-Warning $Message
        return
    }

    Add-Type -AssemblyName System.Windows.Forms
    [Windows.Forms.MessageBox]::Show("$Message`r`n`r`nUpdate folder:`r`n$work",
        'scrcpy Seamless update', [Windows.Forms.MessageBoxButtons]::OK,
        [Windows.Forms.MessageBoxIcon]::Warning) | Out-Null
}

Assert-PlainPath $install
Assert-PlainPath $work

if ($Mode -eq 'Prepare') {
    if (Test-Path -LiteralPath $staged) {
        throw 'Portable update workspace was already used.'
    }

    $previousHash = Assert-PortableFolder $install '' -AllowLocalData
    Expand-VerifiedPackage
    $nextHash = Assert-PortableFolder $staged $ExpectedVersion
    Write-Receipt $prepared (@{
        Previous = $previousHash; Next = $nextHash; Sha256 = $ExpectedSha256
        Size = $ExpectedSize; Version = $ExpectedVersion
    } | ConvertTo-Json -Compress)
    return
}

Assert-PlainPath $staged
Assert-PlainPath $prepared
$receipt = Read-PackageJson $prepared

if ($receipt.Sha256 -cne $ExpectedSha256 -or $receipt.Size -ne $ExpectedSize -or
    $receipt.Version -cne $ExpectedVersion -or $ParentId -le 0 -or $ParentStartUtcTicks -le 0 -or
    (Test-Path -LiteralPath $backup) -or (Test-Path -LiteralPath $resultPath)) {
    throw 'Prepared portable update or parent identity is invalid.'
}

$parent = [Diagnostics.Process]::GetProcessById($ParentId)
$applicationLock = $null
$previousMoved = $false
$parentExited = $false
$operationFailure = $null
$recoveryRequired = $false
$manifestAvailable = $false

try {
    # Open the process handle before reading its identity and keep that handle through the wait.
    $null = $parent.Handle

    if ($parent.StartTime.ToUniversalTime().Ticks -ne $ParentStartUtcTicks -or $parent.HasExited) {
        throw 'Portable update parent identity no longer matches.'
    }

    Assert-PlainPath $lockPath
    $applicationLock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    Write-Receipt (Join-Path $work 'ready') 'Ready'
    $wait = [Diagnostics.Stopwatch]::StartNew()
    $parentWaitBudget = [TimeSpan]::FromMinutes(2)
    $cancelPollMilliseconds = 250

    while (-not $parent.WaitForExit($cancelPollMilliseconds)) {
        if ([IO.File]::Exists($cancel)) {
            Write-Receipt $resultPath 'Cancelled'
            return
        }

        if ($wait.Elapsed -ge $parentWaitBudget) {
            throw 'Portable Desktop did not exit in time.'
        }
    }

    if ([IO.File]::Exists($cancel) -or -not [IO.File]::Exists($commit)) {
        Write-Receipt $resultPath 'Cancelled'
        return
    }

    Assert-PlainPath $commit
    $parentExited = $true

    # New packaged Desktop processes retain a shared manifest lease for their lifetime.
    # The sibling lock denies new owners, and this probe detects existing owners.
    $installedInventory = Join-Path $install $inventoryName
    Assert-PlainPath $installedInventory
    [IO.File]::Open($installedInventory, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None).Dispose()
    $manifestAvailable = $true

    if ((Assert-PortableFolder $install '' -AllowLocalData) -cne $receipt.Previous -or
        (Assert-PortableFolder $staged $ExpectedVersion) -cne $receipt.Next) {
        throw 'Portable update files changed after preparation.'
    }

    Copy-PortableData (Join-Path $install 'data') (Join-Path $staged 'data')
    [IO.Directory]::Move($install, $backup)
    $previousMoved = $true
    [IO.Directory]::Move($staged, $install)
}
catch {
    $operationFailure = $_

    if ($previousMoved) {
        try {
            [IO.Directory]::Move($backup, $install)
        }
        catch {
            $recoveryRequired = $true
        }
    }
}
finally {
    if ($null -ne $applicationLock) {
        $applicationLock.Dispose()
    }

    $parent.Dispose()
}

if ($null -ne $operationFailure) {
    if ($recoveryRequired) {
        Write-Receipt $resultPath 'RecoveryRequired'
        Show-UpdateProblem 'The update could not finish. The previous application and its data are in the backup subfolder.'
        throw $operationFailure
    }

    Write-Receipt $resultPath 'Failed'

    if ($parentExited) {
        $canRestart = $false

        if ($manifestAvailable) {
            try {
                Assert-PlainPath $install
                $canRestart = (Assert-PortableFolder $install '' -AllowLocalData) -ceq $receipt.Previous
            }
            catch {
                Write-Warning 'The previous application failed revalidation after the update attempt.'
            }
        }

        if ($canRestart) {
            Show-UpdateProblem 'The update could not finish. The verified previous application will reopen from the original folder.'
            Start-PortableDesktop
        }
        else {
            Show-UpdateProblem 'The update could not finish. The previous application could not be verified for restart. Review the original folder.'
        }
    }

    throw $operationFailure
}

try {
    Start-PortableDesktop
}
catch {
    Write-Receipt $resultPath 'InstalledRestartFailed'
    Show-UpdateProblem 'The update was installed, but the new application could not start. Try opening the executable from the original folder.'
    throw
}

Write-Receipt $resultPath 'Installed'

try {
    [IO.File]::Delete($zipPath)
}
catch {
    Write-Warning 'The update ZIP could not be removed from its temporary folder.'
}
