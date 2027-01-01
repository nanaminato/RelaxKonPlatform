# PowerShell 7.3+, local port 5112. No real project sources or signing keys needed.
param([Parameter(Mandatory)][string]$Server,[Parameter(Mandatory)][string]$Artifacts)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$dll=(Resolve-Path $Server).Path
$root=Join-Path ([IO.Path]::GetFullPath($Artifacts)) ([guid]::NewGuid().ToString('N'))
$repo=Join-Path $root 'repo'
$tokens=@{}
$users=foreach($name in 'alice','bob','reviewer','builder','admin') {
    $tokens[$name]=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $role=if($name -in 'alice','bob'){'developer'}else{$name}
    @{Name=$name; Role=$role; TokenHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($tokens[$name])))}
}
function Invoke-LocalApi($user,$path='submissions',$body=$null,$code=200) {
    $params=@{Uri="http://127.0.0.1:5112/api/publisher/$path";Headers=@{Authorization="Bearer $($tokens[$user])"};SkipHttpErrorCheck=$true;TimeoutSec=35}
    if($body){$params.Method='POST';$params.Body=($body|ConvertTo-Json);$params.ContentType='application/json; charset=utf-8'}
    $r=Invoke-WebRequest @params
    if($r.StatusCode -ne $code){throw "$user $path expected $code got $($r.StatusCode) $($r.Content)"}
    if($code -eq 200){$r.Content|ConvertFrom-Json}
}
function Start-SubmissionTest {
    $script:proc=Start-Process dotnet -ArgumentList ('"'+$dll+'"') -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput "$root/log" -RedirectStandardError "$root/err"
    for($i=0;$i -lt 40;$i++){
        Start-Sleep -Milliseconds 250
        if($proc.HasExited){throw "Server failed: $root"}
        try{if((Invoke-LocalApi alice session).role -eq 'developer'){return}}catch{}
    }
    throw "Server timeout: $root"
}
function Add-Revision {
    git -C $repo add .
    git -C $repo -c user.name=Test -c user.email=test@example.invalid commit -qm fixture
    git -C $repo rev-parse HEAD
}
[IO.Directory]::CreateDirectory($repo)|Out-Null
git init -q $repo
@{PublisherUsers=$users;PublisherPaths=@{Workspace="$root/private"}
 CommunityProjects=@(
    @{Author='alice';Kind='app';Id='alice.notes';Repository=$repo}
    @{Author='alice';Kind='module';Id='alice.cloud';Repository=$repo}
 )}|ConvertTo-Json -Depth 5|Set-Content "$root/appsettings.Local.json"
'<Project><Target Name="Demo"><Exec Command="do-not-execute" /></Target></Project>'|Set-Content "$repo/Example.csproj"
'{"id":"alice.notes","version":"1.0.0"}'|Set-Content "$repo/manifest.json"
'{"moduleId":"alice.cloud","project":"Example.csproj","runtime":"module-host","rids":["linux-x64"]}'|Set-Content "$repo/module-release.json"
'// original'|Set-Content "$repo/Example.cs"
$request=@{kind='app';id='alice.notes';commit=(Add-Revision);version='1.0.0';project='Example.csproj';license='MIT';permissions='无';notes='首次';rids=@();consent=$true}
try {
    Start-SubmissionTest
    Invoke-LocalApi alice channels $null 403
    Invoke-LocalApi alice tasks $null 403
    Invoke-LocalApi builder submissions $null 403
    Invoke-LocalApi bob submissions $request 400
    $bad=$request.Clone();$bad.id='relaxkonos.notepad'
    Invoke-LocalApi alice submissions $bad 400
    $bad=$request.Clone();$bad.consent=$false
    Invoke-LocalApi alice submissions $bad 400
    $bad=$request.Clone();$bad.commit='HEAD'
    Invoke-LocalApi alice submissions $bad 400
    '// uncommitted'|Set-Content "$repo/Example.cs"
    $first=Invoke-LocalApi alice submissions $request
    $again=Invoke-LocalApi alice submissions $request
    if($again.key -ne $first.key -or !$first.report.findings.Count -or $first.decision){throw 'Invalid first submission'}
    if((Invoke-LocalApi bob).records.Count){throw 'Cross-author access'}
    $index=[Array]::IndexOf($first.files.path,'Example.cs')
    $file="submissions/$($first.key)/files/$index"
    if((Invoke-LocalApi reviewer $file).text.Trim() -ne '// original'){throw 'Read dirty tree'}
    $url="submissions/$($first.key)/decision"
    $decision=@{action='return';comment='移除外部进程';snapshot=$first.snapshot}
    Invoke-LocalApi alice $url $decision 403
    Invoke-LocalApi reviewer $url $decision |Out-Null
    Invoke-LocalApi reviewer $url $decision 400
    Write-Host 'PASS identity, consent, duplicate, snapshot, mock report, return'
    '<Project />'|Set-Content "$repo/Example.csproj"
    $request.commit=Add-Revision
    $request.notes='已移除外部进程'
    Invoke-LocalApi alice submissions $request 400
    $request.previous=$first.key
    $second=Invoke-LocalApi alice submissions $request
    if($second.revision -ne 2 -or $second.snapshot -eq $first.snapshot -or $second.changes.Count -ne 2 -or $second.report.findings.Count){throw 'Invalid revision'}
    $url="submissions/$($second.key)/decision"
    $decision.action='approve';$decision.comment='复审通过'
    Invoke-LocalApi reviewer $url $decision 400
    $decision.snapshot=$second.snapshot
    Invoke-LocalApi reviewer $url $decision|Out-Null
    $request.Remove('previous')
    $request.id='alice.cloud';$request.kind='module';$request.rids=@('linux-x64')
    $mod=Invoke-LocalApi alice submissions $request
    $decision.action='return';$decision.comment='请完善权限声明'
    Invoke-LocalApi reviewer "submissions/$($mod.key)/decision" $decision|Out-Null
    $request.previous=$mod.key
    $request.permissions='只读取用户选定的目录'
    $request.notes='补充权限用途'
    $retry=Invoke-LocalApi alice submissions $request
    if($retry.revision -ne 2 -or $retry.snapshot -ne $mod.snapshot){throw 'Module revision failed'}
    $decision.action='reject';$decision.comment='需要重新设计'
    Invoke-LocalApi reviewer "submissions/$($retry.key)/decision" $decision|Out-Null
    $request.Remove('previous')
    'password=sample-value'|Set-Content "$repo/config.txt"
    $request.commit=Add-Revision
    $request.version='1.0.1'
    Invoke-LocalApi alice submissions $request 400
    $proc.Kill($true);$proc.WaitForExit()
    Start-SubmissionTest
    $rows=(Invoke-LocalApi alice).records
    if($rows.Count -ne 4 -or $rows.decision.action -notcontains 'approve' -or $rows.decision.action -notcontains 'reject'){throw 'Persistence failed'}
    if((Invoke-LocalApi reviewer $file).text.Trim() -ne '// original'){throw 'Snapshot changed'}
    if(Test-Path "$root/private/output"){throw 'Unexpected release'}
    'corrupt'|Set-Content "$root/private/submissions/$($first.snapshot).snapshot"
    Invoke-LocalApi reviewer $file $null 400
    Write-Host 'PASS revision, stale approval, re-review, module rejection, secret blocking, restart, integrity'
}finally{
    if($proc -and !$proc.HasExited){$proc.Kill($true);$proc.WaitForExit()}
}
