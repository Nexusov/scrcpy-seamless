Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repository = Split-Path -Parent $PSScriptRoot
. (Join-Path $repository 'scripts/portable-common.ps1')
$installer = Join-Path $repository 'scripts/install-portable-update.ps1'
$hostExecutable = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
$commandExecutable = Join-Path $env:WINDIR 'System32/cmd.exe'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('seamless updater test ' + [Guid]::NewGuid().ToString('N'))
$install = Join-Path $scratch 'installed product'
$candidate = Join-Path $scratch 'new archive source'
$source = '0123456789abcdef0123456789abcdef01234567'
$oldVersion = '2.0.0-rc.1'
$newVersion = '2.0.0'
$nestedData = 'data/backups/example.txt'
$desktop = 'ScrcpySeamless.Desktop.exe'

function Assert-Rejected([scriptblock] $Action, [string] $Message) {
    try {
        & $Action
    }
    catch {
        if ($_.Exception.Message -notmatch $Message) {
            throw "Expected '$Message', got $($_.Exception.Message)"
        }

        return
    }

    throw "Expected rejection '$Message'."
}

function Set-Json([string] $Path, $Value) {
    $json = ConvertTo-Json -InputObject $Value -Depth 15
    [IO.File]::WriteAllText($Path, $json)
}

function Get-Hash([string] $Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function New-PackageFolder([string] $Directory, [string] $Version, [string] $Type) {
    [IO.Directory]::CreateDirectory((Join-Path $Directory 'runtime')) | Out-Null
    $managed = @"
using System.Reflection;
[assembly: AssemblyInformationalVersion("$Version+$source")]
public sealed class $($Type)Managed {}
"@
    Add-Type -TypeDefinition $managed -OutputAssembly (Join-Path $Directory 'ScrcpySeamless.Desktop.dll')
    $program = @"
using System;
using System.IO;
public static class $($Type)Stub
{
    public static void Main()
    {
        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "launch.txt"), "$Version");
    }
}
"@
    Add-Type -TypeDefinition $program -OutputType ConsoleApplication -OutputAssembly (Join-Path $Directory $desktop)

    foreach ($name in @('ScrcpySeamless.Core.dll', 'ScrcpySeamless.Infrastructure.dll',
        'ScrcpySeamless.Desktop.runtimeconfig.json', 'ScrcpySeamless.Desktop.deps.json', 'hostfxr.dll',
        'hostpolicy.dll', 'coreclr.dll', 'runtime/scrcpy.exe', 'runtime/scrcpy-server', 'sbom.json')) {
        [IO.File]::WriteAllText((Join-Path $Directory $name), "Fixture $name")
    }

    $runtimeFiles = @{}
    $origins = @{}
    $catalog = Get-Content -LiteralPath (Join-Path $repository 'scripts/portable-runtime.json') -Raw | ConvertFrom-Json
    $contract = Get-Content -LiteralPath (Join-Path $repository 'spec/desktop-native/runtime-contract.json') -Raw | ConvertFrom-Json
    $imports = $catalog.Imports
    foreach ($name in $imports.PSObject.Properties.Name) {
        [IO.File]::WriteAllText((Join-Path $Directory "runtime/$name"), "Fixture $name")
    }

    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $Directory 'runtime') -File) {
        $runtimeFiles[$file.Name] = Get-Hash $file.FullName
        if ($imports.PSObject.Properties[$file.Name]) {
            $imports.PSObject.Properties[$file.Name].Value.Sha256 = $runtimeFiles[$file.Name]
        }
        $origins[$file.Name] = if ($file.Name -in @('scrcpy.exe', 'scrcpy-server')) { 'source-built' } else { 'reviewed-import' }
    }

    Set-Json (Join-Path $Directory 'runtime/runtime-manifest.json') @{
        Files = $runtimeFiles
        Origins = $origins
        MachineContract = $contract
        SchemaVersion = 1; SourceSha = $source; NativeSourceFingerprint = 'a' * 64
        ServerSourceFingerprint = 'b' * 64
    }
    Set-Json (Join-Path $Directory 'build-provenance.json') @{
        RuntimeRequirements = Get-PortableRuntimeRequirements $catalog $contract
        SourceSha = $source; Version = $Version; RuntimeIdentifier = 'win-x64'
        NativeFingerprint = 'a' * 64; ServerFingerprint = 'b' * 64
    }
    $inventory = @{}

    foreach ($file in Get-ChildItem -LiteralPath $Directory -Recurse -File) {
        $inventory[$file.FullName.Substring($Directory.Length + 1).Replace('\', '/')] = Get-Hash $file.FullName
    }

    Set-Json (Join-Path $Directory 'package-manifest.json') @{ SchemaVersion = 1; SourceSha = $source; Files = $inventory }
}

function New-Update([string] $UnsafeName = '') {
    $workspace = "$install.update-$([Guid]::NewGuid().ToString('N'))"
    [IO.Directory]::CreateDirectory($workspace) | Out-Null
    $path = Join-Path $workspace 'package.zip'
    $zip = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)

    try {
        if ($UnsafeName) {
            $zip.CreateEntry($UnsafeName) | Out-Null
        }
        else {
            foreach ($file in Get-ChildItem -LiteralPath $candidate -Recurse -File) {
                $name = $file.FullName.Substring($candidate.Length + 1).Replace('\', '/')
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $name) | Out-Null
            }
        }
    }
    finally {
        $zip.Dispose()
    }

    @{
        InstallDirectory = $install; WorkDirectory = $workspace; ExpectedSha256 = (Get-Hash $path)
        ExpectedSize = (Get-Item -LiteralPath $path).Length; ExpectedVersion = $newVersion
    }
}

