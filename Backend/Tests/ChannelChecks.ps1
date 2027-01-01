# PowerShell 7.3+. Run only against trusted local source.
param([string]$Cli, [string]$Repository, [string]$Artifacts)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$run = Join-Path ([IO.Path]::GetFullPath($Artifacts)) ([guid]::NewGuid().ToString('N'))
$repo = Join-Path $run 'source'
$work = Join-Path $run 'channels'
$plan = Join-Path $run 'plan.json'
$before = $env:RELAXKON_MODULE_CONFIG
$beforeStable = $env:RELAXKON_STABLE_CONFIG
function New-TestConfig($name) {
    $key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try { [IO.File]::WriteAllText("$run/$name.pem", $key.ExportPkcs8PrivateKeyPem()) }
    finally { $key.Dispose() }
    @{ModulePublishing=@{SourceId="test-$name"; PublisherId='test-publisher'; KeyId="key-$name"
        PrivateKeyPath="$run/$name.pem"; ArtifactOrigin="https://$name.example/"}} | ConvertTo-Json | Set-Content "$run/$name.json"
    return "$run/$name.json"
}
function Invoke-Channel { dotnet $Cli $repo $work @args }
function Assert-Denied {
    $PSNativeCommandUseErrorActionPreference = $false
    dotnet $Cli $repo $work @args 2>&1 | Out-Null
    if (!$LASTEXITCODE) { throw "Unexpected success $args" }
}
function Get-ModuleCatalog {
    $envelope = Get-Content "$work/stable/output/ModuleDelivery/catalog.json" -Raw | ConvertFrom-Json
    [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($envelope.payload)) | ConvertFrom-Json
}
function Publish-Reviewed($kind,$id,$version) {
    $review = Invoke-Channel review $kind $id $version
    $token = ($review[-1] -split ' ')[-1]
    Assert-Denied approve $kind $id $version bad
    Invoke-Channel approve $kind $id $version $token
    Assert-Denied approve $kind $id $version $token
}
[IO.Directory]::CreateDirectory($run) | Out-Null
git clone -q --local --no-hardlinks -- $Repository $repo
Copy-Item (Join-Path $PSScriptRoot '../RelaxKonBuild/plan.example.json') $plan
try {
    $env:RELAXKON_MODULE_CONFIG = New-TestConfig dev
    $env:RELAXKON_STABLE_CONFIG = New-TestConfig stable
    Invoke-Channel dev-sync $plan | Tee-Object "$run/build.log" | Select-Object -Last 4
    if (Test-Path "$work/stable/output") { throw 'Unapproved Stable' }
    $app = (Get-Content "$work/dev/output/AppDelivery/catalog.json" -Raw | ConvertFrom-Json).releases[0]
    Publish-Reviewed app $app.appId $app.version
    Publish-Reviewed module cloud-webdav 1.0.0
    $first = Get-ModuleCatalog
    if ($first.releases.Count -ne 2 -or $first.sourceId -ne 'test-stable' -or
        $first.releases[0].downloadUri -notlike 'https://stable.example/*') { throw 'Wrong channel' }
    $snapshot = ((Invoke-Channel history stable | ConvertFrom-Json) | Where-Object kind -eq module)[-1].snapshot
    $targets = Get-Content $plan -Raw | ConvertFrom-Json
    $targets[1].version = '1.0.1'
    $targets | ConvertTo-Json | Set-Content $plan
    Invoke-Channel dev-sync $plan | Select-Object -Last 4
    if ((Get-ModuleCatalog).sequence -ne $first.sequence) { throw 'Dev changed Stable' }
    Publish-Reviewed module cloud-webdav 1.0.1
    $second = Get-ModuleCatalog
    if ($second.releases.Count -ne 4) { throw 'Missing Stable release' }
    Invoke-Channel rollback stable module $snapshot
    $restored = Get-ModuleCatalog
    if ($restored.sequence -le $second.sequence -or $restored.releases.Count -ne 2) { throw 'Rollback failed' }
    Invoke-Channel renew stable
    if ((Get-ModuleCatalog).sequence -le $restored.sequence) { throw 'Renew failed' }
    $devSnapshot = ((Invoke-Channel history dev | ConvertFrom-Json) | Where-Object kind -eq module)[0].snapshot
    Invoke-Channel rollback dev module $devSnapshot
    Assert-Denied dev-sync $plan
    Invoke-Channel resume dev module
    Invoke-Channel dev-sync $plan | Select-Object -Last 3
    $appSnapshot = ((Invoke-Channel history stable | ConvertFrom-Json) | Where-Object kind -eq app)[0].snapshot
    Add-Content "$repo/Applications/RelaxKonOS.App.Notepad/NotepadText.cs" '// channel check'
    git -C $repo -c user.name=Test -c user.email=test@example.invalid commit -qam 'app update'
    Invoke-Channel dev-sync $plan | Select-Object -Last 3
    $next = (Get-Content "$work/dev/output/AppDelivery/catalog.json" -Raw | ConvertFrom-Json).releases[0]
    Publish-Reviewed app $next.appId $next.version
    Invoke-Channel rollback stable app $appSnapshot
    $apps = (Get-Content "$work/stable/output/AppDelivery/catalog.json" -Raw | ConvertFrom-Json).releases
    if ($apps.Count -ne 1 -or $apps[0].version -ne $app.version) { throw 'App rollback failed' }
    $settings = Get-Content $env:RELAXKON_STABLE_CONFIG -Raw | ConvertFrom-Json -AsHashtable
    $settings.ModulePublishing.ValiditySeconds = 10
    $settings | ConvertTo-Json | Set-Content $env:RELAXKON_STABLE_CONFIG
    Invoke-Channel renew stable
    Start-Sleep -Milliseconds 8100
    $PSNativeCommandUseErrorActionPreference = $false
    $warning = Invoke-Channel status stable
    if ($LASTEXITCODE -ne 2 -or $warning -notmatch '^WARNING') { throw "Expected warning: $warning" }
    Start-Sleep -Seconds 2
    $expired = Invoke-Channel status stable
    if ($LASTEXITCODE -ne 2 -or $expired -notmatch '^EXPIRED') { throw "Expected expiry: $expired" }
    $PSNativeCommandUseErrorActionPreference = $true
    Invoke-Channel renew stable
    $env:RELAXKON_STABLE_CONFIG = $env:RELAXKON_MODULE_CONFIG
    Assert-Denied status stable
    Write-Host 'PASS channel isolation, approval, rollback, renewal and resume'
} finally {
    foreach ($name in 'dev','stable') { [IO.File]::Delete("$run/$name.pem") }
    $env:RELAXKON_MODULE_CONFIG = $before
    $env:RELAXKON_STABLE_CONFIG = $beforeStable
}
