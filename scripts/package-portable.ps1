[CmdletBinding(DefaultParameterSetName = 'Package')]
param(
    [Parameter(Mandatory = $true, ParameterSetName = 'Package')][string]$PackageDirectory,
    [Parameter(Mandatory = $true)][ValidatePattern('(?-i:^[a-f0-9]{40}$)')][string]$SourceSha,
    [Parameter(Mandatory = $true)][string]$ArchivePath,
    [Parameter(Mandatory = $true, ParameterSetName = 'Verify')][switch]$VerifyOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'portable-common.ps1')

$zipPath = [IO.Path]::GetFullPath($ArchivePath)
$checksumPath = "$zipPath.sha256"
$zipTimestamp = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
$maxArchiveBytes = 512MB
$maxExpandedBytes = 512MB
$maxEntryBytes = 128MB
$maxEntries = 1024

if ([IO.Path]::GetExtension($zipPath) -cne '.zip') {
    throw 'Choose a .zip archive destination.'
}

Assert-PlainPortablePath $zipPath
Assert-PlainPortablePath $checksumPath

function Assert-PortableZip {
    param([string]$Path, [string]$ExpectedHash, [switch]$AllowLegacyRuntime)

    Assert-PlainPortablePath $Path
    $stream = [IO.File]::OpenRead($Path)
    $nonFileAttributes = [int]([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory)
    $scratch = Join-Path ([IO.Path]::GetTempPath()) ('scrcpy portable extraction ' + [guid]::NewGuid().ToString('N'))

    try {
        if ($stream.Length -gt $maxArchiveBytes) {
            throw 'Portable ZIP exceeds the archive size limit.'
        }

        $actualHash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actualHash -cne $ExpectedHash) {
            throw 'Portable ZIP SHA-256 mismatch.'
        }

        $stream.Position = 0
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)

        try {
            if ($archive.Entries.Count -gt $maxEntries) {
                throw 'Portable ZIP exceeds the entry count limit.'
            }

            $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $previous = ''
            $expandedBytes = 0L

            foreach ($entry in $archive.Entries) {
                if ($entry.Length -lt 0 -or $entry.Length -gt $maxEntryBytes -or
                    $entry.Length -gt ($maxExpandedBytes - $expandedBytes)) {
                    throw 'Portable ZIP exceeds the extraction size limits.'
                }

                $expandedBytes += $entry.Length
                $name = $entry.FullName
                Assert-PortableName $name

                if (-not $names.Add($name)) {
                    throw "Duplicate portable ZIP path: $name"
                }

                $fileType = ($entry.ExternalAttributes -shr 16) -band 0xf000

                if ($fileType -notin @(0, 0x8000) -or
                    ($entry.ExternalAttributes -band $nonFileAttributes) -ne 0) {
                    throw "Non-regular portable ZIP entry: $name"
                }

                if ([StringComparer]::Ordinal.Compare($previous, $name) -ge 0 -or
                    $entry.LastWriteTime.DateTime -ne $zipTimestamp.DateTime) {
                    throw 'Portable ZIP entries lack canonical ordering or timestamps.'
                }

                $previous = $name
            }

            Assert-PlainPortablePath $scratch
            [IO.Directory]::CreateDirectory($scratch) | Out-Null
            $buffer = [byte[]]::new(64KB)

            foreach ($entry in $archive.Entries) {
                $destination = Join-Path $scratch $entry.FullName
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
                $inputStream = $entry.Open()

                try {
                    $outputStream = [IO.File]::Open($destination, [IO.FileMode]::CreateNew)

                    try {
                        $remaining = $entry.Length

                        while ($remaining -gt 0) {
                            $read = $inputStream.Read($buffer, 0, [int][Math]::Min($buffer.Length, $remaining))
                            if ($read -eq 0) {
                                throw 'Portable ZIP entry is shorter than declared.'
                            }

                            $outputStream.Write($buffer, 0, $read)
                            $remaining -= $read
                        }

                        if ($inputStream.ReadByte() -ne -1) {
                            throw 'Portable ZIP entry is longer than declared.'
                        }
                    }
                    finally {
                        $outputStream.Dispose()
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

        $files = @(Assert-PortableContents -Directory $scratch -SourceSha $SourceSha -AllowLegacyRuntime:$AllowLegacyRuntime)

        if (-not $names.SetEquals([string[]]$files)) {
            throw 'Portable ZIP entries differ from the independently extracted package.'
        }
    }
    finally {
        $stream.Dispose()

        if ([IO.Directory]::Exists($scratch)) {
            Assert-PlainPortablePath $scratch
            [IO.Directory]::Delete($scratch, $true)
        }
    }
}

if ($VerifyOnly) {
    $sidecar = [IO.File]::OpenRead($checksumPath)

    try {
        $sidecarBytes = [byte[]]::new(512)
        $length = 0
        while ($length -lt $sidecarBytes.Length) {
            $read = $sidecar.Read($sidecarBytes, $length, $sidecarBytes.Length - $length)
            if ($read -eq 0) {
                break
            }
            $length += $read
        }
        if ($sidecar.ReadByte() -ne -1) {
            throw 'Portable ZIP SHA-256 sidecar exceeds the size limit.'
        }

        $expected = [Text.Encoding]::ASCII.GetString($sidecarBytes, 0, $length)
    }
    finally {
        $sidecar.Dispose()
    }
    $pattern = '\A([a-f0-9]{64})  ' + [regex]::Escape([IO.Path]::GetFileName($zipPath)) + '\r?\n\z'

    if ($expected -cnotmatch $pattern) {
        throw 'Invalid portable ZIP SHA-256 sidecar.'
    }

    Assert-PortableZip -Path $zipPath -ExpectedHash $Matches[1] -AllowLegacyRuntime
    Write-Host "Verified Windows x64 portable ZIP: $zipPath"
    return
}

$packagePath = [IO.Path]::GetFullPath($PackageDirectory).TrimEnd('\', '/')
$outputDirectory = [IO.Path]::GetDirectoryName($zipPath)

if ($zipPath.StartsWith(($packagePath + '\'), [StringComparison]::OrdinalIgnoreCase) -or
    (Test-Path -LiteralPath $zipPath) -or (Test-Path -LiteralPath $checksumPath)) {
    throw 'Choose a new ZIP/sidecar destination outside the staged portable package.'
}

$files = @(Assert-PortableContents -Directory $packagePath -SourceSha $SourceSha)
$scratch = Join-Path $outputDirectory ('.portable-archive-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($scratch) | Out-Null
$temporaryZip = Join-Path $scratch 'package.zip'
$temporaryChecksum = "$temporaryZip.sha256"
$publishedChecksum = $false
$publishedZip = $false

try {
    $stream = [IO.File]::Open($temporaryZip, [IO.FileMode]::CreateNew)

    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)

        try {
            foreach ($name in $files) {
                $entry = $archive.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = $zipTimestamp
                $entry.ExternalAttributes = 0
                $input = [IO.File]::OpenRead((Join-Path $packagePath $name))

                try {
                    $output = $entry.Open()

                    try {
                        $input.CopyTo($output)
                    }
                    finally {
                        $output.Dispose()
                    }
                }
                finally {
                    $input.Dispose()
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

    $hash = Get-PortableHash $temporaryZip
    Assert-PortableZip -Path $temporaryZip -ExpectedHash $hash
    $line = "$hash  $([IO.Path]::GetFileName($zipPath))" + [char]10
    [IO.File]::WriteAllText($temporaryChecksum, $line, [Text.Encoding]::ASCII)
    [IO.File]::Move($temporaryChecksum, $checksumPath)
    $publishedChecksum = $true
    [IO.File]::Move($temporaryZip, $zipPath)
    $publishedZip = $true
    Write-Host "Verified Windows x64 portable ZIP: $zipPath ($hash)"
}
finally {
    if ($publishedChecksum -and -not $publishedZip) {
        [IO.File]::Delete($checksumPath)
    }

    Assert-PlainPortablePath $scratch
    [IO.Directory]::Delete($scratch, $true)
}
