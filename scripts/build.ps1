[CmdletBinding()]
param(
    [string]$ConfigPath,
    [string]$BuildDirectory,
    [string]$RuntimeDirectory,
    [switch]$NativeTests,
    [switch]$PortableRelease
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repositoryDirectory = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'provenance.ps1')
$sourceHead = $null

if (Test-Path -LiteralPath (Join-Path $repositoryDirectory '.git')) {
    $sourceHead = & git -C $repositoryDirectory rev-parse --verify HEAD

    if ($LASTEXITCODE) {
        throw 'Could not identify the native build source commit.'
    }
}

if ($PortableRelease) {
    if ($NativeTests -or -not $sourceHead) {
        throw 'Portable release requires a committed checkout and cannot be combined with native debug tests.'
    }

    $sourceChanges = @(git -C $repositoryDirectory status --porcelain --untracked-files=all)
    if ($LASTEXITCODE -or $sourceChanges.Count) {
        throw 'Portable release requires a clean source checkout.'
    }
}

$sourceFingerprintBeforeBuild = Get-NativeSourceFingerprint -RepositoryDirectory $repositoryDirectory
$sourceDirectory = Join-Path $repositoryDirectory 'src\scrcpy'
$distributionDirectory = Join-Path $repositoryDirectory 'dist'

if (-not $BuildDirectory) {
    $BuildDirectory = if ($NativeTests) { 'work/native-tests' } else { '.build' }
}

if (-not [IO.Path]::IsPathRooted($BuildDirectory)) {
    $BuildDirectory = Join-Path $repositoryDirectory $BuildDirectory
}

$buildDirectory = [IO.Path]::GetFullPath($BuildDirectory)

if (($NativeTests -or $PortableRelease) -and -not $RuntimeDirectory) {
    throw 'Native tests and portable release builds require -RuntimeDirectory with the matching runtime DLLs.'
}
$configuration = @{
    compiler = 'gcc'
    archiver = 'ar'
    windres = 'windres'
    pkgConfig = 'pkg-config'
    meson = 'meson'
    ninja = 'ninja'
    pkgConfigDirectories = @()
    compilerBinDirectory = ''
}

if ($ConfigPath) {
    $configurationFile = Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json

    foreach ($property in $configurationFile.PSObject.Properties) {

        if (!$configuration.ContainsKey($property.Name)) {
            throw "Unknown build configuration property: $($property.Name)"
        }

        $configuration[$property.Name] = $property.Value
    }
}

if (!(Test-Path -LiteralPath (Join-Path $sourceDirectory 'meson.build') -PathType Leaf)) {
    throw "Source directory is missing: $sourceDirectory"
}

# Resolve an installed tool without downloading or installing dependencies.
function Resolve-BuildTool {
    param([string]$Tool)

    if ([string]::IsNullOrWhiteSpace($Tool)) {
        throw 'Build tool commands must not be empty.'
    }

    $command = Get-Command -Name $Tool -CommandType Application -ErrorAction Stop | Select-Object -First 1
    return $command.Source
}

# Quote executable paths for Meson environment command parsing.
function ConvertTo-ToolCommand {
    param([string]$ExecutablePath)

    if ($ExecutablePath -match '\s') {
        return '"' + $ExecutablePath + '"'
    }

    return $ExecutablePath
}

$environmentNames = @('PATH', 'CC', 'AR', 'WINDRES', 'PKG_CONFIG', 'PKG_CONFIG_PATH', 'NINJA')
$originalEnvironment = @{}

foreach ($environmentName in $environmentNames) {
    $originalEnvironment[$environmentName] = [Environment]::GetEnvironmentVariable($environmentName, 'Process')
}

