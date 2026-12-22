#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PackageRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Fail {
    param([Parameter(Mandatory = $true)][string]$Message)
    throw $Message
}

function Resolve-InPackage {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$RelativePath
    )
    if ([string]::IsNullOrWhiteSpace($RelativePath) -or
        [IO.Path]::IsPathRooted($RelativePath)) {
        Fail "Invalid package-relative path: $RelativePath"
    }
    $target = [IO.Path]::GetFullPath((Join-Path $Root $RelativePath))
    if (-not $target.StartsWith(
            $Root + [IO.Path]::DirectorySeparatorChar,
            [StringComparison]::OrdinalIgnoreCase)) {
        Fail "Package path escapes root: $RelativePath"
    }
    return $target
}

function Add-Notice {
    param(
        [Collections.Generic.List[object]]$Items,
        [Parameter(Mandatory = $true)][string]$Component,
        [Parameter(Mandatory = $true)][string]$Scope,
        [Parameter(Mandatory = $true)][string]$RelativePath
    )
    $Items.Add([ordered]@{
        component = $Component
        scope = $Scope
        path = $RelativePath
    })
}

function Get-PdfJsNotices {
    param([Parameter(Mandatory = $true)][string]$Base)
    $items = [Collections.Generic.List[object]]::new()
    Add-Notice $items 'pdfjs-dist' 'core' "$Base/LICENSE"
    Add-Notice $items 'pdfjs-dist/cmaps' 'character maps' "$Base/cmaps/LICENSE"
    Add-Notice $items 'pdfjs-dist/iccs' 'ICC profiles' "$Base/iccs/LICENSE"
    Add-Notice $items 'pdfjs-dist/standard_fonts' 'Foxit/PDFium font exceptions' "$Base/standard_fonts/LICENSE_FOXIT"
    Add-Notice $items 'pdfjs-dist/standard_fonts' 'Liberation fonts' "$Base/standard_fonts/LICENSE_LIBERATION"
    Add-Notice $items 'pdfjs-dist/wasm' 'QCMS implementation' "$Base/wasm/LICENSE_QCMS"
    Add-Notice $items 'pdfjs-dist/wasm' 'QCMS wrapper' "$Base/wasm/LICENSE_PDFJS_QCMS"
    Add-Notice $items 'pdfjs-dist/wasm' 'OpenJPEG implementation' "$Base/wasm/LICENSE_OPENJPEG"
    Add-Notice $items 'pdfjs-dist/wasm' 'OpenJPEG wrapper' "$Base/wasm/LICENSE_PDFJS_OPENJPEG"
    Add-Notice $items 'pdfjs-dist/wasm' 'JBIG2 implementation' "$Base/wasm/LICENSE_JBIG2"
    Add-Notice $items 'pdfjs-dist/wasm' 'JBIG2 wrapper' "$Base/wasm/LICENSE_PDFJS_JBIG2"
    return $items
}

