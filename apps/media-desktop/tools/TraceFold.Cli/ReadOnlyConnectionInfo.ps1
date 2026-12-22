#requires -Version 7.0
Set-StrictMode -Version Latest

function Read-TraceFoldReadOnlyConnectionInfo {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$ConnectionText
    )

    function Invalid {
        throw 'read-only connection information is invalid'
    }

    if ([string]::IsNullOrWhiteSpace($ConnectionText) -or
        $ConnectionText.Length -gt 8192) {
        Invalid
    }
    $text = $ConnectionText.Trim()
    if ($text.Contains("`r") -or $text.Contains("`n")) {
        Invalid
    }

    $document = $null
    try {
        $document = [Text.Json.JsonDocument]::Parse(
            $text,
            [Text.Json.JsonDocumentOptions]::new())
        $root = $document.RootElement
        if ($root.ValueKind -ne [Text.Json.JsonValueKind]::Object) {
            Invalid
        }

        $expected = [Collections.Generic.HashSet[string]]::new(
            [StringComparer]::Ordinal)
        foreach ($name in @(
            'version',
            'transport',
            'access',
            'endpoint',
            'token',
            'tokenFormat',
            'instanceId',
            'sessionId',
            'spaceId',
            'expiresAtUtc',
            'capabilities')) {
            [void]$expected.Add($name)
        }
        $seen = [Collections.Generic.HashSet[string]]::new(
            [StringComparer]::Ordinal)
        foreach ($property in $root.EnumerateObject()) {
            if (-not $expected.Contains($property.Name) -or
                -not $seen.Add($property.Name)) {
                Invalid
            }
        }
        if ($seen.Count -ne $expected.Count) {
            Invalid
        }

        $version = 0
        $versionParsed = $root.GetProperty('version').TryGetInt32(
            [ref]$version)
        if (-not $versionParsed -or $version -ne 1) {
            Invalid
        }
        $transport = $root.GetProperty('transport')
        $access = $root.GetProperty('access')
        $endpoint = $root.GetProperty('endpoint')
        $token = $root.GetProperty('token')
        $tokenFormat = $root.GetProperty('tokenFormat')
        $instanceText = $root.GetProperty('instanceId')
        $sessionText = $root.GetProperty('sessionId')
        $spaceText = $root.GetProperty('spaceId')
        $expiresText = $root.GetProperty('expiresAtUtc')
        $capabilities = $root.GetProperty('capabilities')
        $hasNonStringValue = $false
        foreach ($candidate in @(
            $transport,
            $access,
            $endpoint,
            $token,
            $tokenFormat,
            $instanceText,
            $sessionText,
            $spaceText,
            $expiresText)) {
            if ($candidate.ValueKind -ne
                [Text.Json.JsonValueKind]::String) {
                $hasNonStringValue = $true
                break
            }
        }
        if ($hasNonStringValue -or
            $capabilities.ValueKind -ne
                [Text.Json.JsonValueKind]::Array -or
            $capabilities.GetArrayLength() -ne 2) {
            Invalid
        }

        $transportValue = $transport.GetString()
        $accessValue = $access.GetString()
        $endpointValue = $endpoint.GetString()
        $tokenValue = $token.GetString()
        $tokenFormatValue = $tokenFormat.GetString()
        if ($transportValue -cne 'windowsNamedPipe' -or
            $accessValue -cne 'currentUserOnly' -or
            $tokenFormatValue -cne 'base64url32' -or
            [string]::IsNullOrEmpty($tokenValue) -or
            $tokenValue -cnotmatch '^[A-Za-z0-9_-]{43}$') {
            Invalid
        }

        $instanceId = [Guid]::Empty
        $sessionId = [Guid]::Empty
        $spaceId = [Guid]::Empty
        $instanceParsed = [Guid]::TryParseExact(
            $instanceText.GetString(),
            'D',
            [ref]$instanceId)
        $sessionParsed = [Guid]::TryParseExact(
            $sessionText.GetString(),
            'D',
            [ref]$sessionId)
        $spaceParsed = [Guid]::TryParseExact(
            $spaceText.GetString(),
            'D',
            [ref]$spaceId)
        if (-not $instanceParsed -or
            -not $sessionParsed -or
            -not $spaceParsed -or
            $instanceId -eq [Guid]::Empty -or
            $sessionId -eq [Guid]::Empty -or
            $spaceId -eq [Guid]::Empty) {
            Invalid
        }

        $expectedEndpoint =
            'tracefold-read-v1-' + $instanceId.ToString('N')
        if (-not [string]::Equals(
                $endpointValue,
                $expectedEndpoint,
                [StringComparison]::Ordinal)) {
            Invalid
        }

        $firstCapability = $capabilities[0]
        $secondCapability = $capabilities[1]
        if ($firstCapability.ValueKind -ne
                [Text.Json.JsonValueKind]::String -or
            $secondCapability.ValueKind -ne
                [Text.Json.JsonValueKind]::String -or
            $firstCapability.GetString() -cne 'context.get' -or
            $secondCapability.GetString() -cne 'search.query') {
            Invalid
        }

        $expiresAtUtc = [DateTimeOffset]::MinValue
        $expiresParsed = [DateTimeOffset]::TryParse(
            $expiresText.GetString(),
            [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind,
            [ref]$expiresAtUtc)
        if (-not $expiresParsed -or
            $expiresAtUtc -le [DateTimeOffset]::UtcNow -or
            $expiresAtUtc -gt
                [DateTimeOffset]::UtcNow.AddMinutes(15)) {
            Invalid
        }

        $result = [pscustomobject]@{
            Version = $version
            Endpoint = $endpointValue
            Token = $tokenValue
            InstanceId = $instanceId
            SessionId = $sessionId
            SpaceId = $spaceId
            ExpiresAtUtc = $expiresAtUtc
        }
        $result.PSObject.TypeNames.Insert(
            0,
            'TraceFold.ReadOnly.ConnectionInfo')
        $result | Add-Member -MemberType ScriptMethod `
            -Name ToString `
            -Value { 'TraceFold.ReadOnly.ConnectionInfo [redacted]' } `
            -Force
        return $result
    }
    catch {
        throw 'read-only connection information is invalid'
    }
    finally {
        if ($null -ne $document) {
            $document.Dispose()
        }
    }
}
