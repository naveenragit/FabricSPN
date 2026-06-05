# Concurrency test: fire N parallel requests at the Foundry agent and report
# per-thread success/latency plus overall stats.
# Requires PowerShell 7+ for ForEach-Object -Parallel.

param(
    [Parameter(Mandatory = $true)]
    [string]$Endpoint,
    [Parameter(Mandatory = $true)]
    [string]$AgentName,
    [string]$ApiVersion = '2025-05-15-preview',
    [int]   $Threads    = 10,
    [int]   $Throttle   = 0,    # 0 = same as Threads (full concurrency); 1 = serial; N = bounded parallelism
    [switch]$UseSpn
)

if ($Throttle -le 0) { $Throttle = $Threads }

$ErrorActionPreference = 'Stop'

if ($PSVersionTable.PSVersion.Major -lt 7) {
    throw "PowerShell 7+ required (you have $($PSVersionTable.PSVersion)). Run with: pwsh -File <thisScript>"
}

# 10 variations of the same intent
$questions = @(
    "How much compute capacity are we using on average this week?",
    "What's the weekly average CU utilization across our Fabric capacity?",
    "Give me the mean compute usage for the last 7 days.",
    "Average capacity unit consumption this week — what is it?",
    "Show me the average compute (CU) we burned each day this week.",
    "Over the past week, what is our average Fabric capacity utilization?",
    "What is our 7-day rolling average for compute capacity?",
    "On average, how many CUs are we using per day this week?",
    "Average weekly compute load — please calculate it.",
    "What's our typical compute usage this week, on average?"
)
if ($questions.Count -lt $Threads) {
    throw "Need at least $Threads questions; have $($questions.Count)."
}
$questions = $questions[0..($Threads-1)]

# ---- Acquire ONE token up front, share with all threads ----
Write-Host "Acquiring token..." -ForegroundColor Cyan
if ($UseSpn) {
    if (-not $env:AZURE_TENANT_ID -or -not $env:AZURE_CLIENT_ID -or -not $env:AZURE_CLIENT_SECRET) {
        throw 'Set AZURE_TENANT_ID / AZURE_CLIENT_ID / AZURE_CLIENT_SECRET to test as SPN.'
    }
    $tokResp = Invoke-RestMethod -Method Post `
        -Uri "https://login.microsoftonline.com/$($env:AZURE_TENANT_ID)/oauth2/v2.0/token" `
        -Body @{
            grant_type    = 'client_credentials'
            client_id     = $env:AZURE_CLIENT_ID
            client_secret = $env:AZURE_CLIENT_SECRET
            scope         = 'https://ai.azure.com/.default'
        }
    $token = $tokResp.access_token
    $identity = "SPN $($env:AZURE_CLIENT_ID)"
} else {
    $token = az account get-access-token --resource https://ai.azure.com --query accessToken -o tsv
    $identity = (az account show --query user.name -o tsv)
}
Write-Host "Identity : $identity"
Write-Host "Agent    : $AgentName"
Write-Host "Threads  : $Threads"
Write-Host "Throttle : $Throttle"
Write-Host ""

$overall = [System.Diagnostics.Stopwatch]::StartNew()

