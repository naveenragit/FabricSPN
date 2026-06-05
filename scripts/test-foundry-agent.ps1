# Test the Foundry agent (with Fabric data agent tool) end-to-end.
# Default: authenticates as the currently signed-in `az` user.
# To test as the SPN (mirrors what the App Service does), first set:
#   $env:AZURE_TENANT_ID     = '<tenant-guid>'
#   $env:AZURE_CLIENT_ID     = '<sp-client-id>'
#   $env:AZURE_CLIENT_SECRET = '<sp-client-secret>'   # do NOT commit
# then run:  .\test-foundry-agent.ps1 -UseSpn -Endpoint <...> -AgentName <...>

param(
    [Parameter(Mandatory = $true)]
    [string]$Endpoint,
    [Parameter(Mandatory = $true)]
    [string]$AgentName,
    [string]$ApiVersion = '2025-05-15-preview',
    [string]$Question   = 'Hello! Briefly: what data can you query?',
    [switch]$UseSpn
)

$ErrorActionPreference = 'Stop'

function Get-Token {
    param([string]$Resource = 'https://ai.azure.com/.default')

    if ($UseSpn) {
        if (-not $env:AZURE_TENANT_ID -or -not $env:AZURE_CLIENT_ID -or -not $env:AZURE_CLIENT_SECRET) {
            throw 'Set AZURE_TENANT_ID / AZURE_CLIENT_ID / AZURE_CLIENT_SECRET env vars to test as SPN.'
        }
        $body = @{
            grant_type    = 'client_credentials'
            client_id     = $env:AZURE_CLIENT_ID
            client_secret = $env:AZURE_CLIENT_SECRET
            scope         = $Resource
        }
        $r = Invoke-RestMethod -Method Post -Uri "https://login.microsoftonline.com/$($env:AZURE_TENANT_ID)/oauth2/v2.0/token" -Body $body
        return $r.access_token
    } else {
        $scope = $Resource -replace '/\.default$',''
        return (az account get-access-token --resource $scope --query accessToken -o tsv)
    }
}

Write-Host "Identity:" -ForegroundColor Cyan
if ($UseSpn) { Write-Host "  SPN $($env:AZURE_CLIENT_ID)" } else { az account show --query "{user:user.name, tenant:tenantId}" -o table }

Write-Host "`nAcquiring token for https://ai.azure.com ..." -ForegroundColor Cyan
$token = Get-Token
$headers = @{ Authorization = "Bearer $token"; 'Content-Type' = 'application/json' }

# 1) Create a conversation
Write-Host "`nCreating conversation..." -ForegroundColor Cyan
$convUrl = "$Endpoint/openai/conversations?api-version=$ApiVersion"
$conv = Invoke-RestMethod -Method Post -Uri $convUrl -Headers $headers -Body '{}'
$convId = $conv.id
Write-Host "  conversationId = $convId"

# 2) Post the question against the named agent
Write-Host "`nCalling agent '$AgentName'..." -ForegroundColor Cyan
$respUrl = "$Endpoint/openai/responses?api-version=$ApiVersion"
$body = @{
    input        = $Question
    conversation = $convId
    tool_choice  = 'auto'
    agent        = @{ name = $AgentName; type = 'agent_reference' }
} | ConvertTo-Json -Depth 6

$sw = [System.Diagnostics.Stopwatch]::StartNew()
try {
    $resp = Invoke-RestMethod -Method Post -Uri $respUrl -Headers $headers -Body $body
    $sw.Stop()
} catch {
    $sw.Stop()
    Write-Host "`n--- ERROR ($($sw.Elapsed.TotalSeconds.ToString('F1'))s) ---" -ForegroundColor Red
    if ($_.Exception.Response) {
        $reader = New-Object System.IO.StreamReader($_.Exception.Response.GetResponseStream())
        Write-Host $reader.ReadToEnd() -ForegroundColor Red
    } else { Write-Host $_.Exception.Message -ForegroundColor Red }
    exit 1
}

Write-Host "`n--- Response (took $($sw.Elapsed.TotalSeconds.ToString('F1'))s) ---" -ForegroundColor Green
Write-Host "responseId: $($resp.id)"
Write-Host "status    : $($resp.status)"
Write-Host "`n-- output_text --"
# output is an array of items; flatten any text parts
foreach ($item in $resp.output) {
    if ($item.content) {
        foreach ($c in $item.content) {
            if ($c.text) { Write-Host $c.text }
            elseif ($c.type -eq 'output_text' -and $c.text) { Write-Host $c.text }
        }
    }
}

Write-Host "`n-- raw JSON (truncated) --" -ForegroundColor DarkGray
($resp | ConvertTo-Json -Depth 8).Substring(0, [Math]::Min(2000, ($resp | ConvertTo-Json -Depth 8).Length))
