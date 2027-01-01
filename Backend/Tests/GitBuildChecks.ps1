# PowerShell 7.3+. Use only a trusted local RelaxKonOS repository.
param(
    [Parameter(Mandatory)][string]$Cli,
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$Artifacts
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$run = Join-Path ([IO.Path]::GetFullPath($Artifacts)) ([guid]::NewGuid().ToString('N'))
$repo = Join-Path $run 'source'
$work = Join-Path $run 'private'
$plan = Join-Path $run 'plan.json'
$keyPath = Join-Path $run 'test.pem'
$config = Join-Path $run 'test.json'
$previousConfig = $env:RELAXKON_MODULE_CONFIG
function Add-TestCommit([string]$File) {
    Add-Content (Join-Path $repo $File) "// test $([guid]::NewGuid())"
    git -C $repo add -- $File
    git -C $repo -c user.name=Test -c user.email=test@example.invalid commit -qm 'test input'
}
function Assert-Selection([string]$Mode, [string[]]$Expected) {
    $lines = dotnet $Cli $repo $work $Mode $plan | Tee-Object -FilePath "$run/last.log"
    $actual = @($lines | Where-Object { $_ -match '^Build (app|module):' } | ForEach-Object { ($_ -split ' ')[1] })
    if (($actual -join ',') -ne ($Expected -join ',')) { throw ($lines -join [Environment]::NewLine) }
    Write-Host "PASS $Mode [$actual]"
}
[IO.Directory]::CreateDirectory($run) | Out-Null
git clone -q --local --no-hardlinks -- $Repository $repo
Copy-Item (Join-Path $PSScriptRoot '../RelaxKonBuild/plan.example.json') $plan
$app = 'app:relaxkonos.notepad'
$module = 'module:cloud-webdav'
$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    [IO.File]::WriteAllText($keyPath, $key.ExportPkcs8PrivateKeyPem())
    @{ModulePublishing=@{SourceId='publisher-test'; PublisherId='publisher-test'; KeyId='test-key'
        PrivateKeyPath=$keyPath; ArtifactOrigin='https://modules.example/'}} | ConvertTo-Json | Set-Content $config
    $env:RELAXKON_MODULE_CONFIG = $config
    Assert-Selection git-plan @($app,$module)
    if ((Test-Path "$work/output") -or (Test-Path "$work/git-state.json")) { throw 'Preview published' }
    Assert-Selection git-sync @($app,$module)
    Add-TestCommit 'test.md'
    Assert-Selection git-sync @()
    Add-TestCommit 'Applications/RelaxKonOS.App.Notepad/NotepadText.cs'
    Assert-Selection git-plan @($app)
    Assert-Selection git-sync @($app)
    Add-TestCommit 'Shared/RelaxKonOS.CloudStorage.Transport/CloudTransport.cs'
    Assert-Selection git-sync @($module)
    Assert-Selection git-sync @()
    if (@(Get-ChildItem "$work/output/AppDelivery" -Recurse -Filter *.roapp).Count -ne 2 -or
        @(Get-ChildItem "$work/output/ModuleDelivery" -Filter *.rkmodule).Count -ne 4) { throw 'Missing archives' }
    if (git -C $repo status --porcelain) { throw 'Source modified' }
    $targets = Get-Content $plan -Raw | ConvertFrom-Json
    $targets[1].rids += 'linux-arm64'
    $targets | ConvertTo-Json | Set-Content $plan
    Assert-Selection git-plan @($module)
    if (!(Select-String -Path "$run/last.log" -Pattern '^Build module:cloud-webdav \S+ linux-arm64$' -Quiet)) {
        throw 'Expected only the new RID'
    }
    Copy-Item (Join-Path $PSScriptRoot '../RelaxKonBuild/plan.example.json') $plan -Force
    Add-TestCommit 'Shared/RelaxKonOS.Protocol/GitSelectionProbe.cs'
    Assert-Selection git-plan @($app,$module)
} finally {
    $key.Dispose()
    [IO.File]::Delete($keyPath)
    $env:RELAXKON_MODULE_CONFIG = $previousConfig
}
