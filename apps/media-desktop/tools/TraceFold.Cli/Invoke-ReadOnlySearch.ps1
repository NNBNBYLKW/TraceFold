#requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$VerifyOnly,
    [switch]$PrepareOnly,
    [switch]$SelfTest,
    [string]$CliDirectory = '',
    [string]$Limit = '20'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:selfTestResult = $null

$connectionParserPath = Join-Path $PSScriptRoot 'ReadOnlyConnectionInfo.ps1'

function Fail([string]$code) {
    throw [InvalidOperationException]::new($code)
}

function Check([bool]$condition, [string]$code) {
    if (-not $condition) {
        Fail $code
    }
}

function Get-ObjectProperty($value, [string]$name) {
    if ($null -eq $value) {
        return $null
    }
    $property = $value.PSObject.Properties[$name]
    if ($null -eq $property) {
        return $null
    }
    return $property.Value
}

function Get-StableCode([AllowNull()][string]$code, [string]$fallback) {
    if (-not [string]::IsNullOrWhiteSpace($code) -and
        $code -cmatch '^[a-z0-9_.]+$') {
        return $code
    }
    return $fallback
}

function Confirm-Manifest([bool]$Required) {
    $manifestPath = Join-Path $PSScriptRoot 'CONTENT-MANIFEST.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        Check (-not $Required) 'p4.manifest_missing'
        return 0
    }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 |
        ConvertFrom-Json
    Check ((Get-ObjectProperty $manifest 'schema') -ceq
        'tracefold.p4-readonly-keyword-search.manifest') `
        'p4.manifest_schema'
    Check ((Get-ObjectProperty $manifest 'schemaVersion') -eq 1) `
        'p4.manifest_version'

    $prefix = [IO.Path]::GetFullPath($PSScriptRoot) +
        [IO.Path]::DirectorySeparatorChar
    $checked = 0
    foreach ($entry in @((Get-ObjectProperty $manifest 'files'))) {
        $relative = [string](Get-ObjectProperty $entry 'path')
        Check (-not [string]::IsNullOrWhiteSpace($relative)) `
            'p4.manifest_path'
        Check (-not [IO.Path]::IsPathRooted($relative)) `
            'p4.manifest_absolute_path'
        $path = [IO.Path]::GetFullPath(
            (Join-Path $PSScriptRoot $relative.Replace(
                '/',
                [IO.Path]::DirectorySeparatorChar)))
        Check ($path.StartsWith(
            $prefix,
            [StringComparison]::OrdinalIgnoreCase)) `
            'p4.manifest_escape'
        Check (Test-Path -LiteralPath $path -PathType Leaf) `
            'p4.manifest_file_missing'
        Check ((Get-Item -LiteralPath $path).Length -eq
            [long](Get-ObjectProperty $entry 'bytes')) `
            'p4.manifest_length'
        Check ((Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash -ceq
            [string](Get-ObjectProperty $entry 'sha256')) `
            'p4.manifest_hash'
        $checked++
    }
    Check ($checked -eq [int](Get-ObjectProperty $manifest 'fileCount')) `
        'p4.manifest_count'
    return $checked
}

function Resolve-CliDirectory {
    if (-not [string]::IsNullOrWhiteSpace($CliDirectory)) {
        return [IO.Path]::GetFullPath($CliDirectory)
    }
    return [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'cli'))
}

function Confirm-Layout([bool]$RequireManifest) {
    $result = Confirm-Manifest $RequireManifest
    $directory = Resolve-CliDirectory
    Check (Test-Path -LiteralPath $directory -PathType Container) `
        'p4.cli_directory_missing'
    foreach ($name in @(
        'TraceFold.Cli.exe',
        'TraceFold.Cli.dll',
        'TraceFold.Cli.runtimeconfig.json',
        'TraceFold.Cli.deps.json',
        'Microsoft.Extensions.DependencyInjection.Abstractions.dll',
        'Microsoft.Extensions.Logging.Abstractions.dll',
        'TraceFold.Media.Application.dll',
        'TraceFold.Media.Domain.dll')) {
        Check (Test-Path -LiteralPath (Join-Path $directory $name) `
            -PathType Leaf) 'p4.cli_file_missing'
    }
    Check (Test-Path -LiteralPath $connectionParserPath -PathType Leaf) `
        'p4.connection_parser_missing'
    return $result
}

function Assert-ConnectionParserLoaded {
    Check ((Get-Command Read-TraceFoldReadOnlyConnectionInfo `
        -ErrorAction SilentlyContinue) -is [Management.Automation.FunctionInfo]) `
        'p4.connection_parser_invalid'
}

function Read-SecureConnection {
    try {
        $secure = Read-Host `
            '粘贴一次单行连接信息（隐藏输入；不会显示、保存或写入日志）' `
            -AsSecureString
    }
    catch {
        Fail 'p4.stdin_eof'
    }
    Check ($null -ne $secure) 'p4.stdin_eof'
    $bstr = [IntPtr]::Zero
    $plain = $null
    try {
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
        try {
            return Read-TraceFoldReadOnlyConnectionInfo `
                -ConnectionText $plain
        }
        catch {
            Fail 'p4.connection_info_invalid'
        }
    }
    finally {
        if ($bstr -ne [IntPtr]::Zero) {
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
        }
        $plain = $null
        $secure = $null
    }
}

function New-ConnectionObject(
    [Guid]$instanceId,
    [Guid]$sessionId,
    [Guid]$spaceId,
    [string]$token) {
    return [pscustomobject]@{
        version = 1
        transport = 'windowsNamedPipe'
        access = 'currentUserOnly'
        endpoint = 'tracefold-read-v1-' + $instanceId.ToString('N')
        token = $token
        tokenFormat = 'base64url32'
        instanceId = $instanceId.ToString('D')
        sessionId = $sessionId.ToString('D')
        spaceId = $spaceId.ToString('D')
        expiresAtUtc = [DateTimeOffset]::UtcNow.AddMinutes(5)
        capabilities = @('context.get', 'search.query')
    }
}

function New-Token {
    $bytes = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
    try {
        return [Convert]::ToBase64String($bytes).
            TrimEnd('=').Replace('+', '-').Replace('/', '_')
    }
    finally {
        [Security.Cryptography.CryptographicOperations]::ZeroMemory($bytes)
    }
}

function Read-Exact([IO.Stream]$stream, [byte[]]$buffer) {
    $offset = 0
    while ($offset -lt $buffer.Length) {
        $read = $stream.Read($buffer, $offset, $buffer.Length - $offset)
        if ($read -eq 0) {
            Fail 'p4.self_test_pipe_eof'
        }
        $offset += $read
    }
}

function Read-Frame([IO.Stream]$stream) {
    $header = [byte[]]::new(4)
    Read-Exact $stream $header
    [uint32]$length =
        ([uint32]$header[0] -shl 24) -bor
        ([uint32]$header[1] -shl 16) -bor
        ([uint32]$header[2] -shl 8) -bor
        [uint32]$header[3]
    Check ($length -gt 0 -and $length -le 16384) `
        'p4.self_test_request_size'
    $body = [byte[]]::new([int]$length)
    Read-Exact $stream $body
    try {
        return [Text.UTF8Encoding]::new($false, $true).GetString($body)
    }
    finally {
        [Security.Cryptography.CryptographicOperations]::ZeroMemory($body)
    }
}

function Write-Frame([IO.Stream]$stream, $value) {
    $body = [Text.UTF8Encoding]::new($false).GetBytes(
        ($value | ConvertTo-Json -Compress -Depth 12))
    try {
        Check ($body.Length -le 262144) 'interop.response_too_large'
        [uint32]$length = $body.Length
        $header = [byte[]]@(
            [byte](($length -shr 24) -band 0xFF),
            [byte](($length -shr 16) -band 0xFF),
            [byte](($length -shr 8) -band 0xFF),
            [byte]($length -band 0xFF))
        $stream.Write($header, 0, $header.Length)
        $stream.Write($body, 0, $body.Length)
        $stream.Flush()
    }
    finally {
        [Security.Cryptography.CryptographicOperations]::ZeroMemory($body)
    }
}

function New-SyntheticSearchResponse(
    [Guid]$requestId,
    [string]$query,
    [string]$behavior,
    [int]$projectionLimit) {
    if ($behavior -ceq 'revoked') {
        return [ordered]@{
            version = 1
            requestId = $requestId.ToString('D')
            error = [ordered]@{
                code = 'interop.revoked'
                cleanupUnknown = $false
            }
        }
    }

    $kinds = @('Library', 'Inbox', 'Authors', 'Series', 'Tags')
    $statuses = @(
        'Succeeded',
        'Succeeded',
        'Succeeded',
        'Succeeded',
        'Succeeded')
    $hasMore = @($false, $false, $false, $false, $false)
    $groupErrors = @($null, $null, $null, $null, $null)
    $projectionTruncated = @($false, $false, $false, $false, $false)
    $items = @(@(), @(), @(), @(), @())
    $overall = 'Completed'
    $overallError = $null
    $overallTruncated = $false

    $newItem = {
        param([string]$kind, [string]$name, [string]$id)
        [ordered]@{
            group = $kind
            id = $id
            displayName = $name
            metadataVersion = 3
            mediaKind = 'Software'
            availability = 'Available'
            inboxState = $null
            taxonomyKind = $null
            referenceCount = 1
            entryKind = 'SoftwarePackage'
            displayNameTruncated = $false
        }
    }

    if ($behavior -ceq 'hit') {
        $items[0] = @(
            & $newItem `
                'Library' `
                'S1-Directory-Keep' `
                '55555555-5555-5555-5555-555555555555')
    }
    elseif ($behavior -ceq 'has-more') {
        $hasMore[0] = $true
    }
    elseif ($behavior -ceq 'chinese') {
        $items[0] = @(
            & $newItem `
                'Library' `
                '离线·阅读示例' `
                '66666666-6666-6666-6666-666666666666')
    }
    elseif ($behavior -ceq 'truncated') {
        $items[0] = @(
            & $newItem `
                'Library' `
                '截断示例' `
                '77777777-7777-7777-7777-777777777777')
        $hasMore[0] = $true
        $projectionTruncated[0] = $true
        $overallTruncated = $true
    }
    if ($behavior -in @('partial', 'partial-empty')) {
        $statuses[1] = 'Failed'
        $hasMore[1] = $null
        $groupErrors[1] = 'search.inbox_failed'
        $overall = 'PartiallyFailed'
        $overallError = 'search.inbox_failed'
    }
    elseif ($behavior -ceq 'wrong-name') {
        $items[0] = @(
            & $newItem `
                'Library' `
                'S1-Directory-Keep-Alias' `
                '55555555-5555-5555-5555-555555555555')
    }

    $groups = for ($index = 0; $index -lt $kinds.Count; $index++) {
        [ordered]@{
            kind = $kinds[$index]
            status = $statuses[$index]
            items = @($items[$index])
            hasMore = $hasMore[$index]
            errorCode = $groupErrors[$index]
            projectionTruncated = $projectionTruncated[$index]
        }
    }
    return [ordered]@{
        version = 1
        requestId = $requestId.ToString('D')
        search = [ordered]@{
            status = $overall
            groups = @($groups)
            errorCode = $overallError
            projectionLimitPerGroup = $projectionLimit
            projectionTruncated = $overallTruncated
        }
    }
}

function Read-Keyword {
    try {
        return Read-Host '关键词'
    }
    catch {
        Fail 'p4.stdin_eof'
    }
}

function Get-DistinctRequestIdCount($childResults) {
    $seen = [System.Collections.Generic.HashSet[guid]]::new()
    foreach ($child in @($childResults)) {
        $requestId = [guid]$child.requestId
        Check ($requestId -ne [Guid]::Empty) `
            'p4.self_test_request_id_invalid'
        Check ($seen.Add($requestId)) `
            'p4.self_test_request_id_reuse'
    }
    return $seen.Count
}

function Invoke-CliChild(
    $connection,
    [string]$query,
    [string]$serverBehavior = '',
    [int]$requestLimit = 0) {
    Check ($query.Length -le 256) 'search.query_too_long'
    if ($requestLimit -eq 0) {
        $requestLimit = [int]$script:effectiveSearchLimit
    }
    Check ($requestLimit -ge 1 -and $requestLimit -le 100) `
        'p4.limit_range'
    $requestId = [Guid]::NewGuid()
    $request = [ordered]@{
        version = 1
        requestId = $requestId.ToString('D')
        method = 'search.query'
        instanceId = ([Guid]::Parse(
            [string](Get-ObjectProperty $connection 'instanceId'))).
            ToString('D')
        sessionId = ([Guid]::Parse(
            [string](Get-ObjectProperty $connection 'sessionId'))).
            ToString('D')
        spaceId = ([Guid]::Parse(
            [string](Get-ObjectProperty $connection 'spaceId'))).
            ToString('D')
        query = $query
        limit = $requestLimit
    }
    $requestJson = $request | ConvertTo-Json -Compress
    $token = [string](Get-ObjectProperty $connection 'token')
    Check (-not $requestJson.Contains(
        $token,
        [StringComparison]::Ordinal)) 'interop.unauthorized'

    $directory = Resolve-CliDirectory
    $server = $null
    $process = $null
    $started = $false
    $wireRequestLimit = $null
    try {
        if (-not [string]::IsNullOrWhiteSpace($serverBehavior)) {
            $endpoint = [string](Get-ObjectProperty $connection 'endpoint')
            $server = [IO.Pipes.NamedPipeServerStream]::new(
                $endpoint,
                [IO.Pipes.PipeDirection]::InOut,
                1,
                [IO.Pipes.PipeTransmissionMode]::Byte,
                [IO.Pipes.PipeOptions]::Asynchronous -bor
                    [IO.Pipes.PipeOptions]::CurrentUserOnly)
        }

        $start = [Diagnostics.ProcessStartInfo]::new()
        $start.FileName = Join-Path $directory 'TraceFold.Cli.exe'
        $start.WorkingDirectory = $directory
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        [void]$start.ArgumentList.Add('--request')
        [void]$start.ArgumentList.Add($requestJson)

        $process = [Diagnostics.Process]::new()
        $process.StartInfo = $start
        $started = $process.Start()
        Check $started 'p4.cli_start'
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.StandardInput.Write($token)
        $process.StandardInput.Write("`n")
        $process.StandardInput.Close()

        if ($null -ne $server) {
            $pipeConnection = $server.WaitForConnectionAsync()
            Check ($pipeConnection.Wait(10000)) `
                'p4.self_test_pipe_timeout'
            $wireRequestJson = Read-Frame $server
            $wireRequest = $wireRequestJson | ConvertFrom-Json
            Check ([string](Get-ObjectProperty $wireRequest 'method') -ceq
                'search.query') 'p4.self_test_request_mismatch'
            Check ([string](Get-ObjectProperty $wireRequest 'query') -ceq
                $query) 'p4.self_test_query_mismatch'
            Check ([string](Get-ObjectProperty $wireRequest 'token') -ceq
                $token) 'p4.self_test_token_mismatch'
            Check ([string](Get-ObjectProperty $wireRequest 'requestId') -ceq
                $requestId.ToString('D')) 'p4.self_test_request_id'
            $wireRequestLimit = [int](Get-ObjectProperty $wireRequest 'limit')
            Check ($wireRequestLimit -eq
                $requestLimit) 'p4.self_test_request_limit'
            Write-Frame $server (
                New-SyntheticSearchResponse `
                    $requestId `
                    $query `
                    $serverBehavior `
                    $requestLimit)
            $server.Disconnect()
            $server.Dispose()
            $server = $null
        }

        Check ($process.WaitForExit(15000)) 'p4.cli_timeout'
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        Check (-not $stdout.Contains(
            $token,
            [StringComparison]::Ordinal)) 'interop.unauthorized'
        Check (-not $stderr.Contains(
            $token,
            [StringComparison]::Ordinal)) 'interop.unauthorized'
        Check (-not [string]::IsNullOrWhiteSpace($stdout)) `
            'p4.response_missing'
        if (-not [string]::IsNullOrWhiteSpace($stderr)) {
            Fail 'p4.cli_stderr'
        }
        return [pscustomobject]@{
            requestId = $requestId
            query = $query
            exitCode = $process.ExitCode
            stdout = $stdout
            wireRequestLimit = $wireRequestLimit
            tokenInArguments = $false
            tokenInOutput = $false
        }
    }
    finally {
        if ($null -ne $server) {
            $server.Dispose()
        }
        if ($null -ne $process) {
            if ($started -and -not $process.HasExited) {
                try { $process.Kill($true) } catch {}
                [void]$process.WaitForExit(5000)
            }
            $process.Dispose()
        }
    }
}

function ConvertTo-SearchSummary($childResult) {
    try {
        $response = $childResult.stdout | ConvertFrom-Json
    }
    catch {
        return [pscustomobject]@{
            query = $childResult.query
            outcome = 'Malformed'
            code = 'p4.response_json'
            fatal = $false
            exitCode = $childResult.exitCode
            total = 0
            groups = @()
            items = @()
        }
    }

    $errorValue = Get-ObjectProperty $response 'error'
    if ($null -ne $errorValue) {
        $code = Get-StableCode `
            ([string](Get-ObjectProperty $errorValue 'code')) `
            'p4.response_error'
        return [pscustomobject]@{
            query = $childResult.query
            outcome = 'Error'
            code = $code
            fatal = $code -in @(
                'interop.unavailable',
                'interop.unauthorized',
                'interop.wrong_instance',
                'interop.wrong_space',
                'interop.expired',
                'interop.revoked',
                'interop.closing')
            exitCode = $childResult.exitCode
            total = 0
            groups = @()
            items = @()
        }
    }

    if ($childResult.exitCode -ne 0) {
        return [pscustomobject]@{
            query = $childResult.query
            outcome = 'Error'
            code = 'p4.cli_exit_' + $childResult.exitCode
            fatal = $false
            exitCode = $childResult.exitCode
            total = 0
            groups = @()
            items = @()
        }
    }

    $search = Get-ObjectProperty $response 'search'
    $groups = @(Get-ObjectProperty $search 'groups')
    if ($null -eq $search -or $groups.Count -ne 5) {
        return [pscustomobject]@{
            query = $childResult.query
            outcome = 'Malformed'
            code = 'p4.response_shape'
            fatal = $false
            exitCode = $childResult.exitCode
            total = 0
            groups = @()
            items = @()
        }
    }

    $status = [string](Get-ObjectProperty $search 'status')
    $overallError = Get-StableCode `
        ([string](Get-ObjectProperty $search 'errorCode')) `
        ''
    $backedGroups = @()
    $items = @()
    $anyFailed = $false
    $truncated = [bool](Get-ObjectProperty $search 'projectionTruncated')
    foreach ($group in $groups) {
        $groupStatus = [string](Get-ObjectProperty $group 'status')
        $groupItems = @(Get-ObjectProperty $group 'items')
        $groupError = Get-StableCode `
            ([string](Get-ObjectProperty $group 'errorCode')) `
            ''
        $hasMore = [bool](Get-ObjectProperty $group 'hasMore')
        $groupTruncated = [bool](
            Get-ObjectProperty $group 'projectionTruncated')
        if ($groupStatus -ceq 'Failed') {
            $anyFailed = $true
        }
        if ($hasMore -or $groupTruncated) {
            $truncated = $true
        }
        $backedGroups += [pscustomobject]@{
            kind = [string](Get-ObjectProperty $group 'kind')
            status = $groupStatus
            errorCode = $groupError
            hasMore = $hasMore
            projectionTruncated = $groupTruncated
            count = $groupItems.Count
        }
        foreach ($item in $groupItems) {
            $items += [pscustomobject]@{
                group = [string](Get-ObjectProperty $item 'group')
                id = [string](Get-ObjectProperty $item 'id')
                displayName =
                    [string](Get-ObjectProperty $item 'displayName')
                mediaKind =
                    [string](Get-ObjectProperty $item 'mediaKind')
                entryKind =
                    [string](Get-ObjectProperty $item 'entryKind')
                availability =
                    [string](Get-ObjectProperty $item 'availability')
                displayNameTruncated = [bool](
                    Get-ObjectProperty $item 'displayNameTruncated')
            }
        }
    }

    $outcome = 'Complete'
    $code = $null
    if ($status -in @('EmptyQuery', 'InvalidQuery')) {
        $outcome = 'Error'
        $code = 'search.' + $status.ToLowerInvariant()
    }
    elseif ($status -ceq 'Failed') {
        $outcome = 'Failed'
        $code = if ([string]::IsNullOrEmpty($overallError)) {
            'search.failed'
        }
        else {
            $overallError
        }
    }
    elseif ($status -ceq 'PartiallyFailed' -or $anyFailed) {
        $outcome = 'Partial'
        $code = if ([string]::IsNullOrEmpty($overallError)) {
            'search.partially_failed'
        }
        else {
            $overallError
        }
    }
    elseif ($truncated) {
        $outcome = 'Truncated'
        $code = 'search.projection_truncated'
    }
    elseif ($items.Count -eq 0) {
        $outcome = 'Empty'
    }

    return [pscustomobject]@{
        query = $childResult.query
        outcome = $outcome
        code = $code
        fatal = $false
        exitCode = $childResult.exitCode
        total = $items.Count
        groups = @($backedGroups)
        items = @($items)
        projectionLimit =
            [int](Get-ObjectProperty $search 'projectionLimitPerGroup')
        projectionTruncated = $truncated
    }
}

function Get-GroupLabel([string]$kind) {
    switch ($kind) {
        'Library' { '正式文件库' }
        'Inbox' { '待入库' }
        'Authors' { '作者' }
        'Series' { '系列' }
        'Tags' { '标签' }
        default { $kind }
    }
}

function Get-GroupStatusLabel([string]$status) {
    switch ($status) {
        'Succeeded' { '成功' }
        'Failed' { '失败' }
        'NotRequested' { '未请求' }
        default { $status }
    }
}

function ConvertTo-Utf16CodeUnits([string]$value) {
    return (($value.ToCharArray() | ForEach-Object {
        '{0:X4}' -f [int]$_
    }) -join ' ')
}

function Write-SearchSummary($summary) {
    Write-Output ('关键词：' + $summary.query)
    if ($summary.outcome -in @('Error', 'Malformed', 'Failed')) {
        $label = if ($summary.outcome -eq 'Failed') {
            '查询失败'
        }
        else {
            '无法完成查询'
        }
        Write-Output ($label + '；稳定代码=' + $summary.code)
        return
    }

    if ($summary.total -eq 0) {
        if ($summary.outcome -eq 'Partial') {
            Write-Output '结果：当前返回 0 条；仍有未完成分组。'
        }
        elseif ($summary.outcome -eq 'Truncated') {
            Write-Output '结果：当前返回 0 条；仍有更多结果或截断内容。'
        }
        else {
            Write-Output '结果：无命中'
        }
    }
    elseif ($summary.outcome -eq 'Partial') {
        Write-Output ('结果：当前返回 ' + $summary.total +
            ' 条；仍有未完成分组。')
    }
    elseif ($summary.outcome -eq 'Truncated') {
        Write-Output ('结果：当前返回 ' + $summary.total +
            ' 条；仍有更多结果或截断内容。')
    }
    else {
        Write-Output ('结果：命中 ' + $summary.total + ' 条')
    }
    foreach ($group in $summary.groups) {
        $line = '  ' + (Get-GroupLabel $group.kind) + '：' +
            $group.count + '；状态=' +
            (Get-GroupStatusLabel $group.status)
        if (-not [string]::IsNullOrWhiteSpace($group.errorCode)) {
            $line += '；错误=' + $group.errorCode
        }
        if ($group.hasMore) {
            $line += '；还有更多'
        }
        if ($group.projectionTruncated) {
            $line += '；已截断'
        }
        Write-Output $line
    }
    Write-Output ('本地每组投影上限：' + $summary.projectionLimit +
        '；HasMore 表示 Host 查询在该组已有更多匹配，但不提供总数或翻页。')
    foreach ($item in $summary.items) {
        $name = $item.displayName
        if ($item.displayNameTruncated) {
            $name += '…'
        }
        $line = '  [' + (Get-GroupLabel $item.group) + '] ' + $name +
            '；ID=' + $item.id
        if (-not [string]::IsNullOrWhiteSpace($item.entryKind)) {
            $line += '；类型=' + $item.entryKind
        }
        if (-not [string]::IsNullOrWhiteSpace($item.availability)) {
            $line += '；可用性=' + $item.availability
        }
        Write-Output $line
    }
    if ($summary.outcome -eq 'Partial') {
        Write-Output ('部分分组失败；稳定代码=' + $summary.code)
    }
    elseif ($summary.outcome -eq 'Truncated') {
        Write-Output ('结果不完整；稳定代码=' + $summary.code)
    }
    else {
        Write-Output '查询完成。'
    }
}

function Invoke-SelfTest {
    $stage = 'connection'
    $connection = $null
    $connectionText = $null
    $token = $null
    try {
        $stage = 'connection-token'
        [Guid]$instanceId = [Guid]::NewGuid()
        [Guid]$sessionId = [Guid]::NewGuid()
        [Guid]$spaceId = [Guid]::NewGuid()
        $token = New-Token
        $stage = 'connection-json'
        $connectionText = (
            New-ConnectionObject $instanceId $sessionId $spaceId $token |
                ConvertTo-Json -Compress)
        $stage = 'connection-parse'
        $connection = Read-TraceFoldReadOnlyConnectionInfo `
            -ConnectionText $connectionText
        $stage = 'connection-redaction'
        Check ($connection.ToString() -ceq
            'TraceFold.ReadOnly.ConnectionInfo [redacted]') `
            'p4.self_test_connection_redaction'

        $stage = 'hit'
        $hitChild = Invoke-CliChild $connection 'S1-Directory-Keep' 'hit'
        $hit = ConvertTo-SearchSummary $hitChild
        Check ($hitChild.exitCode -eq 0 -and
            $hit.outcome -ceq 'Complete' -and
            $hit.total -eq 1 -and
            $hit.items[0].displayName -ceq 'S1-Directory-Keep') `
            'p4.self_test_hit'

        $stage = 'empty'
        $emptyChild = Invoke-CliChild $connection 'README.txt' 'empty'
        $empty = ConvertTo-SearchSummary $emptyChild
        Check ($emptyChild.exitCode -eq 0 -and
            $empty.outcome -ceq 'Empty' -and
            $empty.total -eq 0) 'p4.self_test_empty'

        $stage = 'chinese'
        $chineseQuery = '中文 检索'
        $chineseChild = Invoke-CliChild `
            $connection $chineseQuery 'chinese'
        $chinese = ConvertTo-SearchSummary $chineseChild
        Check ($chinese.outcome -ceq 'Complete' -and
            $chinese.total -eq 1 -and
            $chinese.items[0].displayName -ceq '离线·阅读示例') `
            'p4.self_test_chinese'

        $stage = 'partial'
        $partialChild = Invoke-CliChild `
            $connection 'S1-Directory-Keep' 'partial'
        $partial = ConvertTo-SearchSummary $partialChild
        Check ($partialChild.exitCode -eq 0 -and
            $partial.outcome -ceq 'Partial' -and
            $partial.code -ceq 'search.inbox_failed') `
            'p4.self_test_partial'

        $stage = 'partial-empty'
        $partialEmptyChild = Invoke-CliChild `
            $connection 'README.txt' 'partial-empty'
        $partialEmpty = ConvertTo-SearchSummary $partialEmptyChild
        Check ($partialEmptyChild.exitCode -eq 0 -and
            $partialEmpty.outcome -ceq 'Partial' -and
            $partialEmpty.total -eq 0 -and
            $partialEmpty.code -ceq 'search.inbox_failed') `
            'p4.self_test_partial_empty'

        $stage = 'has-more'
        $hasMoreChild = Invoke-CliChild `
            $connection 'has-more-only' 'has-more'
        $hasMore = ConvertTo-SearchSummary $hasMoreChild
        Check ($hasMoreChild.exitCode -eq 0 -and
            $hasMore.outcome -ceq 'Truncated' -and
            $hasMore.total -eq 0 -and
            $hasMore.groups[0].hasMore) `
            'p4.self_test_has_more_only'

        $stage = 'truncated'
        $truncatedChild = Invoke-CliChild `
            $connection '截断 示例' 'truncated'
        $truncated = ConvertTo-SearchSummary $truncatedChild
        Check ($truncatedChild.exitCode -eq 0 -and
            $truncated.outcome -ceq 'Truncated' -and
            $truncated.code -ceq 'search.projection_truncated') `
            'p4.self_test_truncated'

        $stage = 'revoked'
        $revokedChild = Invoke-CliChild `
            $connection 'S1-Directory-Keep' 'revoked'
        $revoked = ConvertTo-SearchSummary $revokedChild
        Check ($revokedChild.exitCode -eq 1 -and
            $revoked.outcome -ceq 'Error' -and
            $revoked.code -ceq 'interop.revoked' -and
            $revoked.fatal) 'p4.self_test_revoked'

        $stage = 'summary-formatting'
        $hitText = (@(Write-SearchSummary $hit) -join "`n")
        $emptyText = (@(Write-SearchSummary $empty) -join "`n")
        $partialText = (@(Write-SearchSummary $partial) -join "`n")
        $partialEmptyText =
            (@(Write-SearchSummary $partialEmpty) -join "`n")
        $hasMoreText = (@(Write-SearchSummary $hasMore) -join "`n")
        $truncatedText = (@(Write-SearchSummary $truncated) -join "`n")
        Check ($hitText.Contains('正式文件库：1') -and
            $hitText.Contains('S1-Directory-Keep') -and
            $hitText.Contains(
                '本地每组投影上限：' +
                [string](Get-ObjectProperty $hit 'projectionLimit')) -and
            $emptyText.Contains('结果：无命中') -and
            $partialText.Contains('部分分组失败') -and
            $partialEmptyText.Contains('当前返回 0 条') -and
            $partialEmptyText.Contains('未完成分组') -and
            $hasMoreText.Contains('当前返回 0 条') -and
            $hasMoreText.Contains('更多结果') -and
            -not $partialEmptyText.Contains('结果：无命中') -and
            -not $hasMoreText.Contains('结果：无命中') -and
            $truncatedText.Contains('结果不完整')) `
            'p4.self_test_summary_format'

        $stage = 'request-ids'
        $childResults = @(
            $hitChild,
            $emptyChild,
            $chineseChild,
            $partialChild,
            $partialEmptyChild,
            $hasMoreChild,
            $truncatedChild,
            $revokedChild)
        $distinctRequestIds =
            Get-DistinctRequestIdCount $childResults
        Check ($distinctRequestIds -eq 8) `
            'p4.self_test_request_id_count'

        $stage = 'request-id-duplicate-guard'
        $duplicateRejected = $false
        try {
            $duplicateProbe = @($childResults)
            $duplicateProbe[-1] = $duplicateProbe[0]
            [void](Get-DistinctRequestIdCount $duplicateProbe)
        }
        catch {
            if ($_.Exception.Message -ceq
                'p4.self_test_request_id_reuse') {
                $duplicateRejected = $true
            }
            else {
                throw
            }
        }
        Check $duplicateRejected 'p4.self_test_request_id_guard'

        $stage = 'result'
        $result = [ordered]@{}
        $result.status = 'Passed'
        $result.requestedLimit = [int]$script:effectiveSearchLimit
        $result.requestLimitObserved = [int]$hitChild.wireRequestLimit
        $result.projectionLimitObserved =
            [int](Get-ObjectProperty $hit 'projectionLimit')
        $result.hitCount = $hit.total
        $result.hitDisplayName = $hit.items[0].displayName
        $result.emptyCount = $empty.total
        $result.chineseQueryUtf16 =
            ConvertTo-Utf16CodeUnits $chinese.query
        $result.chineseDisplayNameUtf16 =
            ConvertTo-Utf16CodeUnits $chinese.items[0].displayName
        $result.partialOutcome = $partial.outcome
        $result.partialCode = $partial.code
        $result.truncatedOutcome = $truncated.outcome
        $result.truncatedCode = $truncated.code
        $result.revokedExitCode = $revokedChild.exitCode
        $result.revokedCode = $revoked.code
        $result.tokenInArguments = $hitChild.tokenInArguments
        $result.tokenInOutput = $hitChild.tokenInOutput
        $result.summaryFormattingVerified = $true
        $result.connectionToString = $connection.ToString()
        $result.distinctRequestIds = $distinctRequestIds
        $result.duplicateRequestIdGuard = $duplicateRejected
        $json = $result | ConvertTo-Json -Compress -Depth 6
        $script:selfTestResult = $json
        return
    }
    catch {
        $code = Get-StableCode `
            $_.Exception.Message `
            ('p4.self_test_' + $stage)
        Fail $code
    }
    finally {
        $connection = $null
        $connectionText = $null
        $token = $null
    }
}

try {
    [int]$parsedLimit = 0
    if (-not [int]::TryParse($Limit, [ref]$parsedLimit) -or
        $parsedLimit -lt 1 -or
        $parsedLimit -gt 100) {
        Fail 'p4.limit_range'
    }
    $script:effectiveSearchLimit = $parsedLimit
    if (-not $SelfTest -and
        -not [string]::IsNullOrWhiteSpace($CliDirectory)) {
        Fail 'p4.cli_override_forbidden'
    }
    $checked = Confirm-Layout -RequireManifest (-not $SelfTest)
    if ($VerifyOnly) {
        Write-Output (
            'P4 READ-ONLY KEYWORD SEARCH VERIFY: PASS files=' + $checked)
        Write-Output 'Host: NOT CONTACTED'
        exit 0
    }
    if ($PrepareOnly) {
        Write-Output (
            'P4 READ-ONLY KEYWORD SEARCH PREPARE: PASS files=' + $checked)
        Write-Output 'Host: NOT CONTACTED'
        exit 0
    }
    if ($SelfTest) {
        . $connectionParserPath
        Assert-ConnectionParserLoaded
        Invoke-SelfTest
        Write-Output $script:selfTestResult
        exit 0
    }

    Check (-not [Console]::IsInputRedirected) 'p4.stdin_interactive_required'
    . $connectionParserPath
    Assert-ConnectionParserLoaded
    $connection = $null
    $hadIssue = $false
    try {
        $connection = Read-SecureConnection
        Write-Output ('连接空间：' +
            ([Guid]::Parse([string]$connection.SpaceId)).ToString('D'))
        Write-Output ('授权到期：' +
            $connection.ExpiresAtUtc.ToUniversalTime().ToString('O'))
        Write-Output '输入关键词查询当前空间；输入 :q 结束。'
        while ($true) {
            $query = Read-Keyword
            if ($null -eq $query) {
                Write-Output '输入已结束；稳定代码=p4.stdin_eof'
                $hadIssue = $true
                break
            }
            if ($query -ceq ':q') {
                break
            }
            if ([string]::IsNullOrWhiteSpace($query)) {
                Write-Output '本地未提交；稳定代码=search.query_empty'
                $hadIssue = $true
                continue
            }
            if ($query.Length -gt 256) {
                Write-Output '本地未提交；稳定代码=search.query_too_long'
                $hadIssue = $true
                continue
            }
            try {
                $child = Invoke-CliChild $connection $query
                $summary = ConvertTo-SearchSummary $child
                Write-SearchSummary $summary
                if ($summary.outcome -notin @('Complete', 'Empty')) {
                    $hadIssue = $true
                }
                if ($summary.fatal) {
                    break
                }
            }
            catch {
                $code = Get-StableCode `
                    $_.Exception.Message `
                    'p4.keyword_search_failed'
                Write-Output ('无法完成查询；稳定代码=' + $code)
                $hadIssue = $true
                if ($code -in @(
                    'interop.unavailable',
                    'interop.unauthorized',
                    'interop.wrong_instance',
                    'interop.wrong_space',
                    'interop.expired',
                    'interop.revoked',
                    'interop.closing')) {
                    break
                }
            }
        }
        Write-Output '查询已结束；请在 TraceFold 中撤销外部只读连接。'
    }
    finally {
        $connection = $null
    }
    if ($hadIssue) {
        exit 1
    }
    exit 0
}
catch {
    $code = Get-StableCode `
        $_.Exception.Message `
        'p4.keyword_search_failed'
    if ($SelfTest) {
        Write-Output (
            '{"status":"Failed","code":"' + $code + '"}')
    }
    else {
        Write-Output ('P4 READ-ONLY KEYWORD SEARCH: FAIL code=' + $code)
    }
    exit 2
}