try {
    $root = [IO.Path]::GetFullPath($PackageRoot)
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        Fail "Package root is missing: $root"
    }
    foreach ($path in @($root)) {
        for ($part = $path; $part; $part = [IO.Path]::GetDirectoryName($part)) {
            if (([IO.File]::GetAttributes($part) -band
                    [IO.FileAttributes]::ReparsePoint) -ne 0) {
                Fail "Reparse point in package path: $part"
            }
        }
    }

    $manifestPath = Join-Path $root 'PACKAGE-MANIFEST.json'
    $sumsPath = Join-Path $root 'PACKAGE-SHA256SUMS.txt'
    foreach ($path in @($manifestPath, $sumsPath)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            Fail "Missing package file: $([IO.Path]::GetFileName($path))"
        }
    }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $schema = [string]$manifest.schema
    if ([int]$manifest.schemaVersion -ne 1) {
        Fail 'Unsupported package manifest schemaVersion.'
    }

    $required = [Collections.Generic.List[object]]::new()
    $primaryNoticeRoot = $null
    $thirdPartyDocument = $null
    $expectedPdfJsVersion = '6.4.299'
    if ($schema -ceq 'tracefold.i2.pdf-text-proofread-ui.manual') {
        $profile = 'I2-PDF-TEXT-PROOFREAD'
        $primaryNoticeRoot = 'vendor/pdfjs'
        foreach ($item in (Get-PdfJsNotices $primaryNoticeRoot)) {
            $required.Add($item)
        }
        $versionProperty = $manifest.PSObject.Properties['pdfjs']
        if ($null -eq $versionProperty -or
            [string]$versionProperty.Value.version -cne
                $expectedPdfJsVersion) {
            Fail 'I2 PDF.js version claim is not 6.4.299.'
        }
    }
    elseif ($schema -ceq 'tracefold.p3c.readerprobe.interaction.package') {
        $profile = 'P3C-READERPROBE'
        $primaryNoticeRoot = 'licenses'
        foreach ($item in (Get-PdfJsNotices 'licenses/pdfjs-dist')) {
            $required.Add($item)
        }
        Add-Notice $required 'Readium' 'BSD-3-Clause root text' 'licenses/Readium-BSD-3-Clause.txt'
        Add-Notice $required '@readium/css' 'published package notice' 'licenses/@readium/css/LICENSE'
        Add-Notice $required '@readium/decorator' 'published package notice' 'licenses/@readium/decorator/LICENSE'
        Add-Notice $required '@readium/guided-navigation' 'published package notice' 'licenses/@readium/guided-navigation/LICENSE'
        Add-Notice $required '@readium/helpers' 'vendor/text-fragments-polyfill' 'licenses/@readium/helpers/src/vendor/text-fragments-polyfill/LICENSE'
        Add-Notice $required '@readium/navigator' 'published package notice' 'licenses/@readium/navigator/LICENSE'
        Add-Notice $required '@readium/navigator-html-injectables' 'vendor/approx-string-match' 'licenses/@readium/navigator-html-injectables/src/vendor/approx-string-match/LICENSE'
        Add-Notice $required '@readium/shared' 'published package notice' 'licenses/@readium/shared/LICENSE'
        Add-Notice $required '@readium/speech' 'published package notice' 'licenses/@readium/speech/LICENSE'
        Add-Notice $required 'css-selector-generator' 'published package notice' 'licenses/css-selector-generator/LICENSE'
        Add-Notice $required 'i18next' 'published package notice' 'licenses/i18next/LICENSE'
        Add-Notice $required 'path-browserify' 'generated relative module notice' 'licenses/path-browserify/LICENSE'
        Add-Notice $required 'user-agent-data-types' 'dependency metadata notice' 'licenses/user-agent-data-types/LICENSE'
        Add-Notice $required 'Microsoft.Web.WebView2' 'local SDK license' 'licenses/Microsoft.Web.WebView2-1.0.3719.77/LICENSE.txt'
        Add-Notice $required 'Microsoft.Web.WebView2' 'local SDK notice' 'licenses/Microsoft.Web.WebView2-1.0.3719.77/NOTICE.txt'
        $thirdPartyDocument = 'THIRD-PARTY.md'

        $lockPath = Join-Path $root 'app/assets.lock.json'
        if (-not (Test-Path -LiteralPath $lockPath -PathType Leaf)) {
            Fail 'P3C app/assets.lock.json is missing.'
        }
        $lock = Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json
        $pdfLock = @($lock.packages | Where-Object name -ceq 'pdfjs-dist')
        if ([string]$lock.pdfjsTag -cne 'v6.4.299' -or
            $pdfLock.Count -ne 1 -or
            [string]$pdfLock[0].version -cne $expectedPdfJsVersion) {
            Fail 'P3C PDF.js asset lock is not exactly 6.4.299.'
        }
    }
    else {
        Fail "Unsupported package schema: $schema"
    }

    if ($required.Count -eq 0) {
        Fail 'No required notices were declared.'
    }
    $requiredByPath =
        [Collections.Generic.Dictionary[string,object]]::new(
            [StringComparer]::OrdinalIgnoreCase)
    foreach ($item in $required) {
        if ($requiredByPath.ContainsKey([string]$item.path)) {
            Fail "Duplicate required notice path: $($item.path)"
        }
        $requiredByPath.Add([string]$item.path, $item)
    }

    $checksummed =
        [Collections.Generic.Dictionary[string,string]]::new(
            [StringComparer]::OrdinalIgnoreCase)
    $checksumEntriesChecked = 0
    foreach ($line in [IO.File]::ReadLines($sumsPath)) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            continue
        }
        if ($line -notmatch '^([A-F0-9]{64})  (.+)$') {
            Fail 'Malformed package checksum line.'
        }
        $expectedHash = $Matches[1]
        $relative = $Matches[2].Replace('\', '/')
        if ($checksummed.ContainsKey($relative)) {
            Fail "Duplicate package checksum path: $relative"
        }
        $target = Resolve-InPackage $root $relative
        if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
            Fail "Checksum target is missing: $relative"
        }
        $actualHash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
        if ($actualHash -cne $expectedHash) {
            Fail "Package checksum mismatch: $relative"
        }
        $checksummed.Add($relative, $expectedHash)
        $checksumEntriesChecked++
    }
    if (-not $checksummed.ContainsKey('PACKAGE-MANIFEST.json')) {
        Fail 'PACKAGE-MANIFEST.json is not checksum-bound.'
    }

    $mapped = [Collections.Generic.List[object]]::new()
    foreach ($item in $required) {
        $relative = [string]$item.path
        $target = Resolve-InPackage $root $relative
        if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
            Fail "Required notice is missing: $relative"
        }
        $file = Get-Item -LiteralPath $target
        if ($file.Length -le 0) {
            Fail "Required notice is empty: $relative"
        }
        if (-not $checksummed.ContainsKey($relative)) {
            Fail "Required notice is not checksum-bound: $relative"
        }
        $mapped.Add([ordered]@{
            component = [string]$item.component
            scope = [string]$item.scope
            path = $relative
            bytes = [long]$file.Length
            sha256 = $checksummed[$relative]
            checksumBound = $true
        })
    }

    $primaryRoot = Resolve-InPackage $root $primaryNoticeRoot
    if (-not (Test-Path -LiteralPath $primaryRoot -PathType Container)) {
        Fail "Primary notice root is missing: $primaryNoticeRoot"
    }
    $primaryActual = [Collections.Generic.HashSet[string]]::new(
        [StringComparer]::OrdinalIgnoreCase)
    foreach ($file in Get-ChildItem -LiteralPath $primaryRoot -Recurse -File) {
        if ($file.Name -ceq 'Readium-BSD-3-Clause.txt' -or
            $file.Name -match '^(LICENSE|LICENSE_.+|NOTICE|NOTICE\..+|COPYING|COPYRIGHT)') {
            $relative = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
            [void]$primaryActual.Add($relative)
        }
    }
    $primaryExpected = [Collections.Generic.HashSet[string]]::new(
        [string[]]@($required | Where-Object {
                ([string]$_.path).StartsWith(
                    $primaryNoticeRoot + '/',
                    [StringComparison]::OrdinalIgnoreCase)
            } | ForEach-Object { [string]$_.path }),
        [StringComparer]::OrdinalIgnoreCase)
    if (-not $primaryActual.SetEquals($primaryExpected)) {
        $extra = @($primaryActual | Where-Object {
                -not $primaryExpected.Contains($_)
            })
        $missing = @($primaryExpected | Where-Object {
                -not $primaryActual.Contains($_)
            })
        Fail ('Primary notice set differs: extra=[' + ($extra -join ',') +
            '] missing=[' + ($missing -join ',') + ']')
    }

    if ($thirdPartyDocument) {
        $target = Resolve-InPackage $root $thirdPartyDocument
        if (-not (Test-Path -LiteralPath $target -PathType Leaf) -or
            (Get-Item -LiteralPath $target).Length -le 0) {
            Fail "Third-party summary is missing or empty: $thirdPartyDocument"
        }
        if (-not $checksummed.ContainsKey($thirdPartyDocument)) {
            Fail "Third-party summary is not checksum-bound: $thirdPartyDocument"
        }
    }

    $noticeLike = @(
        Get-ChildItem -LiteralPath $root -Recurse -File |
            Where-Object {
                $_.Name -ceq 'Readium-BSD-3-Clause.txt' -or
                $_.Name -match '^(LICENSE|LICENSE_.+|NOTICE|NOTICE\..+|COPYING|COPYRIGHT)' -or
                $_.Name -ceq 'THIRD-PARTY.md'
            } |
            ForEach-Object {
                [pscustomobject]@{
                    relative = $_.FullName.Substring($root.Length + 1).Replace('\', '/')
                    length = $_.Length
                }
            }
    )
    $unbound = @($noticeLike | Where-Object {
            -not $checksummed.ContainsKey($_.relative)
        } | ForEach-Object relative)
    if ($unbound.Count -ne 0) {
        Fail ('Notice-like files are not checksum-bound: ' + ($unbound -join ','))
    }

    [ordered]@{
        schemaVersion = 1
        status = 'Passed'
        package = [IO.Path]::GetFileName($root)
        profile = $profile
        manifestSchema = $schema
        pdfjsVersion = $expectedPdfJsVersion
        requiredNoticeCount = $required.Count
        primaryNoticeRoot = $primaryNoticeRoot
        primaryNoticeFileCount = $primaryActual.Count
        thirdPartyDocument = $thirdPartyDocument
        thirdPartyDocumentAbsentAllowed = ($profile -ceq 'I2-PDF-TEXT-PROOFREAD')
        checksumEntriesChecked = $checksumEntriesChecked
        noticeLikeFilesInPackage = $noticeLike.Count
        unboundNoticeLikeFiles = @()
        components = $mapped
    } | ConvertTo-Json -Depth 6
}
catch {
    [ordered]@{
        schemaVersion = 1
        status = 'Failed'
        message = $_.Exception.Message
    } | ConvertTo-Json -Depth 4
    exit 1
}
