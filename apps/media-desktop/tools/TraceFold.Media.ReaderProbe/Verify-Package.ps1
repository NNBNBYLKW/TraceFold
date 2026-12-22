#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$PackageRoot = $PSScriptRoot,
    [string]$ManifestPath = '',
    [string]$MakePriPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Fail {
    param(
        [Parameter(Mandatory = $true)][string]$Code,
        [Parameter(Mandatory = $true)][string]$Message
    )
    throw ($Code + ': ' + $Message)
}

function Get-RequiredProperty {
    param(
        [Parameter(Mandatory = $true)]$Value,
        [Parameter(Mandatory = $true)][string]$Name
    )
    $property = $Value.PSObject.Properties[$Name]
    if ($null -eq $property) {
        Fail 'package.manifest_property_missing' $Name
    }
    return $property.Value
}

function Resolve-PackagePath {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$RelativePath
    )
    if ([string]::IsNullOrWhiteSpace($RelativePath) -or
        [IO.Path]::IsPathRooted($RelativePath)) {
        Fail 'package.path_invalid' $RelativePath
    }
    $target = [IO.Path]::GetFullPath((Join-Path $Root $RelativePath))
    $prefix = $Root + [IO.Path]::DirectorySeparatorChar
    if (-not $target.StartsWith(
            $prefix,
            [StringComparison]::OrdinalIgnoreCase)) {
        Fail 'package.path_escape' $RelativePath
    }
    return $target
}

function Assert-PinnedFile {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$RelativePath,
        [Parameter(Mandatory = $true)][long]$Bytes,
        [Parameter(Mandatory = $true)][string]$Sha256
    )
    $target = Resolve-PackagePath $Root $RelativePath
    if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
        Fail 'package.file_missing' $RelativePath
    }
    $item = Get-Item -LiteralPath $target
    $actualSha = (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash
    if ($item.Length -ne $Bytes -or $actualSha -cne $Sha256) {
        Fail 'package.file_identity_mismatch' $RelativePath
    }
    return $target
}

function Test-Utf16Marker {
    param(
        [Parameter(Mandatory = $true)][byte[]]$Bytes,
        [Parameter(Mandatory = $true)][string]$Marker
    )
    [byte[]]$needle = [Text.Encoding]::Unicode.GetBytes($Marker)
    for ($index = 0; $index -le $Bytes.Length - $needle.Length; $index++) {
        $matched = $true
        for ($offset = 0; $offset -lt $needle.Length; $offset++) {
            if ($Bytes[$index + $offset] -ne $needle[$offset]) {
                $matched = $false
                break
            }
        }
        if ($matched) {
            return $true
        }
    }
    return $false
}

function Test-BytePrefix {
    param(
        [Parameter(Mandatory = $true)][byte[]]$Bytes,
        [Parameter(Mandatory = $true)][byte[]]$Prefix
    )
    if ($Bytes.Length -lt $Prefix.Length) {
        return $false
    }
    for ($index = 0; $index -lt $Prefix.Length; $index++) {
        if ($Bytes[$index] -ne $Prefix[$index]) {
            return $false
        }
    }
    return $true
}