function Start-SyntheticParent {
    $start = [Diagnostics.ProcessStartInfo]::new($commandExecutable, '/d /q /c pause')
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    [Diagnostics.Process]::Start($start)
}

function Start-Apply($Arguments, [Diagnostics.Process] $Owner) {
    $start = [Diagnostics.ProcessStartInfo]::new($hostExecutable)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardError = $true
    $start.WorkingDirectory = $Arguments.WorkDirectory
    $ticks = $Owner.StartTime.ToUniversalTime().Ticks
    $start.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""$installer"" -Mode Apply" +
        " -InstallDirectory ""$($Arguments.InstallDirectory)"" -WorkDirectory ""$($Arguments.WorkDirectory)""" +
        " -ExpectedSha256 $($Arguments.ExpectedSha256) -ExpectedSize $($Arguments.ExpectedSize)" +
        " -ExpectedVersion $($Arguments.ExpectedVersion) -ParentId $($Owner.Id) -ParentStartUtcTicks $ticks"
    [Diagnostics.Process]::Start($start)
}

function Wait-ForFile([string] $Path, [Diagnostics.Process] $Actor = $null) {
    $budget = [Diagnostics.Stopwatch]::StartNew()

    while (-not [IO.File]::Exists($Path)) {
        if ($null -ne $Actor -and $Actor.WaitForExit(50)) {
            throw "Updater exited before signalling: $($Actor.StandardError.ReadToEnd())"
        }

        if ($null -eq $Actor) {
            Start-Sleep -Milliseconds 50
        }

        if ($budget.Elapsed -gt [TimeSpan]::FromSeconds(15)) {
            throw 'Timed out waiting for updater fixture.'
        }
    }
}

function Complete-Owner([Diagnostics.Process] $Owner) {
    if (-not $Owner.HasExited) {
        $Owner.StandardInput.WriteLine()
        $Owner.StandardInput.Close()

        if (-not $Owner.WaitForExit(5000)) {
            throw 'Synthetic parent did not exit.'
        }
    }

    $Owner.Dispose()
}

