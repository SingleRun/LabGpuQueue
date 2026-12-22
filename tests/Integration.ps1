[CmdletBinding()]
param([switch]$ShowTerminal,[string]$Screenshots,[string]$McpSdkDirectory,[switch]$ChipBenchmark,[switch]$LiveMeter)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$q=(Resolve-Path '.\dist\gpuq.exe').Path
$python=(Get-Command python.exe -CommandType Application | Select-Object -First 1).Source
function Assert-QueueTest([bool]$Condition,[string]$Description) {
    if (-not $Condition) {throw "FAIL - $Description"}
    Write-Host "PASS  $Description"
}
function Invoke-TestQueue {
    $text=& $q --demo --json @args
    if (-not $text) {throw "no CLI reply ($LASTEXITCODE)"}
    $r=$text | ConvertFrom-Json
    if (-not $r.ok) {throw "$($r.code) $($r.message)"}
    return $r
}
function Start-TestQueue {
    $p=Start-Process -FilePath $q -ArgumentList '--demo','serve' -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 850
    if ($p.HasExited) {throw 'Demo server not available, close any existing test server.'}
    return $p
}
$old=[Console]::OutputEncoding
[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding($false)
$fixture=Join-Path $PSScriptRoot '实验 fixture.py'
$priorTestId = $env:GPUQ_TEST_ID
$priorShow = $env:GPUQ_TEST_SHOW_CONSOLE
$priorBench = $env:GPUQ_CHIP_BENCH
if($ChipBenchmark -and !$Screenshots){$Screenshots=Join-Path $env:LOCALAPPDATA 'LabGpuQueue.Build\captures'}
$env:GPUQ_CHIP_BENCH=if($ChipBenchmark){'1'}else{'0'}
$env:GPUQ_TEST_SHOW_CONSOLE='0'
$env:GPUQ_TEST_ID = [guid]::NewGuid().ToString("N").Substring(0,16)
$testRoot = Join-Path $env:LOCALAPPDATA ("LabGpuQueue\test-" + $env:GPUQ_TEST_ID)
$service=$null
try {
    $gui=Get-Item -LiteralPath '.\dist\实验室GPU排队.exe'
    Assert-QueueTest ($gui.VersionInfo.ProductName -eq '实验室GPU排队' -and $gui.VersionInfo.FileDescription -eq '实验室GPU排队') 'Windows GUI file and product names'
    Assert-QueueTest ((& $q help | Select-Object -First 1) -like '实验室GPU排队*') 'CLI identifies the same product'
    $service=Start-TestQueue
    $before=Invoke-TestQueue status
    if (@($before.tasks | Where-Object {$_.status -in 'queued','running'}).Count) {throw 'Existing experiments found, skipping demo integration.'}
    $null=Invoke-TestQueue pause
    $csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $boardTest=Join-Path $testRoot 'BoardSync.exe'
    $core='Microsoft.Web.WebView2.Core.dll'
    $forms='Microsoft.Web.WebView2.WinForms.dll'
    foreach($file in $core,$forms,'WebView2Loader.dll',$gui.Name,'gpuq.exe') {
        Copy-Item -LiteralPath (Join-Path $gui.DirectoryName $file) -Destination $testRoot
    }
    & $csc /nologo /platform:x64 /codepage:65001 "/out:$boardTest" /main:LabQueue.BoardSync /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/r:$testRoot\$($gui.Name)" "/r:$testRoot\$core" "/r:$testRoot\$forms" tests\BoardSync.cs tests\WindowFrame.cs tests\Render.cs tests\ChipPerf.cs
    if ($LASTEXITCODE) {throw 'Failed to build board sync smoke test'}
    if($LiveMeter){
        if(Get-Service -Name LabGpuQueue -ErrorAction SilentlyContinue){throw 'Live read-only check requires no installed service.'}
        $oldWeb=$env:WEBVIEW2_USER_DATA_FOLDER
        try {
            $env:WEBVIEW2_USER_DATA_FOLDER=Join-Path $testRoot 'LiveProfile'
            & $boardTest $q --live-meter
            if($LASTEXITCODE){throw 'Live meter check failed'}
        }finally{$env:WEBVIEW2_USER_DATA_FOLDER=$oldWeb}
    }
    if($Screenshots){& $boardTest $q $Screenshots}else{& $boardTest $q}
    if($LASTEXITCODE) {throw 'Board sync smoke test failed'}
    & $python (Join-Path $PSScriptRoot 'Mcp.py') $q
    if($LASTEXITCODE) {throw 'MCP stdio integration failed'}
    if($McpSdkDirectory) {
        $null=Invoke-TestQueue resume
        & $python (Join-Path $PSScriptRoot 'McpSdk.py') $q $McpSdkDirectory
        if($LASTEXITCODE) {throw 'MCP SDK compatibility failed'}
        $null=Invoke-TestQueue pause
    }
    $m=Invoke-TestQueue submit --manual --name '从 Notebook 启动' --notify-ready --notify-finish
    $mid=$m.task.id
    Assert-QueueTest ($m.task.notify.ready -and $m.task.notify.success -and $m.task.notify.failure -and $m.task.notify.timeout -and !$m.task.notify.cancelled) 'CLI default email checklist matches the dashboard'
    Assert-QueueTest ($m.task.kind -eq 'manual' -and $m.task.position -eq 1 -and $m.task.status -eq 'queued') 'manual submission without a command'
    Assert-QueueTest ((Invoke-TestQueue move-last $mid).task.id -eq $mid) 'move-last preserves ID via CLI'
    Assert-QueueTest ((Invoke-TestQueue hold $mid).task.status -eq 'held') 'hold suspends only my waiting task'
    $dup=& $q --demo --json submit --name duplicate '--' $python -V | ConvertFrom-Json
    Assert-QueueTest ($dup.code -eq 'already_queued' -and $dup.task.id -eq $mid) 'held manual task still occupies the SID waiting quota'
    $null=Invoke-TestQueue unhold $mid
    $null=Invoke-TestQueue resume
    $turn=Invoke-TestQueue wait $mid --turn --timeout 10
    Assert-QueueTest ($turn.task.status -eq 'ready' -and $turn.task.readyUntil -and !$turn.task.pid) 'wait --turn reports a reserved manual slot'
    Assert-QueueTest ((Invoke-TestQueue start $mid).task.status -eq 'running') 'manual confirmation without a detected PID'
    Start-Sleep -Milliseconds 250
    $personal=Invoke-TestQueue usage
    Assert-QueueTest ($personal.usage.days.Count -gt 0 -and $personal.usage.days[-1].queueSeconds -gt 0 -and $personal.usage.days[-1].activeSeconds -eq 0) 'live queue seconds appear in the private report without invented GPU time'
    $year=[int]($personal.usage.today.ToString().Substring(0,4))
    $annual=Invoke-TestQueue usage --year $year
    Assert-QueueTest ($annual.usage.days[-1].queueSeconds -ge $personal.usage.days[-1].queueSeconds -and $annual.usage.timezone -eq 'Asia/Shanghai') 'per-year CLI report uses the fixed Shanghai calendar'
    $badClaim=& $q --demo --json claim --pid $PID --job $mid | ConvertFrom-Json
    Assert-QueueTest ($badClaim.code -eq 'not_candidate') 'CLI rejects an arbitrary process outside the GPU sample'
    $null=Invoke-TestQueue finish $mid
    $released=Invoke-TestQueue wait $mid --timeout 3
    Assert-QueueTest ($released.task.status -eq 'released' -and !$released.task.exitCode) 'release completes wait without forging an experiment exit code'
    $null=Invoke-TestQueue pause
    $a=Invoke-TestQueue submit --no-terminal --name '暂停再启动' --finish-events 'failed,timed_out' --cwd $PSScriptRoot --env 'GPUQ_HELLO=测试值' '--' $python $fixture echo 'before'
    $id=$a.task.id
    $original=Invoke-TestQueue command $id
    Assert-QueueTest ($original.revision -eq 0 -and $original.cwd -eq $PSScriptRoot -and $original.command[-1] -eq 'before' -and !$original.payload) 'CLI reads the original command without sharing the environment'
    $edited=Invoke-TestQueue edit $id --revision 0 '--' $python $fixture echo 'a b'
    Assert-QueueTest ($edited.revision -eq 1 -and $edited.task.id -eq $id -and $edited.task.position -eq $a.task.position -and !$edited.command) 'CLI changes only the queued command and preserves ID and position'
    $dup=& $q --demo submit --json --name duplicate '--' $python -V | ConvertFrom-Json
    Assert-QueueTest ($LASTEXITCODE -eq 3 -and $dup.code -eq 'already_queued' -and $dup.task.id -eq $id) 'IPC duplicate rejection includes existing ID'
    $wait=& $q --demo wait $id --timeout 1 --json | ConvertFrom-Json
    Assert-QueueTest ($LASTEXITCODE -eq 124 -and $wait.task.status -eq 'queued') 'wait timeout leaves original task intact'
    Stop-Process -Id $service.Id -Force
    $service.WaitForExit()
    $service=Start-TestQueue
    Assert-QueueTest ((Invoke-TestQueue get $id).task.status -eq 'queued') 'queued ciphertext survives a process restart'
    Assert-QueueTest ((Invoke-TestQueue usage).usage.days[-1].queueSeconds -ge $personal.usage.days[-1].queueSeconds) 'saved usage survives a scheduler restart'
    $null=Invoke-TestQueue resume
    $done=Invoke-TestQueue wait $id --timeout 15
    $out=(Invoke-TestQueue logs $id).log
    Assert-QueueTest ($done.task.showTerminal -eq $false -and $null -eq $done.task.terminalPid) 'no terminal process after queued command survives a restart'
    Assert-QueueTest ($done.task.status -eq 'succeeded' -and $out.Contains('a b / 测试值 / -1') -and $out.Contains('stderr-ok')) 'worker, Unicode, env, stdout, stderr and CPU-only mode'
    Assert-QueueTest ($out.Contains($PSScriptRoot)) 'working directory under submitting account'
    Assert-QueueTest ($done.task.notify.failure -and $done.task.notify.timeout -and !$done.task.notify.success -and !$done.task.finishDelivery -and !$done.task.readyDelivery) 'success does not trigger email when only failure and timeout are selected, including after restart'
    $fail=& $q --demo run --no-terminal --json --name '退出码' --finish-events 'failed' --timeout 12 '--' $python $fixture fail | ConvertFrom-Json
    Assert-QueueTest ($fail.task.showTerminal -eq $false -and $null -eq $fail.task.terminalPid) 'failed run creates no output window'
    Assert-QueueTest ($LASTEXITCODE -eq 7 -and $fail.task.status -eq 'failed' -and $fail.task.exitCode -eq 7) 'failed experiment exit code'
    Assert-QueueTest ((Invoke-TestQueue logs $fail.task.id).log.Contains('BACKGROUND_FAILURE_错误')) 'windowless failure preserves stderr in personal history'
    for ($i=0;$i -lt 20;$i++) {
        $receipt=(Invoke-TestQueue get $fail.task.id).task
        if ($receipt.finishDelivery -eq 'simulated') {break}
        Start-Sleep -Milliseconds 150
    }
    Assert-QueueTest ($receipt.finishDelivery -eq 'simulated' -and !$receipt.readyDelivery) 'a real failed CLI experiment triggers only the selected failure reminder'
    $tree=Invoke-TestQueue submit --name '子进程回收' '--' $python $fixture tree
    $id=$tree.task.id
    $child=0
    for ($i=0;$i -lt 24;$i++) {
        Start-Sleep -Milliseconds 250
        $r=& $q --demo logs $id --json | ConvertFrom-Json
        if ($r.ok -and $r.log -match 'child=(\d+)') {$child=[int]$Matches[1];break}
    }
    Assert-QueueTest ($child -gt 0 -and $null -ne (Get-Process -Id $child -ErrorAction SilentlyContinue)) 'spawned child observed'
    $second=Invoke-TestQueue submit --name '等待上一个实验' '--' $python $fixture echo 'b'
    Assert-QueueTest ($second.task.position -eq 1 -and (Invoke-TestQueue get $id).task.status -eq 'running') 'running task plus exactly one waiter'
    $null=Invoke-TestQueue cancel $id
    Start-Sleep -Milliseconds 500
    Assert-QueueTest ($null -eq (Get-Process -Id $child -ErrorAction SilentlyContinue)) 'job cancellation reaps descendant'
    Assert-QueueTest ((Invoke-TestQueue wait $second.task.id --timeout 8).task.status -eq 'succeeded') 'next task starts after release'
    $tree=Invoke-TestQueue submit --name '断电恢复' --finish-events 'failed' '--' $python $fixture tree
    $id=$tree.task.id
    $child=0
    for ($i=0;$i -lt 24;$i++) {
        Start-Sleep -Milliseconds 250
        $r=& $q --demo logs $id --json | ConvertFrom-Json
        if ($r.ok -and $r.log -match 'child=(\d+)') {$child=[int]$Matches[1];break}
    }
    if ($child -le 0) {throw 'no child found'}
    Stop-Process -Id $service.Id -Force
    $service.WaitForExit()
    $service=Start-TestQueue
    Assert-QueueTest ($null -eq (Get-Process -Id $child -ErrorAction SilentlyContinue)) 'scheduler loss reaps experiment tree'
    Assert-QueueTest ((Invoke-TestQueue get $id).task.status -eq 'interrupted') 'interrupted experiment not run twice'
    Assert-QueueTest ((Invoke-TestQueue get $id).task.finishDelivery -in 'pending','simulated') 'service interruption follows the failure reminder selection'
    $csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $probe=Join-Path $testRoot 'ConsoleProbe.exe'
    $sample=Join-Path $testRoot 'console.txt'
    & $csc /nologo /platform:x64 /codepage:65001 "/out:$probe" (Join-Path $PSScriptRoot 'ConsoleProbe.cs')
    if($LASTEXITCODE) {throw 'Failed to build console probe'}
    if($ShowTerminal) {
        Stop-Process -Id $service.Id -Force
        $service.WaitForExit()
        $env:GPUQ_TEST_SHOW_CONSOLE='1'
        $service=Start-TestQueue
    }
    $job=Invoke-TestQueue submit --name '终端实时输出自检 · 仅 CPU' '--' $python $fixture realtime
    $id=$job.task.id
    $turn=Invoke-TestQueue wait $id --turn --timeout 8
    Assert-QueueTest ($turn.task.showTerminal -eq $true -and $turn.task.terminalPid -gt 0) 'default command creates an output console'
    $reader=Get-Process -Id $turn.task.terminalPid
    $worker=Get-Process -Id $turn.task.pid
    $session=(Get-Process -Id $PID).SessionId
    Assert-QueueTest ($reader.Id -ne $worker.Id -and $worker.SessionId -eq $session -and $reader.SessionId -eq $session) 'terminal and worker run separately in the submitting Windows session'
    $screen=''
    for($i=0;$i -lt 10;$i++) {
        Start-Sleep -Milliseconds 200
        & $probe $reader.Id $sample
        if($LASTEXITCODE -eq 0) {$screen=[IO.File]::ReadAllText($sample)}
        if($screen.Contains('REALTIME_STDERR') -and $screen.Contains('REALTIME_STDOUT_中文')) {break}
    }
    if(!$screen.Contains('REALTIME_STDERR')) { Write-Host "Probe status $LASTEXITCODE. Captured $screen" }
    Assert-QueueTest ($screen.Contains('REALTIME_STDERR') -and $screen.Contains('REALTIME_STDOUT_中文') -and !$worker.HasExited -and $screen.Contains($id)) 'live console shows Unicode stdout and stderr before completion'
    Assert-QueueTest ($screen.Contains('title=实验室GPU排队 · 实验输出 · ')) 'live console uses the product name'
    if($ShowTerminal) {Assert-QueueTest ($screen.Contains('visible=True')) 'real output console is visible on this desktop'}
    if(!$reader.HasExited) {$reader.Kill();$reader.WaitForExit()}
    Assert-QueueTest (!$worker.HasExited -and (Invoke-TestQueue get $id).task.status -eq 'running') 'closing only the output terminal leaves the experiment running'
    $done=Invoke-TestQueue wait $id --timeout 12
    Assert-QueueTest ($done.task.status -eq 'succeeded' -and (Invoke-TestQueue logs $id).log.Contains('FINISHED_AFTER_CLOSE')) 'output logging and completion continue after terminal closes'
}
finally {
    [Console]::OutputEncoding=$old
    if ($service -and -not $service.HasExited) {Stop-Process -Id $service.Id -Force; $service.WaitForExit()}
    $env:GPUQ_TEST_ID = $priorTestId
    $env:GPUQ_TEST_SHOW_CONSOLE = $priorShow
    $env:GPUQ_CHIP_BENCH = $priorBench
    if (Test-Path -LiteralPath $testRoot) {
        $full = (Resolve-Path -LiteralPath $testRoot).Path
        $root = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA "LabGpuQueue"))
        if ([IO.Path]::GetDirectoryName($full) -eq $root -and [IO.Path]::GetFileName($full) -match "^test-[0-9a-f]{16}$" -and
            -not ((Get-Item -LiteralPath $full).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            for($n=0;$n -lt 30;$n++){
                try {Remove-Item -LiteralPath $full -Recurse -Force;break}
                catch {if ($n -eq 29){throw};Start-Sleep -Milliseconds 500}
            }
        }
    }
}
