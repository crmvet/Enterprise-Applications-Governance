# The change tool's step for a change in linked change mode: reports what the change tool says about one change
# (authorized, not authorized or canceled) to the product's record endpoint, POST /api/change-authorizations
# (mcp/contracts/record-endpoint.json, operation record-change-authorization). A sample to copy, never a service.
#
# - Fails soft: it always exits 0. On any error it writes one warning and the change tool goes on.
# - Retries with the same idempotency key and the same body, only where a retry may help: 429 (honoring Retry-After),
#   502, 503 upstream_unavailable, 504 and transport faults. Never 400, 401, 403, 404, 409, 422 or
#   configuration_unavailable.
# - Sends no stored secret. The bearer token comes in ITSM_ACCESS_TOKEN, a short-lived token the change tool's own
#   federated sign-in obtained for this call. The script makes no token request, reads no client secret and never
#   prints the token.
# - Sends the token to one origin only: the one in ITSM_REPORT_URL, over https (plain http only to this machine), and
#   follows no redirect.
#
# Written for Windows PowerShell 5.1 and PowerShell 7 (the local test runs it on whichever the machine has). The settings
# are the same as the bash sample's (README.md).

$ErrorActionPreference = 'Stop'

function Write-ItsmWarning([string] $Message) {
    [Console]::Error.WriteLine('itsm-step: warning: ' + $Message + ' The change tool goes on; the product records nothing for this report.')
    exit 0
}

function Write-ItsmNote([string] $Message) {
    [Console]::Out.WriteLine('itsm-step: ' + $Message)
}

function Get-ItsmSetting([string] $Name) {
    $value = [Environment]::GetEnvironmentVariable($Name)
    if ($null -eq $value) { return '' }
    return $value.Trim()
}

try {
    $url = Get-ItsmSetting 'ITSM_REPORT_URL'
    $token = [Environment]::GetEnvironmentVariable('ITSM_ACCESS_TOKEN')
    $change = Get-ItsmSetting 'ITSM_CHANGE_REQUEST_ID'
    $stateIn = Get-ItsmSetting 'ITSM_STATE'
    $evidence = Get-ItsmSetting 'ITSM_EVIDENCE_URL'
    $number = Get-ItsmSetting 'ITSM_CHANGE_NUMBER'
    $reported = Get-ItsmSetting 'ITSM_REPORTED_ON'
    $noteText = [Environment]::GetEnvironmentVariable('ITSM_NOTE')
    $key = Get-ItsmSetting 'ITSM_IDEMPOTENCY_KEY'
    $timeoutText = Get-ItsmSetting 'ITSM_TIMEOUT_SECONDS'
    $attemptsText = Get-ItsmSetting 'ITSM_MAX_ATTEMPTS'

    if ($url -eq '') { Write-ItsmWarning 'ITSM_REPORT_URL is not set.' }
    if ([string]::IsNullOrEmpty($token)) { Write-ItsmWarning "ITSM_ACCESS_TOKEN is not set. The change tool's federated sign-in gives the step its token." }
    if ($change -eq '') { Write-ItsmWarning 'ITSM_CHANGE_REQUEST_ID is not set.' }
    if ($evidence -eq '') { Write-ItsmWarning 'ITSM_EVIDENCE_URL is not set.' }
    if ($number -eq '') { Write-ItsmWarning "ITSM_CHANGE_NUMBER is not set. The report names the change's own number, or the product refuses it." }

    switch -Regex ($stateIn.ToLowerInvariant().Replace(' ', '-').Replace('_', '-')) {
        '^(authorized|approved)$' { $state = 'authorized'; break }
        '^(not-authorized|rejected|declined)$' { $state = 'not-authorized'; break }
        '^(cancelled|canceled)$' { $state = 'cancelled'; break }
        default { Write-ItsmWarning ("ITSM_STATE is authorized, not-authorized or cancelled, not '" + $stateIn + "'.") }
    }

    # The one origin the token may go to: https, or plain http to this machine. No user name, no key in the URL.
    $target = $null
    if (-not [Uri]::TryCreate($url, [UriKind]::Absolute, [ref] $target) -or ($target.Scheme -ne 'https' -and $target.Scheme -ne 'http')) {
        Write-ItsmWarning 'ITSM_REPORT_URL is not an absolute http or https URL.'
    }
    if ($target.UserInfo -ne '') { Write-ItsmWarning 'ITSM_REPORT_URL carries a user name. Put no credential in the URL.' }
    if ($target.Fragment -ne '') { Write-ItsmWarning 'ITSM_REPORT_URL carries a fragment.' }
    if ($target.Scheme -eq 'http' -and @('127.0.0.1', 'localhost', '[::1]') -notcontains $target.Host) {
        Write-ItsmWarning 'ITSM_REPORT_URL must be https. Plain http goes only to this machine.'
    }
    if ($target.Query -match '[?&](code|sig|key|token|access_token|api-key)=') {
        Write-ItsmWarning 'ITSM_REPORT_URL carries a key in its query. The step signs in with its token only.'
    }
    if (-not $evidence.StartsWith('https://', [StringComparison]::Ordinal)) {
        Write-ItsmWarning 'ITSM_EVIDENCE_URL must be an https link to the change in the change tool.'
    }

    if ($reported -eq '') { $reported = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture) }
    if ($reported -notmatch '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z$') {
        Write-ItsmWarning 'ITSM_REPORTED_ON is a UTC date and time, such as 2026-11-27T08:50:00Z.'
    }

    if ($key -eq '') {
        $who = if ($number -ne '') { $number } else { $change }
        $key = 'itsm-' + $who + '-' + $state + '-' + ($reported -replace '[:-]', '')
    }
    if ($key -notmatch '^[A-Za-z0-9._:-]{1,200}$') { Write-ItsmWarning "ITSM_IDEMPOTENCY_KEY holds letters, digits, '.', '_', ':' and '-' only." }

    $timeout = 20
    if ($timeoutText -ne '') {
        if ($timeoutText -notmatch '^\d+$' -or [int] $timeoutText -lt 1 -or [int] $timeoutText -gt 120) { Write-ItsmWarning 'ITSM_TIMEOUT_SECONDS is 1 to 120.' }
        $timeout = [int] $timeoutText
    }
    $attempts = 3
    if ($attemptsText -ne '') {
        if ($attemptsText -notmatch '^\d+$' -or [int] $attemptsText -lt 1 -or [int] $attemptsText -gt 5) { Write-ItsmWarning 'ITSM_MAX_ATTEMPTS is 1 to 5.' }
        $attempts = [int] $attemptsText
    }

    $report = [ordered]@{
        idempotencyKey = $key
        changeRequestId = $change
        state = $state
        evidenceUrl = $evidence
    }
    if ($number -ne '') { $report.externalChangeNumber = $number }
    $report.reportedOn = $reported
    if (-not [string]::IsNullOrEmpty($noteText)) { $report.note = $noteText }
    $body = [Text.Encoding]::UTF8.GetBytes(($report | ConvertTo-Json -Compress))

    Add-Type -AssemblyName System.Net.Http
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $client = New-Object System.Net.Http.HttpClient($handler)
    $client.Timeout = [TimeSpan]::FromSeconds($timeout)
} catch {
    Write-ItsmWarning ('the step could not start (' + $_.Exception.GetType().Name + ').')
}

