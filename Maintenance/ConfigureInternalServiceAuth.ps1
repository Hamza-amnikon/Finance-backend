param(
    [switch]$VerifyOnly
)

$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$snapshot = Get-Content -LiteralPath (Join-Path $workspace 'tmp/code-review/page-access-snapshot.json') -Raw | ConvertFrom-Json
$companyIds = @($snapshot.grants | Where-Object { $_.companyId -gt 0 } | Select-Object -ExpandProperty companyId -Unique | Sort-Object)
if ($companyIds.Count -eq 0)
{
    throw 'No verified company IDs are available. No credentials were changed.'
}

function Read-FinanceSecrets([string]$project)
{
    [xml]$definition = Get-Content -LiteralPath (Join-Path $workspace "$project/$project.csproj") -Raw
    $secretId = @($definition.Project.PropertyGroup.UserSecretsId | Where-Object { $_ })[0]
    if (-not $secretId)
    {
        throw "The $project User Secrets store is not configured."
    }
    $path = Join-Path ([Environment]::GetFolderPath('ApplicationData')) "Microsoft/UserSecrets/$secretId/secrets.json"
    if (Test-Path -LiteralPath $path)
    {
        return Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    }
    return [PSCustomObject]@{}
}

function Set-FinanceSecrets([string]$project, [hashtable]$values)
{
    $payload = $values | ConvertTo-Json -Depth 8 -Compress
    $result = $payload | & dotnet user-secrets set --project (Join-Path $workspace "$project/$project.csproj") 2>&1
    if ($LASTEXITCODE -ne 0)
    {
        throw "Configuring $project internal credentials failed. Secret values were not printed."
    }
}

$clients = @(
    @{ Id = 'sales-invoices'; Project = 'SalesInvoiceService.API'; Operations = @('sales-invoices.post', 'sales-credit-notes.post') },
    @{ Id = 'purchase-bills'; Project = 'BillService.API'; Operations = @('purchase-bills.post', 'purchase-bills.reverse') },
    @{ Id = 'payment-banking'; Project = 'BankingService.API'; Operations = @('payments-received.post', 'payments-made.post', 'payments-made.reverse') }
)
$server = Read-FinanceSecrets 'AccountingService.API'
foreach ($client in $clients)
{
    $outgoing = Read-FinanceSecrets $client.Project
    $prefix = "InternalServiceAuthentication:Clients:$($client.Id)"
    $existingServerKey = $server.PSObject.Properties["${prefix}:ApiKey"].Value
    $existingClientKey = $outgoing.PSObject.Properties['InternalServiceAuthentication:ApiKey'].Value
    if ($existingServerKey -and $existingClientKey -and $existingServerKey -ne $existingClientKey)
    {
        throw "Existing credentials for $($client.Id) do not match. No automatic rotation was performed."
    }
    $key = $existingServerKey
    if (-not $key)
    {
        $key = $existingClientKey
    }
    if ($VerifyOnly)
    {
        if (-not $key -or $key.Length -lt 32 -or $key -ne $existingClientKey -or $key -ne $existingServerKey)
        {
            throw "Internal credentials for $($client.Id) are not configured consistently."
        }
        Write-Output "Verified $($client.Id) credential pairing."
        continue
    }
    if (-not $key)
    {
        $bytes = New-Object byte[] 32
        $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
        try
        {
            $generator.GetBytes($bytes)
        }
        finally
        {
            $generator.Dispose()
        }
        $key = [Convert]::ToBase64String($bytes)
    }
    $serverValues = @{ "${prefix}:ApiKey" = $key }
    for ($index = 0; $index -lt $client.Operations.Count; $index++)
    {
        $serverValues["${prefix}:Operations:$index"] = $client.Operations[$index]
    }
    for ($index = 0; $index -lt $companyIds.Count; $index++)
    {
        $serverValues["${prefix}:CompanyIds:$index"] = [int]$companyIds[$index]
    }
    Set-FinanceSecrets 'AccountingService.API' $serverValues
    Set-FinanceSecrets $client.Project @{
        'InternalServiceAuthentication:ClientId' = $client.Id
        'InternalServiceAuthentication:ApiKey' = $key
    }
    Write-Output "Configured $($client.Id): $($client.Operations.Count) operations, $($companyIds.Count) companies."
}
Write-Output 'Only local User Secrets were read or configured. No database writes or role-grant changes were performed.'