try {
    $compilerBinDirectory = $configuration.compilerBinDirectory

    if ($compilerBinDirectory) {
        $compilerBinDirectory = (Resolve-Path -LiteralPath $compilerBinDirectory).ProviderPath
        $env:PATH = $compilerBinDirectory + [IO.Path]::PathSeparator + $env:PATH
    }

    if ($RuntimeDirectory) {
        $resolvedRuntimeDirectory = (Resolve-Path -LiteralPath $RuntimeDirectory -ErrorAction Stop).ProviderPath
        $env:PATH = $resolvedRuntimeDirectory + [IO.Path]::PathSeparator + $env:PATH
    }

    if ($PortableRelease) {
        $portableImports = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'portable-runtime.json') -Raw |
            ConvertFrom-Json).Imports
        $linkedImports = @($portableImports.PSObject.Properties | Where-Object {
            $_.Name -cmatch '^(SDL3|avcodec-\d+|avformat-\d+|avutil-\d+|swresample-\d+)\.dll$'
        })

        foreach ($entry in $linkedImports) {
            $runtimeFile = Join-Path $resolvedRuntimeDirectory $entry.Name

            if ((Get-FileHash -LiteralPath $runtimeFile).Hash.ToLowerInvariant() -cne $entry.Value.Sha256) {
                throw "Portable release runtime differs from its reviewed import: $($entry.Name)"
            }
        }
    }

    $env:CC = ConvertTo-ToolCommand (Resolve-BuildTool $configuration.compiler)
    $env:AR = ConvertTo-ToolCommand (Resolve-BuildTool $configuration.archiver)
    $env:WINDRES = ConvertTo-ToolCommand (Resolve-BuildTool $configuration.windres)
    $env:PKG_CONFIG = ConvertTo-ToolCommand (Resolve-BuildTool $configuration.pkgConfig)
    $mesonExecutable = Resolve-BuildTool $configuration.meson
    $ninjaExecutable = Resolve-BuildTool $configuration.ninja
    $env:NINJA = $ninjaExecutable

    $pkgConfigDirectories = @($configuration.pkgConfigDirectories | ForEach-Object {
        (Resolve-Path -LiteralPath $_).ProviderPath
    })

    if ($pkgConfigDirectories.Length) {
        $pkgConfigPathParts = @($pkgConfigDirectories)

        if ($env:PKG_CONFIG_PATH) {
            $pkgConfigPathParts += $env:PKG_CONFIG_PATH
        }

        $env:PKG_CONFIG_PATH = $pkgConfigPathParts -join [IO.Path]::PathSeparator
    }

    $buildType = if ($NativeTests) { 'debug' } elseif ($PortableRelease) { 'release' } else { 'debugoptimized' }
    $setupArguments = @(
        'setup', $buildDirectory, $sourceDirectory,
        "--buildtype=$buildType",
        '-Dcompile_server=false', '-Dportable=true', '-Dusb=false'
    )

    if (Test-Path -LiteralPath (Join-Path $buildDirectory 'meson-private\coredata.dat')) {
        $setupArguments += '--reconfigure'
    }

    $compilerOptions = @()
    $linkerOptions = @()

    if ($compilerBinDirectory) {
        $compilerPrefix = '-B' + $compilerBinDirectory.Replace('\', '/').TrimEnd('/') + '/'
        $compilerOptions += $compilerPrefix
        $linkerOptions += $compilerPrefix
    }

    if ($PortableRelease) {
        $compilerOptions += ('-ffile-prefix-map=' + $repositoryDirectory.Replace('\', '/') + '=.')
        $linkerOptions += '-s'
        $setupArguments += '-Db_ndebug=true'
    }

    if ($compilerOptions.Count) {
        $setupArguments += '-Dc_args=[' + (($compilerOptions | ForEach-Object { "'" + $_.Replace("'", "\'") + "'" }) -join ',') + ']'
    }

    if ($linkerOptions.Count) {
        $setupArguments += '-Dc_link_args=[' + (($linkerOptions | ForEach-Object { "'" + $_.Replace("'", "\'") + "'" }) -join ',') + ']'
    }

    & $mesonExecutable @setupArguments

    if ($LASTEXITCODE) {
        throw "Meson setup failed with exit code $LASTEXITCODE."
    }

    & $ninjaExecutable '-C' $buildDirectory

    if ($LASTEXITCODE) {
        throw "Ninja build failed with exit code $LASTEXITCODE."
    }

    if ((Get-NativeSourceFingerprint -RepositoryDirectory $repositoryDirectory) -ne $sourceFingerprintBeforeBuild) {
        throw 'Native sources changed while compilation was running. Rebuild before packaging.'
    }

    if ($NativeTests) {
        & $mesonExecutable 'test' '-C' $buildDirectory '--print-errorlogs'

        if ($LASTEXITCODE) {
            throw "Native tests failed with exit code $LASTEXITCODE."
        }

        Write-Host "Native tests passed: $buildDirectory"
        return
    }

    if ($sourceHead) {
        $finishedHead = & git -C $repositoryDirectory rev-parse --verify HEAD

        if ($LASTEXITCODE -or $finishedHead -cne $sourceHead) {
            throw 'The native build source commit changed during compilation.'
        }
    }

    $compiledExecutable = Join-Path $buildDirectory 'app\scrcpy.exe'

    if (!(Test-Path -LiteralPath $compiledExecutable -PathType Leaf)) {
        throw "The compiled executable was not found: $compiledExecutable"
    }

    if ($PortableRelease) {
        $objdump = Resolve-BuildTool 'objdump.exe'
        $imports = @(& $objdump '-p' $compiledExecutable | ForEach-Object {
            if ($_ -match '^\s*DLL Name:\s+(.+)$') { $Matches[1] }
        })

        if ($LASTEXITCODE -or @($linkedImports.Name | Where-Object { $_ -notin $imports }).Count -or
            @($imports | Where-Object { $_ -match '^(avcodec|avformat|avutil|swresample)-\d+\.dll$' -and
                $_ -notin $linkedImports.Name }).Count) {
            throw 'Native client imports do not match the selected portable FFmpeg and SDL ABI.'
        }
    }

    New-Item -ItemType Directory -Path $distributionDirectory -Force | Out-Null
    $outputExecutable = Join-Path $distributionDirectory 'scrcpy.exe'
    Copy-Item -LiteralPath $compiledExecutable -Destination $outputExecutable -Force

    $profile = if ($PortableRelease) { 'portable-release' } else { 'debugoptimized' }
    Write-NativeBuildManifest -RepositoryDirectory $repositoryDirectory -ExecutablePath $outputExecutable -SourceFingerprint $sourceFingerprintBeforeBuild -SourceHead $sourceHead -BuildProfile $profile
    Write-Host "Built: $outputExecutable"
    Write-Host 'This executable requires compatible runtime DLLs and the scrcpy server. The installed portable application was not modified.'
}
finally {
    foreach ($environmentName in $environmentNames) {
        [Environment]::SetEnvironmentVariable($environmentName, $originalEnvironment[$environmentName], 'Process')
    }
}