$attempt = 1
while ($true) {
    $retry = $false
    $wait = 1
    $reason = ''
    try {
        $request = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Post, $target)
        $request.Headers.Authorization = New-Object System.Net.Http.Headers.AuthenticationHeaderValue('Bearer', $token)
        [void] $request.Headers.TryAddWithoutValidation('Idempotency-Key', $key)
        $content = New-Object System.Net.Http.ByteArrayContent(, $body)
        $content.Headers.ContentType = New-Object System.Net.Http.Headers.MediaTypeHeaderValue('application/json')
        $request.Content = $content
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        $status = [int] $response.StatusCode
        $answer = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if ($status -eq 201) { Write-ItsmNote ("recorded: the change tool's report on change " + $change + ' is a new fact (' + $state + ').'); exit 0 }
        if ($status -eq 200) { Write-ItsmNote 'already recorded: this key was reported before, and nothing new was written.'; exit 0 }
        if ($status -ge 300 -and $status -lt 400) {
            $location = if ($null -ne $response.Headers.Location) { $response.Headers.Location.ToString() } else { '' }
            Write-ItsmWarning ('the product answered ' + $status + " and points to '" + $location + "'. The step follows no redirect: set ITSM_REPORT_URL to the endpoint's own URL.")
        }
        if ($status -eq 429) {
            $reason = 'the product answered 429 rate_limited'
            $retry = $true
            if ($null -ne $response.Headers.RetryAfter) {
                # Retry-After holds either a number of seconds or an HTTP date; only the seconds form sets the wait.
                $retryAfter = $response.Headers.RetryAfter.ToString()
                if ($retryAfter -match '^\d+$') { $wait = [int] $retryAfter }
            }
        } elseif ($status -eq 503) {
            if ($answer -match '"configuration_unavailable"') {
                Write-ItsmWarning 'the product answered 503 configuration_unavailable. An admin fixes the configuration first; the step does not retry.'
            }
            $reason = 'the product answered 503'
            $retry = $true
        } elseif ($status -eq 502 -or $status -eq 504) {
            $reason = "the product's front end answered " + $status
            $retry = $true
        } else {
            $code = if ($answer -match '"code":"([a-z_]+)"') { $Matches[1] } else { 'with no error code' }
            Write-ItsmWarning ('the product answered ' + $status + ' ' + $code + '. A retry would not help.')
        }
    } catch {
        $inner = $_.Exception
        while ($null -ne $inner.InnerException) { $inner = $inner.InnerException }
        $reason = 'the call did not reach the product (' + $inner.GetType().Name + ')'
        $retry = $true
    }

    if (-not $retry -or $attempt -ge $attempts) {
        Write-ItsmWarning ($reason + ' after ' + $attempt + ' attempt(s).')
    }
    if ($wait -lt 1) { $wait = 1 }
    if ($wait -gt 30) { $wait = 30 }
    Start-Sleep -Seconds $wait
    $attempt++
}