$results = $questions | ForEach-Object -Parallel {
    $idx        = [array]::IndexOf($using:questions, $_)
    $endpoint   = $using:Endpoint
    $apiVersion = $using:ApiVersion
    $agentName  = $using:AgentName
    $token      = $using:token
    $question   = $_
    $threadNum  = $idx + 1

    $headers = @{ Authorization = "Bearer $token"; 'Content-Type' = 'application/json' }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $startedAt = (Get-Date).ToString('HH:mm:ss.fff')

    $result = [pscustomobject]@{
        Thread     = $threadNum
        StartedAt  = $startedAt
        Question   = $question
        Status     = $null
        DurationS  = $null
        ConvId     = $null
        RespId     = $null
        ToolCalled = $false
        Output     = $null
        Error      = $null
    }

    try {
        # 1) conversation
        $conv = Invoke-RestMethod -Method Post `
            -Uri "$endpoint/openai/conversations?api-version=$apiVersion" `
            -Headers $headers -Body '{}'
        $result.ConvId = $conv.id

        # 2) response
        $body = @{
            input        = $question
            conversation = $conv.id
            tool_choice  = 'auto'
            agent        = @{ name = $agentName; type = 'agent_reference' }
        } | ConvertTo-Json -Depth 6

        $resp = Invoke-RestMethod -Method Post `
            -Uri "$endpoint/openai/responses?api-version=$apiVersion" `
            -Headers $headers -Body $body

        $sw.Stop()
        $result.DurationS = [math]::Round($sw.Elapsed.TotalSeconds, 2)
        $result.Status    = $resp.status
        $result.RespId    = $resp.id
        $result.ToolCalled = [bool]($resp.output | Where-Object { $_.type -like 'fabric_dataagent*call' })

        # First output_text fragment
        foreach ($item in $resp.output) {
            if ($item.content) {
                foreach ($c in $item.content) {
                    if ($c.text) { $result.Output = $c.text; break }
                }
            }
            if ($result.Output) { break }
        }
        if ($result.Output) {
            $oneLine = ($result.Output -replace '\s+', ' ').Trim()
            $result.Output = $oneLine.Substring(0, [Math]::Min(160, $oneLine.Length))
        }
    } catch {
        $sw.Stop()
        $result.DurationS = [math]::Round($sw.Elapsed.TotalSeconds, 2)
        $result.Status    = 'ERROR'
        # Invoke-RestMethod in PS7 puts the response body in $_.ErrorDetails.Message
        $msg = if ($_.ErrorDetails -and $_.ErrorDetails.Message) {
            $_.ErrorDetails.Message
        } else {
            $_.Exception.Message
        }
        $clean = ($msg -replace '\s+',' ').Trim()
        $result.Error = $clean.Substring(0, [Math]::Min(600, $clean.Length))
    }

    $statusMsg = if ($result.Error) { "ERR: $($result.Error)" } else { "OK" }
    $color     = if ($result.Status -eq 'completed') { 'Green' } else { 'Red' }
    Write-Host ("T{0,-2}  {1,6}s  {2,-10}  tool={3}  {4}" -f `
        $result.Thread, $result.DurationS, $result.Status, $result.ToolCalled, $statusMsg) `
        -ForegroundColor $color

    $result
} -ThrottleLimit $Throttle

$overall.Stop()

Write-Host ""
Write-Host "=== Per-thread results ===" -ForegroundColor Cyan
$results | Sort-Object Thread | Format-Table Thread, DurationS, Status, ToolCalled, RespId -AutoSize

Write-Host "=== Summary ===" -ForegroundColor Cyan
$ok   = @($results | Where-Object Status -eq 'completed')
$err  = @($results | Where-Object Status -ne 'completed')
$durs = $ok.DurationS
$stats = [pscustomobject]@{
    Threads      = $Threads
    Succeeded    = $ok.Count
    Failed       = $err.Count
    ToolCalled   = @($ok | Where-Object ToolCalled).Count
    Wall_s       = [math]::Round($overall.Elapsed.TotalSeconds, 2)
    Min_s        = if ($durs) { [math]::Round(($durs | Measure-Object -Minimum).Minimum, 2) }
    Avg_s        = if ($durs) { [math]::Round(($durs | Measure-Object -Average).Average, 2) }
    Max_s        = if ($durs) { [math]::Round(($durs | Measure-Object -Maximum).Maximum, 2) }
    Speedup_vs_serial = if ($durs) { [math]::Round((($durs | Measure-Object -Sum).Sum) / $overall.Elapsed.TotalSeconds, 2) }
}
$stats | Format-List

Write-Host "=== Sample outputs (first 160 chars) ===" -ForegroundColor Cyan
$results | Sort-Object Thread | ForEach-Object {
    Write-Host ("T{0,-2}: {1}" -f $_.Thread, ($_.Output ?? "(no output)")) -ForegroundColor DarkGray
}