try {
    $root = [IO.Path]::GetFullPath($PackageRoot)
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        Fail 'package.root_missing' $root
    }
    $manifestPath = if ([string]::IsNullOrWhiteSpace($ManifestPath)) {
        Join-Path $root 'PACKAGE-MANIFEST.json'
    }
    else {
        [IO.Path]::GetFullPath($ManifestPath)
    }
    $sumsPath = Join-Path $root 'PACKAGE-SHA256SUMS.txt'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        Fail 'package.manifest_missing' 'PACKAGE-MANIFEST.json'
    }
    if (-not (Test-Path -LiteralPath $sumsPath -PathType Leaf)) {
        Fail 'package.checksums_missing' 'PACKAGE-SHA256SUMS.txt'
    }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw |
        ConvertFrom-Json
    $schema = [string](Get-RequiredProperty $manifest 'schema')
    if (-not $schema.StartsWith(
            'tracefold.',
            [StringComparison]::Ordinal) -or
        -not $schema.EndsWith(
            '.package',
            [StringComparison]::Ordinal)) {
        Fail 'package.manifest_schema' $schema
    }
    $appLayoutProperty =
        $manifest.PSObject.Properties['appLayout']
    if ($null -eq $appLayoutProperty) {
        Fail 'package.app_layout_missing' 'appLayout is required.'
    }
    if ([int](Get-RequiredProperty $manifest 'schemaVersion') -lt 2) {
        Fail 'package.manifest_version' 'schemaVersion must be at least 2.'
    }
    $appLayout = $appLayoutProperty.Value
    $appCount = [int](Get-RequiredProperty $appLayout 'fileCount')
    $appBytes = [long](Get-RequiredProperty $appLayout 'totalBytes')
    $required =
        @((Get-RequiredProperty $appLayout 'requiredFiles'))
    if ($required.Count -lt 3) {
        Fail 'package.app_layout_requirements' 'At least three pinned app files are required.'
    }

    $logicalRequirements = @(
        [pscustomobject]@{
            Path = 'app/App.xbf'
            Kind = 'xbf'
            Marker = 'TraceFold.Media.ReaderProbe.App'
        },
        [pscustomobject]@{
            Path = 'app/MainWindow.xbf'
            Kind = 'xbf'
            Marker = 'TraceFold.Media.ReaderProbe.MainWindow'
        },
        [pscustomobject]@{
            Path = 'app/TraceFold.Media.ReaderProbe.pri'
            Kind = 'pri'
            Marker = 'TraceFold.Media.ReaderProbe.App'
        }
    )
    $requiredByPath =
        New-Object 'System.Collections.Generic.Dictionary[string,object]' (
            [StringComparer]::OrdinalIgnoreCase)
    foreach ($pin in $required) {
        $relative = [string](Get-RequiredProperty $pin 'path')
        $normalized = $relative.Replace('\', '/')
        if ($requiredByPath.ContainsKey($normalized)) {
            Fail 'package.app_layout_duplicate_path' $normalized
        }
        $requiredByPath.Add($normalized, $pin)
    }
    foreach ($logical in $logicalRequirements) {
        if (-not $requiredByPath.ContainsKey($logical.Path)) {
            Fail 'package.app_layout_logical_missing' $logical.Path
        }
        $pin = $requiredByPath[$logical.Path]
        $kind = [string](Get-RequiredProperty $pin 'kind')
        if ($kind -cne $logical.Kind) {
            Fail 'package.app_layout_logical_kind' $logical.Path
        }
        if ($logical.Kind -ceq 'xbf') {
            $marker = [string](Get-RequiredProperty $pin 'utf16Marker')
            if ($marker -cne $logical.Marker) {
                Fail 'package.app_layout_logical_marker' $logical.Path
            }
        }
        else {
            $markers =
                @((Get-RequiredProperty $pin 'requiredUtf16Markers')) |
                ForEach-Object { [string]$_ }
            foreach ($requiredMarker in @(
                    'TraceFold.Media.ReaderProbe.App',
                    'TraceFold.Media.ReaderProbe.MainWindow')) {
                if ($markers -cnotcontains $requiredMarker) {
                    Fail 'package.app_layout_logical_marker' $logical.Path
                }
            }
        }
    }

    $appRoot = Resolve-PackagePath $root 'app'
    if (-not (Test-Path -LiteralPath $appRoot -PathType Container)) {
        Fail 'package.app_directory_missing' 'app'
    }
    $actualAppFiles =
        @(Get-ChildItem -LiteralPath $appRoot -Recurse -File -Force)
    $actualAppBytes =
        [long](($actualAppFiles | Measure-Object -Property Length -Sum).Sum)
    if ($actualAppFiles.Count -ne $appCount -or
        $actualAppBytes -ne $appBytes) {
        Fail 'package.app_layout_count' (
            "expected $appCount/$appBytes actual " +
            "$($actualAppFiles.Count)/$actualAppBytes")
    }

    $xbfCount = 0
    $priCount = 0
    foreach ($pin in $required) {
        $relative = [string](Get-RequiredProperty $pin 'path')
        if (-not $relative.Replace('\', '/').StartsWith(
                'app/',
                [StringComparison]::OrdinalIgnoreCase)) {
            Fail 'package.app_layout_path' $relative
        }
        $bytes = [long](Get-RequiredProperty $pin 'bytes')
        $sha = [string](Get-RequiredProperty $pin 'sha256')
        $kind = [string](Get-RequiredProperty $pin 'kind')
        $target = Assert-PinnedFile $root $relative $bytes $sha
        if ($kind -ceq 'xbf') {
            $content = [IO.File]::ReadAllBytes($target)
            if (-not (Test-BytePrefix $content ([byte[]](0x58,0x42,0x46,0x00)))) {
                Fail 'package.xbf_header' $relative
            }
            $marker = [string](Get-RequiredProperty $pin 'utf16Marker')
            if (-not (Test-Utf16Marker $content $marker)) {
                Fail 'package.xbf_type_marker' $relative
            }
            $xbfCount++
        }
        elseif ($kind -ceq 'pri') {
            $content = [IO.File]::ReadAllBytes($target)
            if (-not (Test-BytePrefix $content (
                        [Text.Encoding]::ASCII.GetBytes('mrm_pri2')))) {
                Fail 'package.pri_header' $relative
            }
            foreach ($marker in @(
                    (Get-RequiredProperty $pin 'requiredUtf16Markers'))) {
                if (-not (Test-Utf16Marker $content ([string]$marker))) {
                    Fail 'package.pri_marker' $relative
                }
            }
            $priCount++
        }
        elseif ($kind -cne 'binary') {
            Fail 'package.app_layout_kind' $kind
        }
    }
    if ($xbfCount -lt 2 -or $priCount -lt 1) {
        Fail 'package.winui_layout_incomplete' (
            "xbf=$xbfCount pri=$priCount")
    }
    if (-not [string]::IsNullOrWhiteSpace($MakePriPath)) {
        $makePri = [IO.Path]::GetFullPath($MakePriPath)
        if (-not (Test-Path -LiteralPath $makePri -PathType Leaf)) {
            Fail 'package.makepri_missing' $makePri
        }
        $priPath = Resolve-PackagePath $root (
            'app/TraceFold.Media.ReaderProbe.pri')
        $dumpPath = Join-Path (
            [IO.Path]::GetTempPath()) (
            'tracefold-pri-' + [Guid]::NewGuid().ToString('N') + '.xml')
        try {
            & $makePri dump /if $priPath /of $dumpPath /dt Detailed /o |
                Out-Null
            if ($LASTEXITCODE -ne 0 -or
                -not (Test-Path -LiteralPath $dumpPath -PathType Leaf)) {
                Fail 'package.makepri_dump' "exit=$LASTEXITCODE"
            }
            $dumpText = Get-Content -LiteralPath $dumpPath -Raw
            foreach ($resource in @(
                    'ms-resource://TraceFold.Media.ReaderProbe/Files/App.xbf',
                    'ms-resource://TraceFold.Media.ReaderProbe/Files/MainWindow.xbf')) {
                if (-not $dumpText.Contains($resource)) {
                    Fail 'package.makepri_resource_missing' $resource
                }
            }
        }
        finally {
            if (Test-Path -LiteralPath $dumpPath -PathType Leaf) {
                [IO.File]::Delete($dumpPath)
            }
        }
    }

    $build = Get-RequiredProperty $manifest 'build'
    foreach ($pin in @((Get-RequiredProperty $build 'pins'))) {
        $relative = [string](Get-RequiredProperty $pin 'path')
        $bytes = [long](Get-RequiredProperty $pin 'bytes')
        $sha = [string](Get-RequiredProperty $pin 'sha256')
        $null = Assert-PinnedFile $root $relative $bytes $sha
    }

    $checksums = Get-RequiredProperty $manifest 'checksums'
    $expectedEntries =
        [int](Get-RequiredProperty $checksums 'expectedEntries')
    $failures = New-Object 'System.Collections.Generic.List[string]'
    $checked = 0
    $sawManifest = $false
    foreach ($line in [IO.File]::ReadLines($sumsPath)) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            continue
        }
        if ($line -notmatch '^([A-F0-9]{64})  (.+)$') {
            $failures.Add("Malformed checksum line: $line")
            continue
        }
        $expected = $Matches[1]
        $relative = $Matches[2]
        if ($relative -ceq 'PACKAGE-MANIFEST.json') {
            $sawManifest = $true
        }
        try {
            $target = Resolve-PackagePath $root $relative
        }
        catch {
            $failures.Add($_.Exception.Message)
            continue
        }
        if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
            $failures.Add("Missing file: $relative")
            continue
        }
        $actual =
            (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash
        if ($actual -cne $expected) {
            $failures.Add("SHA-256 mismatch: $relative")
        }
        $checked++
    }
    if (-not $sawManifest) {
        $failures.Add(
            'PACKAGE-MANIFEST.json is not bound by PACKAGE-SHA256SUMS.txt.')
    }
    if ($checked -ne $expectedEntries) {
        $failures.Add(
            "Checksum entry count mismatch: expected=$expectedEntries actual=$checked")
    }
    if ($failures.Count -ne 0) {
        foreach ($failure in $failures) {
            Write-Error $failure
        }
        Fail 'package.integrity' (
            "failures=$($failures.Count) checked=$checked")
    }

    Write-Output (
        'PACKAGE-INTEGRITY-PASSED files=' + $checked +
        ' app=' + $actualAppFiles.Count +
        ' xbf=' + $xbfCount +
        ' pri=' + $priCount)
    exit 0
}
catch {
    Write-Output ('PACKAGE-VERIFY-FAILED ' + $_.Exception.Message)
    exit 1
}
