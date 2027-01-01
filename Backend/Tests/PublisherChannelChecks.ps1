# PowerShell 7.3+. Requires a free local Publisher port and a trusted OS checkout.
param([string]$Server, [string]$Repository, [string]$Artifacts)
$ErrorActionPreference = 'Stop'
$run = Join-Path ([IO.Path]::GetFullPath($Artifacts)) ([guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($run) | Out-Null
$serverDll = (Resolve-Path $Server).Path
$base = 'http://127.0.0.1:5112/api/publisher'
$tokens = @{}
function New-KeyConfig($name) {
    $key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try { [IO.File]::WriteAllText("$run/$name.pem", $key.ExportPkcs8PrivateKeyPem()) }
    finally { $key.Dispose() }
    return @{ SourceId="test-$name"; PublisherId='test-publisher'; KeyId="key-$name"
        ArtifactOrigin="https://$name.example/"; PrivateKeyPath="$run/$name.pem" }
}
function Invoke-Api($account,$path,$body=$null,$expected=200) {
    $params = @{Uri="$base/$path";SkipHttpErrorCheck=$true; TimeoutSec=30}
    if ($account) { $params.Headers = @{Authorization="Bearer $($tokens[$account])"} }
    if ($body) { $params.Body = ($body|ConvertTo-Json);$params.ContentType='application/json';$params.Method='POST' }
    $r = Invoke-WebRequest @params
    if ($r.StatusCode -ne $expected) {throw "$account $path $($r.StatusCode) $($r.Content)"}
    if ($expected -lt 400 -and $r.Content) { $r.Content | ConvertFrom-Json }
}
function Invoke-Job($account,$body,$state='succeeded') {
    $job = Invoke-Api $account channels $body 202
    for ($i=0;$i -lt 240 -and !$job.finishedAt;$i++) {
        Start-Sleep -Milliseconds 500
        $job = Invoke-Api $account "jobs/$($job.id)"
    }
    if ($job.state -ne $state) { throw "$($job.step) $($job.state) $($job.error) $($job.logs[-1].message)" }
    Write-Host "PASS $account $($job.step) $state"
    return $job
}
function Start-TestServer {
    $script:proc = Start-Process dotnet -ArgumentList ('"'+$serverDll+'"') -WindowStyle Hidden -WorkingDirectory $run -PassThru -RedirectStandardOutput "$run/server.log" -RedirectStandardError "$run/error.log"
    for ($i=0;$i -lt 40;$i++) {
        Start-Sleep -Milliseconds 250
        if ($proc.HasExited) {throw "Start failed $run"}
        try {if ((Invoke-Api admin session).role -eq 'admin') {return}}catch{}
    }
    throw "Startup timeout $run"
}
try {
    $users = foreach ($role in 'admin','viewer','builder','reviewer') {
        $tokens[$role]=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
        @{Name=$role;Role=$role;TokenHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($tokens[$role])))}
    }
    $plan="$run/plan.json"
    @{ PublisherUsers=$users; ModulePublishing=(New-KeyConfig dev); StablePublishing=(New-KeyConfig stable)
        PublisherPaths=@{Workspace="$run/private";ChannelRoot="$run/feeds";Plan=$plan;RelaxKonOSPath=(Resolve-Path $Repository).Path}
    }|ConvertTo-Json -Depth 5|Set-Content "$run/appsettings.Local.json"
    Start-TestServer
    Invoke-Api '' targets $null 401
    $sync=@{action='sync';channel='dev'}
    Invoke-Api viewer channels $sync 403
    Invoke-Api reviewer channels $sync 403
    Invoke-Api builder channels @{action='approve';channel='stable'} 403
    Invoke-Api reviewer channels @{action='rollback';channel='stable'} 403
    Invoke-Api viewer generate @{kind='app';id='relaxkonos.notepad'} 403
    Invoke-Api admin accounts @{name='viewer';role='disabled'} | Out-Null
    Invoke-Api viewer session $null 401
    Invoke-Api admin accounts @{name='viewer';role='viewer'} | Out-Null
    $failed=Invoke-Job builder $sync failed
    Copy-Item "$PSScriptRoot/../RelaxKonBuild/plan.example.json" $plan
    Invoke-Job builder $sync | Out-Null
    $data=Invoke-Api viewer channels
    if (!$data.dev.expiry -or $data.stable.packages.Count -or !$data.dev.history.Count) {throw 'Invalid channel data'}
    foreach ($kind in 'app','module') {
        $item=$data.dev.packages|Where-Object kind -eq $kind|Select-Object -First 1
        $request=@{action='review';channel='stable';kind=$kind;id=$item.id;version=$item.version}
        $review=Invoke-Job reviewer $request
        if ($review.reviewToken.Length -ne 64) {throw 'Missing review token'}
        $request.action='approve'
        $request.token=$review.reviewToken
        Invoke-Job reviewer $request | Out-Null
    }
    $stable=(Invoke-Api viewer channels).stable
    if ($stable.packages.Count -ne 3 -or $stable.history[0].actor -ne 'reviewer') {throw 'Missing stable release'}
    Invoke-Job admin @{action='renew';channel='stable'} | Out-Null
    Invoke-Job admin @{action='rollback';channel='stable';kind='module';snapshot=$stable.history[0].snapshot} | Out-Null
    $proc.Kill($true)
    $proc.WaitForExit()
    $settings = Get-Content "$run/appsettings.Local.json" -Raw | ConvertFrom-Json -AsHashtable
    $settings.PublisherPaths.AutoSync = $true
    $settings | ConvertTo-Json -Depth 5 | Set-Content "$run/appsettings.Local.json"
    '[]' | Set-Content $plan
    Start-TestServer
    if (!(Invoke-Api viewer tasks | Where-Object id -eq $failed.id)) {throw 'Lost failure'}
    for ($i=0; $i -lt 60; $i++) {
        if ((Invoke-Api viewer tasks | Where-Object { $_.actor -eq 'dev-watch' -and $_.state -eq 'failed' })) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($i -eq 60) {throw 'Automatic build failure not recorded'}
    Write-Host 'PASS access control, task persistence, failure alerts and channel API'
} finally {
    if ($proc -and !$proc.HasExited) { $proc.Kill($true); $proc.WaitForExit() }
    foreach ($name in 'dev','stable') { [IO.File]::Delete("$run/$name.pem") }
}
