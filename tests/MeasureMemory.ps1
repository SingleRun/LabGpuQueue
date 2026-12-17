[CmdletBinding()]
param([string]$Bin,[int]$Windows=3,[switch]$ShareProfile,[switch]$ReadOnlyMonitor)
$ErrorActionPreference='Stop'
if($Windows -lt 1 -or $Windows -gt 5){throw 'Use 1 to 5 test clients.'}
if (!$Bin) {$Bin=Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'}
$Bin=(Resolve-Path -LiteralPath $Bin).Path
if($ReadOnlyMonitor -and (Get-Service -Name LabGpuQueue -ErrorAction SilentlyContinue)){throw 'Read-only test requires no installed scheduler.'}
$oldId=$env:GPUQ_TEST_ID
$oldWeb=$env:WEBVIEW2_USER_DATA_FOLDER
$env:GPUQ_TEST_ID=[guid]::NewGuid().ToString('N').Substring(0,16)
$root=Join-Path $env:LOCALAPPDATA 'LabGpuQueue'
$dir=Join-Path $root ("test-"+$env:GPUQ_TEST_ID)
$null=New-Item -ItemType Directory -Path $dir
$clients=@()
$server=$null
$exe=Join-Path $dir 'MemoryHost.exe'
$category=New-Object Diagnostics.PerformanceCounterCategory 'Process'
$webIds=New-Object 'System.Collections.Generic.HashSet[int]'
function Get-QueueMemory([string]$Phase) {
    $d=$category.ReadCategory()
    $members=@{}
    foreach($i in $d['ID Process'].Values) {
        $n=$i.InstanceName
        $processId=[int]$i.Sample.RawValue
        if ($n -notmatch '^(msedgewebview2|memoryhost|gpuq)(#\d+)?$') {continue}
        $members[$processId]=@{Pid=$processId;Name=$n;Parent=[int]$d['Creating Process ID'][$n].Sample.RawValue;
            Private=[long]$d['Working Set - Private'][$n].Sample.RawValue;Commit=[long]$d['Private Bytes'][$n].Sample.RawValue}
    }
    $owned=@($clients | ForEach-Object {$_.Id})
    for($pass=0;$pass -lt 6;$pass++){
        foreach($m in $members.Values){
            if($m.Name -like 'msedgewebview2*' -and ($owned -contains $m.Parent -or $webIds.Contains($m.Parent))){$null=$webIds.Add($m.Pid)}
        }
    }
    $hosts=@($members.Values | Where-Object {$owned -contains $_.Pid})
    $web=@($members.Values | Where-Object {$webIds.Contains($_.Pid)})
    $all=$hosts+$web
    $ram=0L;$commit=0L;$hostRam=0L
    foreach($m in $all){$ram+=$m.Private;$commit+=$m.Commit}
    foreach($m in $hosts){$hostRam+=$m.Private}
    if ($hosts.Count -gt 0 -and $web.Count -eq 0){throw 'WebView2 child processes were not measured.'}
    $schedulerMiB=if($server){[Math]::Round($members[$server.Id].Private/1MB,1)}else{$null}
    [pscustomobject]@{Phase=$Phase;Clients=$hosts.Count;WebView2=$web.Count;HostMiB=[Math]::Round($hostRam/1MB,1);
        PrivateMiB=[Math]::Round($ram/1MB,1);CommitMiB=[Math]::Round($commit/1MB,1);SchedulerMiB=$schedulerMiB}
}
function Write-QueueSamples([string]$Phase) {
    for($i=0;$i -lt 3;$i++) {Get-QueueMemory $Phase | ConvertTo-Json -Compress; Start-Sleep -Seconds 1}
}
function Close-QueueClients {
    for($i=0;$i -lt $clients.Count;$i++){
        [IO.File]::WriteAllText((Join-Path $dir "$i.stop"),'')
    }
    foreach($p in $clients) {if(!$p.WaitForExit(7000)){throw 'Test window did not close'}}
}
try {
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" (Join-Path $PSScriptRoot 'MemoryHost.cs')
    if ($LASTEXITCODE){throw 'Compilation failed.'}
    if(!$ReadOnlyMonitor){
        $server=Start-Process -FilePath (Join-Path $Bin 'gpuq.exe') -ArgumentList '--demo','serve' -WindowStyle Hidden -PassThru
        Start-Sleep -Seconds 1
        if($server.HasExited){throw 'Isolated preview unavailable'}
    }
    for($i=0;$i -lt $Windows;$i++){
        $profile=if($ShareProfile){'shared'}else{"profile-$i"}
        $env:WEBVIEW2_USER_DATA_FOLDER=Join-Path $dir $profile
        $marker=Join-Path $dir $i
        $argsForWindow='"'+(Join-Path $Bin '实验室GPU排队.exe')+'" "'+$marker+'"'
        if($ReadOnlyMonitor){$argsForWindow+=' readonly'}
        $p=Start-Process -FilePath $exe -ArgumentList $argsForWindow -WindowStyle Hidden -PassThru
        $clients+=$p
        for($k=0;$k -lt 55 -and !(Test-Path -LiteralPath "$marker.ready");$k++){if($p.HasExited){throw 'Client stopped early'}; Start-Sleep -Milliseconds 400}
        if(!(Test-Path -LiteralPath "$marker.ready")){throw 'Client did not finish rendering'}
        Write-Output ("Loaded #"+($i+1)+" "+(Get-Content -LiteralPath "$marker.ready" -Raw -Encoding UTF8))
        if ($i -eq 0 -or $i -eq $Windows-1) {Start-Sleep -Seconds 7; Write-QueueSamples "open-$($i+1)"}
    }
    for($i=0;$i -lt $Windows;$i++){[IO.File]::WriteAllText((Join-Path $dir "$i.tray"),'')}
    Start-Sleep -Seconds 7
    Write-QueueSamples 'tray'
    for($i=0;$i -lt $Windows;$i++){[IO.File]::WriteAllText((Join-Path $dir "$i.min"),'')}
    Start-Sleep -Seconds 7
    Write-QueueSamples 'minimized'
    Close-QueueClients
    Start-Sleep -Seconds 5
    $closed=Get-QueueMemory 'closed'
    $closed | ConvertTo-Json -Compress
    if($closed.WebView2 -or $closed.Clients){throw 'Test processes remained after close.'}
}
finally {
    $env:GPUQ_TEST_ID=$oldId
    $env:WEBVIEW2_USER_DATA_FOLDER=$oldWeb
    foreach($p in $clients){if(!$p.HasExited){$p.Kill();$p.WaitForExit()}}
    if($server -and !$server.HasExited){$server.Kill();$server.WaitForExit()}
    $full=(Resolve-Path -LiteralPath $dir).Path
    if([IO.Path]::GetDirectoryName($full) -eq $root -and [IO.Path]::GetFileName($full) -match '^test-[0-9a-f]{16}$' -and
       !((Get-Item -LiteralPath $full).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
