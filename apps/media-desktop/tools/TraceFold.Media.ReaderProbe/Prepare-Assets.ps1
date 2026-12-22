#requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Workspace)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Workspace)
$cache = Join-Path $root '.cache/reader-p1'
$temporary = Join-Path $root '.cache/tmp/reader-assets'
$previousTemp = $env:TEMP; $previousTmp = $env:TMP
function Assert-OwnedPath([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path)
    if (-not $full.StartsWith($root.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Path outside workspace' }
    $cursor = $full
    while ($cursor -and $cursor.Length -ge $root.Length) {
        if (Test-Path -LiteralPath $cursor) {
            if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse input/output rejected: $cursor" }
        }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
    return $full
}
try {
    [void](Assert-OwnedPath $temporary); [IO.Directory]::CreateDirectory($temporary) | Out-Null
    $env:TEMP = $temporary; $env:TMP = $temporary
    [void](Assert-OwnedPath $cache)
    $lock = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'assets.lock.json') | ConvertFrom-Json
    $packages = Join-Path $cache 'packages'; $upstream = Join-Path $cache 'upstream'
    [IO.Directory]::CreateDirectory($upstream) | Out-Null
    $compressedTotal = 0L; $expandedTotal = 0L
    foreach ($package in $lock.packages) {
        $slug = $package.name.Replace('@','').Replace('/','-')
        $archive = Assert-OwnedPath (Join-Path $upstream "$slug-$($package.version).tgz")
        if (-not (Test-Path -LiteralPath $archive)) {
            if (-not $package.url.StartsWith('https://registry.npmjs.org/',[StringComparison]::Ordinal)) { throw 'Registry URL rejected' }
            $client = [Net.Http.HttpClient]::new()
            try {
                $response = $client.GetAsync($package.url,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
                $response.EnsureSuccessStatusCode() | Out-Null
                if ($response.Content.Headers.ContentLength -gt 80MB) { throw 'Archive exceeds 80 MiB' }
                $input = $response.Content.ReadAsStream(); $output = [IO.File]::CreateNew($archive)
                try {
                    $buffer = [byte[]]::new(65536); $count = 0L
                    while (($read = $input.Read($buffer,0,$buffer.Length)) -gt 0) {
                        $count += $read
                        if ($count -gt 80MB -or $compressedTotal + $expandedTotal + $count -gt 180MB) { throw 'Download budget exceeded' }
                        $output.Write($buffer,0,$read)
                    }
                } finally { $output.Dispose(); $input.Dispose() }
            } finally { $client.Dispose() }
        }
        $bytes = [IO.File]::ReadAllBytes($archive)
        if ($bytes.Length -gt 80MB -or $bytes.Length -ne $package.bytes -or
            (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -cne $package.sha256 -or
            ('sha512-' + [Convert]::ToBase64String([Security.Cryptography.SHA512]::HashData($bytes))) -cne $package.integrity) {
            throw "Archive size/SHA256/SRI mismatch (preserved for inspection): $archive"
        }
        $compressedTotal += $bytes.Length
        $destination = Assert-OwnedPath (Join-Path $packages $package.name)
        [IO.Directory]::CreateDirectory($destination) | Out-Null
        $file = [IO.File]::OpenRead($archive)
        $gzip = [IO.Compression.GZipStream]::new($file,[IO.Compression.CompressionMode]::Decompress)
        $tar = [System.Formats.Tar.TarReader]::new($gzip)
        $packageExpanded = 0L; $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        try {
            while ($entry = $tar.GetNextEntry()) {
                if ($entry.EntryType -eq [System.Formats.Tar.TarEntryType]::Directory) { continue }
                if ($entry.EntryType -notin @([System.Formats.Tar.TarEntryType]::RegularFile,[System.Formats.Tar.TarEntryType]::V7RegularFile)) { throw 'Nonregular archive entry rejected' }
                $relative = $entry.Name -replace '^package/',''
                if ($relative -eq $entry.Name -or $relative -match '(^/|\\|:|(^|/)\.\.(/|$))' -or -not $names.Add($relative)) { throw 'Unsafe or duplicate archive path' }
                $packageExpanded += $entry.Length; $expandedTotal += $entry.Length
                if ($packageExpanded -gt 80MB -or $compressedTotal + $expandedTotal -gt 180MB) { throw 'Expanded budget exceeded' }
                $target = Assert-OwnedPath (Join-Path $destination $relative)
                if (-not $target.StartsWith($destination+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Archive escapes package' }
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
                $output = [IO.File]::Create($target)
                try { if ($entry.DataStream) { $entry.DataStream.CopyTo($output) } } finally { $output.Dispose() }
            }
        } finally { $tar.Dispose(); $gzip.Dispose(); $file.Dispose() }
    }
    $assets = [Collections.Generic.List[object]]::new()
    function Add-Asset([IO.FileInfo]$File,[string]$Url,[string]$Mime) {
        [void](Assert-OwnedPath $File.FullName)
        $assets.Add([ordered]@{url=$Url;file=[IO.Path]::GetRelativePath($cache,$File.FullName).Replace('\','/');bytes=$File.Length;
            sha256=(Get-FileHash -LiteralPath $File.FullName -Algorithm SHA256).Hash.ToLowerInvariant();mime=$Mime})
    }
    $pdfRoot = Join-Path $packages 'pdfjs-dist'
    foreach ($relative in @('build/pdf.mjs','build/pdf.worker.mjs','web/pdf_viewer.css')) {
        $mime = if ($relative.EndsWith('.css')) { 'text/css; charset=utf-8' } else { 'text/javascript; charset=utf-8' }
        Add-Asset (Get-Item -LiteralPath (Join-Path $pdfRoot $relative)) "/vendor/pdfjs/$relative" $mime
    }
    foreach ($folder in @('cmaps','standard_fonts','wasm','iccs')) {
        Get-ChildItem -LiteralPath (Join-Path $pdfRoot $folder) -File -Recurse | ForEach-Object {
            $relative = [IO.Path]::GetRelativePath($pdfRoot,$_.FullName).Replace('\','/')
            $mime = switch ($_.Extension) { '.wasm' {'application/wasm'} '.js' {'text/javascript; charset=utf-8'} default {'application/octet-stream'} }
            Add-Asset $_ "/vendor/pdfjs/$relative" $mime
        }
    }
    foreach ($name in @('@readium/navigator','@readium/shared','@readium/helpers','@readium/decorator','@readium/guided-navigation','@readium/navigator-html-injectables','@readium/speech','css-selector-generator','i18next')) {
        $packageRoot = Join-Path $packages $name
        $subdir = switch ($name) { '@readium/speech' {'build'} 'css-selector-generator' {'esm'} 'i18next' {'dist/esm'} default {'dist'} }
        Get-ChildItem -LiteralPath (Join-Path $packageRoot $subdir) -File -Recurse -Filter '*.js' | ForEach-Object {
            $relative = [IO.Path]::GetRelativePath($packages,$_.FullName).Replace('\','/')
            Add-Asset $_ "/vendor/packages/$relative" 'text/javascript; charset=utf-8'
        }
    }
    # A published css-selector-generator module has one extensionless relative import.
    # Register exactly this alias without changing upstream bytes or adding a filesystem resolver.
    Add-Asset (Get-Item -LiteralPath (Join-Path $packages 'css-selector-generator/esm/utilities-dom.js')) '/vendor/packages/css-selector-generator/esm/utilities-dom' 'text/javascript; charset=utf-8'
    $assets | Sort-Object { $_.url } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $cache 'assets.files.json') -Encoding utf8
    $licenses = Join-Path $cache 'licenses'; [IO.Directory]::CreateDirectory($licenses) | Out-Null
    $notices = [Collections.Generic.List[object]]::new()
    Get-ChildItem -LiteralPath $packages -Recurse -File | Where-Object { $_.Name -match '^(LICENSE|NOTICE|COPYING|COPYRIGHT)' } | ForEach-Object {
        $relative = [IO.Path]::GetRelativePath($packages,$_.FullName)
        $target = Assert-OwnedPath (Join-Path $licenses $relative)
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        Copy-Item -LiteralPath $_.FullName -Destination $target
        $notices.Add([ordered]@{path=$relative.Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()})
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses/Readium-BSD-3-Clause.txt') -Destination (Join-Path $licenses 'Readium-BSD-3-Clause.txt')
    [ordered]@{schemaVersion=1;preparedUtc=[DateTimeOffset]::UtcNow;compressedBytes=$compressedTotal;expandedBytes=$expandedTotal;
        staticAssetCount=$assets.Count;notices=$notices;status='StaticAssetsOnly_NotRun';npmLifecycleScriptsRun=$false;
        downloadedSoftwareExecuted=$false;readiumModuleForm='Published ESM with explicit browser import map; no Node server or bundling';
        licenseCompleteness='Unknown for all embedded subcomponents: retain entire packages and notices; not a redistribution approval'} |
        ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $cache 'assets-prepared.json') -Encoding utf8
    Write-Output "Prepared $($assets.Count) static mappings; compressed=$compressedTotal, expanded=$expandedTotal. No build, bundle, fixtures or engine executed."
} finally { $env:TEMP = $previousTemp; $env:TMP = $previousTmp }