function Assert-ApplyCompleted([Diagnostics.Process] $Updater, [string] $Work, [string] $ExpectedResult) {
    try {
        if (-not $Updater.WaitForExit(15000)) {
            throw 'Synthetic updater did not complete.'
        }

        if (($Updater.ExitCode -eq 0) -ne ($ExpectedResult -cne 'Failed')) {
            throw "Synthetic updater failed: $($Updater.StandardError.ReadToEnd())"
        }

        $actual = [IO.File]::ReadAllText((Join-Path $Work 'result.txt'))

        if ($actual -cne $ExpectedResult) {
            throw "Expected $ExpectedResult, got $actual."
        }
    }
    finally {
        $Updater.Dispose()
    }
}

try {
    New-PackageFolder $install $oldVersion 'OldFixture'
    New-PackageFolder $candidate $newVersion 'NewFixture'
    [IO.Directory]::CreateDirectory((Join-Path $install 'data/backups')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $install $nestedData), 'preserve this entire tree')
    $dataHash = Get-Hash (Join-Path $install $nestedData)
    $oldHash = Get-Hash (Join-Path $install $desktop)

    $arguments = New-Update
    $arguments.ExpectedSha256 = '0' * 64
    Assert-Rejected { & $installer -Mode Prepare @arguments } 'SHA-256'

    foreach ($unsafe in @('../escape.txt', 'data/desktop-preferences.json', 'runtime/COM1.txt', 'runtime/bad.txt:stream')) {
        $arguments = New-Update $unsafe
        Assert-Rejected { & $installer -Mode Prepare @arguments } 'Unsafe|Unexpected'
    }

    $arguments = New-Update
    $arguments.ExpectedVersion = '9.0.0'
    Assert-Rejected { & $installer -Mode Prepare @arguments } 'version did not match'

    # The outer inventory agrees with the archive, but the runtime still declares the missing file.
    $inventoryPath = Join-Path $candidate 'package-manifest.json'
    $originalInventory = [IO.File]::ReadAllBytes($inventoryPath)
    $inventory = Get-Content -LiteralPath $inventoryPath -Raw | ConvertFrom-Json
    $missing = 'runtime/SDL3.dll'
    $library = Join-Path $candidate $missing
    $originalLibrary = [IO.File]::ReadAllBytes($library)
    $inventory.Files.PSObject.Properties.Remove($missing)
    Set-Json $inventoryPath $inventory
    [IO.File]::Delete($library)
    $arguments = New-Update
    Assert-Rejected { & $installer -Mode Prepare @arguments } 'runtime inventory'
    # Neither file list alone can reveal an omitted required library.
    $manifestPath = Join-Path $candidate 'runtime/runtime-manifest.json'
    $originalManifest = [IO.File]::ReadAllBytes($manifestPath)
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $manifest.Files.PSObject.Properties.Remove('SDL3.dll')
    $manifest.Origins.PSObject.Properties.Remove('SDL3.dll')
    Set-Json $manifestPath $manifest
    $inventory.Files.'runtime/runtime-manifest.json' = Get-Hash $manifestPath
    Set-Json $inventoryPath $inventory
    $arguments = New-Update
    Assert-Rejected { & $installer -Mode Prepare @arguments } 'runtime requirements'
    [IO.File]::WriteAllBytes($manifestPath, $originalManifest)
    [IO.File]::WriteAllBytes($library, $originalLibrary)
    [IO.File]::WriteAllBytes($inventoryPath, $originalInventory)

    $arguments = New-Update
    & $installer -Mode Prepare @arguments
    $owner = Start-SyntheticParent

    try {
        $updater = Start-Apply $arguments $owner
        Wait-ForFile (Join-Path $arguments.WorkDirectory 'ready') $updater
        [IO.File]::WriteAllText((Join-Path $arguments.WorkDirectory 'cancel'), '')
        Assert-ApplyCompleted $updater $arguments.WorkDirectory 'Cancelled'

        if ($owner.HasExited) {
            throw 'Cancelled update closed its parent.'
        }
    }
    finally {
        Complete-Owner $owner
    }

    $arguments = New-Update
    & $installer -Mode Prepare @arguments
    $owner = Start-SyntheticParent
    $updater = Start-Apply $arguments $owner

    try {
        Wait-ForFile (Join-Path $arguments.WorkDirectory 'ready') $updater
    }
    finally {
        Complete-Owner $owner
    }

    Assert-ApplyCompleted $updater $arguments.WorkDirectory 'Cancelled'

    if ((Get-Hash (Join-Path $install $desktop)) -cne $oldHash) {
        throw 'Parent exit without commit changed the installed files.'
    }

    $arguments = New-Update
    & $installer -Mode Prepare @arguments
    $owner = Start-SyntheticParent
    $updater = Start-Apply $arguments $owner
    $otherInstance = [IO.File]::Open((Join-Path $install 'package-manifest.json'),
        [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)

    try {
        try {
            Wait-ForFile (Join-Path $arguments.WorkDirectory 'ready') $updater
            [IO.File]::WriteAllText((Join-Path $arguments.WorkDirectory 'commit'), '')
        }
        finally {
            Complete-Owner $owner
        }

        Assert-ApplyCompleted $updater $arguments.WorkDirectory 'Failed'

        if ((Get-Hash (Join-Path $install $desktop)) -cne $oldHash -or
            (Test-Path -LiteralPath (Join-Path $arguments.WorkDirectory 'backup')) -or
            (Test-Path -LiteralPath (Join-Path $install 'data/launch.txt'))) {
            throw 'An update with another packaged process replaced or relaunched the application.'
        }
    }
    finally {
        $otherInstance.Dispose()
    }

    $arguments = New-Update
    & $installer -Mode Prepare @arguments
    $owner = Start-SyntheticParent
    $updater = Start-Apply $arguments $owner

    try {
        Wait-ForFile (Join-Path $arguments.WorkDirectory 'ready') $updater
        Assert-Rejected {
            [IO.File]::Open("$install.update-lock", [IO.FileMode]::Open,
                [IO.FileAccess]::ReadWrite, [IO.FileShare]::None).Dispose()
        } 'because it is being used'

        if ((Get-Hash (Join-Path $install $desktop)) -cne $oldHash) {
            throw 'Update committed before parent exit.'
        }

        [IO.File]::WriteAllText((Join-Path $arguments.WorkDirectory 'commit'), '')
    }
    finally {
        Complete-Owner $owner
    }

    Assert-ApplyCompleted $updater $arguments.WorkDirectory 'Installed'
    $backup = Join-Path $arguments.WorkDirectory 'backup'
    $launch = Join-Path $install 'data/launch.txt'
    Wait-ForFile $launch

    if (([IO.File]::ReadAllText($launch)) -cne $newVersion -or
        (Get-Hash (Join-Path $backup $desktop)) -cne $oldHash -or
        (Get-Hash (Join-Path $backup $nestedData)) -cne $dataHash -or
        (Get-Hash (Join-Path $install $nestedData)) -cne $dataHash -or
        (Test-Path -LiteralPath (Join-Path $backup 'data/launch.txt')) -or
        (Test-Path -LiteralPath (Join-Path $arguments.WorkDirectory 'package.zip'))) {
        throw 'Update did not preserve the original folder and data or restart the new executable.'
    }

    [IO.File]::Open("$install.update-lock", [IO.FileMode]::Open,
        [IO.FileAccess]::ReadWrite, [IO.FileShare]::None).Dispose()
    Write-Host 'Portable updater synthetic assertions passed.'
}
finally {
    if ([IO.Directory]::Exists($scratch)) {
        $resolved = (Resolve-Path -LiteralPath $scratch).ProviderPath
        $parent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')

        if ([IO.Path]::GetDirectoryName($resolved) -ine $parent -or
            [IO.Path]::GetFileName($resolved) -cnotmatch '^seamless updater test [a-f0-9]{32}$') {
            throw 'Refusing to remove an unexpected test directory.'
        }

        [IO.Directory]::Delete($resolved, $true)
    }
}
