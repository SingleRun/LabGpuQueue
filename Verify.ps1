# Run from an ordinary, signed-in user's session after installing the service.
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$q = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'LabGpuQueue\gpuq.exe'
if (-not (Test-Path -LiteralPath $q)) {throw '尚未安装「实验室GPU排队」服务。'}
$me = [Security.Principal.WindowsIdentity]::GetCurrent()
$who = Join-Path ([Environment]::SystemDirectory) 'whoami.exe'
$before = & $q status --json | ConvertFrom-Json
if (-not $before.ok) {throw $before.message}
if ($before.block) {throw "当前无法派发，请稍后重试。$($before.block)"}
if ($before.personalQueue.paused) {throw '个人队列已暂停补位，本次自检未提交实验。'}
if (@($before.tasks | Where-Object {$_.status -in @('queued','held','ready','running','paused')}).Count) {
    throw '队列中已有任务，本次自检未提交实验。'
}
$submitted = & $q submit --name '安装自检 · 仅 CPU' --cwd ([IO.Path]::GetTempPath()) --minutes 1 --json '--' $who /user /fo csv /nh | ConvertFrom-Json
if (-not $submitted.ok) {throw $submitted.message}
$id = $submitted.task.id
try {
    $done = & $q wait $id --timeout 40 --json | ConvertFrom-Json
    if (-not $done.ok) {throw $done.message}
    $tail = & $q logs $id --json | ConvertFrom-Json
    if ($done.task.status -ne 'succeeded') {throw "启动自检失败。$($done.task.reason) $($tail.log)"}
    if (-not $tail.ok -or -not $tail.log.Contains('"' + $me.User.Value + '"')) {
        throw '执行进程的 Windows SID 与提交者不一致，请暂停派发并检查配置。'
    }
    $personal=& $q usage --json | ConvertFrom-Json
    if (!$personal.ok -or $personal.user -ne $before.user -or !$personal.usage.today -or $personal.usage.warning) {
        throw "未通过个人用量检查。$($personal.message) $($personal.usage.warning)"
    }
    if (!$done.task.terminalPid) {throw '未收到输出终端的进程编号。'}
    $viewer=Get-Process -Id $done.task.terminalPid -ErrorAction SilentlyContinue
    if (!$viewer -or $viewer.ProcessName -ne 'gpuq' -or $viewer.SessionId -ne (Get-Process -Id $PID).SessionId) {
        throw '未检测到当前登录会话中的输出终端。如果已提前关闭窗口，请重试。'
    }
    Write-Host "自检通过。账号 $($me.Name) 的任务使用本人身份运行，个人用量可查询，输出终端位于当前会话。请核对窗口中的账号和任务编号 $id。" 
}
finally {
    $last=& $q get $id --json | ConvertFrom-Json
    if ($last.ok -and $last.task.mine -and $last.task.status -in @('queued','held','ready','running','paused')) {
        $null=& $q cancel $id --json
    }
}
