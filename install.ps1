#requires -Version 5.1
[CmdletBinding()]
param([switch]$CheckOnly, [switch]$Uninstall, [switch]$Elevate, [switch]$KeepError)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$svc = 'LabGpuQueue'
$product = '实验室GPU排队'
$sourceRoot = $PSScriptRoot
$appName = "$product.exe"
$bin = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) $svc
$data = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) $svc
$desktop = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) "$product.lnk"
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) "$product.lnk"
$required=@('gpuq.exe',$appName,'Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll','ThirdPartyNotices.txt')
$launchers=@('QueueHost.exe','BoardLauncher.exe')
$versions=Join-Path $bin 'versions'
$pointer=Join-Path $bin 'current.json'
$cli = Join-Path $bin 'gpuq.exe'
$app = Join-Path $bin $appName
$serviceCommand = '"' + $cli + '" service'
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
$ps = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$sc = Join-Path ([Environment]::SystemDirectory) 'sc.exe'
trap {
    Write-Host "操作未完成。$($_.Exception.Message)" -ForegroundColor Red
    Write-Host "位置 $($_.InvocationInfo.ScriptName) 第 $($_.InvocationInfo.ScriptLineNumber) 行"
    if($KeepError -and [Environment]::UserInteractive -and ![Console]::IsInputRedirected){
        $null=Read-Host '请保留上面的错误信息，按回车键关闭此窗口'
    }
    exit 1
}
if (-not $admin -and -not $CheckOnly) {
    if (-not $Elevate) {throw '请以管理员身份运行，或双击 Install.cmd。'}
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '" -KeepError'
    if ($Uninstall) {$arguments += ' -Uninstall'}
    $proc = Start-Process -FilePath $ps -ArgumentList $arguments -Verb RunAs -Wait -PassThru
    if ($proc.ExitCode -eq 0 -and !$Uninstall) {
        $result=& $cli updates --json
        if($LASTEXITCODE -ne 0){throw "安装后当前账号的连接检查失败。$(($result | ConvertFrom-Json).message)"}
        Write-Host "当前 Windows 账号已连接共享调度服务。"
    }
    exit $proc.ExitCode
}
if (-not [Environment]::Is64BitProcess) {throw '请使用 64 位 Windows PowerShell。'}
if ($PSVersionTable.PSEdition -ne 'Desktop' -and -not $CheckOnly) {
    $params = @('-NoProfile','-ExecutionPolicy','Bypass','-File',$PSCommandPath)
    if ($Uninstall) {$params += '-Uninstall'}
    & $ps @params
    exit $LASTEXITCODE
}

function Test-QueueDirectory([string]$Path) {
    if (Test-Path -LiteralPath $Path) {
        $item = Get-Item -Force -LiteralPath $Path
        if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "拒绝链接或非目录路径 $Path"
        }
        $acl = Get-Acl -LiteralPath $Path
        $owner = $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
        if ($owner -notin @('S-1-5-18','S-1-5-32-544')) {throw "目录所有者不可信，请管理员核验 $Path"}
        foreach ($rule in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])) {
            if ($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -notin @('S-1-5-18','S-1-5-32-544') -and
               ($rule.FileSystemRights -band [Security.AccessControl.FileSystemRights]'Write, Delete, ChangePermissions, TakeOwnership')) {
                throw "现有目录可被其他用户修改，请管理员核验 $Path"
            }
        }
    }
}
function New-QueueDirectory([string]$Path, [bool]$Readable) {
    Test-QueueDirectory $Path
    $acl=New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true,$false)
    $system=[Security.Principal.SecurityIdentifier]'S-1-5-18'
    $admins=[Security.Principal.SecurityIdentifier]'S-1-5-32-544'
    $users=[Security.Principal.SecurityIdentifier]'S-1-5-11'
    $acl.SetOwner($admins)
    foreach ($principal in @($admins,$system)) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($principal,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
    }
    if ($Readable) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($users,'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow'))
    }
    if (-not (Test-Path -LiteralPath $Path)) {$null=[IO.Directory]::CreateDirectory($Path,$acl)}
    Test-QueueDirectory $Path
    Set-Acl -LiteralPath $Path -AclObject $acl
    foreach ($item in Get-ChildItem -LiteralPath $Path -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw "安装目录包含重解析点 $($item.FullName)"}
    }
}
function Get-QueueStatus {
    $text = & $cli status --json
    $code=$LASTEXITCODE
    if(!$text){throw "调度器没有返回状态，退出码 $code。"}
    $reply=$text | ConvertFrom-Json
    if ($code -ne 0 -or !$reply.ok) {throw "无法验证服务状态。$($reply.message)"}
    return $reply
}
function Test-QueueHasWork($State) {
    if ($State.PSObject.Properties['hasUnfinishedTasks'] -and $State.hasUnfinishedTasks) {return $true}
    return @($State.tasks | Where-Object { $_.status -in @('running','ready','paused','queued','held') }).Count -gt 0
}
function Wait-QueueConnection([string]$Expected,[int]$Seconds=12) {
    $deadline=[DateTime]::UtcNow.AddSeconds($Seconds)
    $reason='服务尚未就绪。'
    do {
        try{
            $state=Get-QueueStatus
            if($state.update.managed -and $state.update.service -eq $Expected -and
                $state.update.desktop -eq $Expected -and $state.update.phase -ne 'checking'){return}
            $reason="当前服务 v$($state.update.service)，更新状态 $($state.update.phase)。"
        }catch{$reason=$_.Exception.Message}
        Start-Sleep -Milliseconds 450
    }while([DateTime]::UtcNow -lt $deadline)
    throw "调度服务自检未通过。$reason 可查看 $data\service.log"
}
function New-QueueShortcut([string]$Path) {
    $shell=New-Object -ComObject WScript.Shell
    $link=$shell.CreateShortcut($Path)
    $link.TargetPath=$app
    $link.WorkingDirectory=$bin
    $link.Description=$product
    $link.Save()
    if(!(Test-Path -LiteralPath $Path -PathType Leaf) -or $shell.CreateShortcut($Path).TargetPath -ne $app){
        throw "未能创建公共快捷方式 $Path"
    }
}

function Install-QueuePayload {
    $versionDir=Join-Path $versions $version
    New-QueueDirectory $versionDir $true
    foreach($file in ($required+@('README.md','AGENT.md'))){
        $source=if($file.EndsWith('.md')){Join-Path $sourceRoot $file}else{Join-Path $sourceRoot "dist\$file"}
        $target=Join-Path $versionDir $file
        Copy-Item -LiteralPath $source -Destination $target -Force
        if((Get-FileHash -LiteralPath $target).Hash -ne $release.files.$file){throw "复制校验失败 $file"}
    }
    # Persist only the bytes that passed signature verification.
    [IO.File]::WriteAllBytes((Join-Path $versionDir 'release.json'),$releaseBytes)
    [IO.File]::WriteAllBytes((Join-Path $versionDir 'release.sig'),$releaseSignature)
}
function Test-QueueRepairIdle {
    # The v1.3.0 service rejects local pipe connections. Inspect only the protected
    # queue snapshot, and never stop the service when the state is unknown or busy.
    $queuePath=Join-Path $data 'queue.json'
    foreach($file in $queuePath,$plan,$pointer){
        if((Test-Path -LiteralPath $file) -and ((Get-Item -LiteralPath $file -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw "修复时拒绝链接 $file"
        }
    }
    $current=Get-Content -LiteralPath $pointer -Raw -Encoding UTF8 | ConvertFrom-Json
    if($current.service -ne '1.3.0' -or $current.desktop -ne '1.3.0' -or [version]$version -le [version]'1.3.0'){
        throw '版本记录已改变，请刷新后再试。'
    }
    if(Test-Path -LiteralPath $plan){
        $prior=Get-Content -LiteralPath $plan -Raw -Encoding UTF8 | ConvertFrom-Json
        if($prior.phase -notin 'cancelled','completed','failed','rolled_back'){
            throw '有未完成的更新计划，未执行修复。'
        }
    }
    $queue=Get-Content -LiteralPath $queuePath -Raw -Encoding UTF8 | ConvertFrom-Json
    if($queue.version -ne 1 -or $queue.jobs -isnot [array]){throw '无法确认队列状态，未执行修复。'}
    foreach($job in $queue.jobs){
        if($job.status -notin 'succeeded','failed','timed_out','cancelled','released','interrupted'){
            throw '队列仍有未结束任务或状态未知，未执行修复。'
        }
    }
}
function Write-QueueRepairPlan {
    # Let the fixed supervisor perform the normal signed upgrade, snapshot and rollback.
    $pending=[ordered]@{target=$version;notes=$release.notes;phase='waiting';desktopOnly=$false
        previous=@{service='1.3.0';desktop='1.3.0'}}
    $tmp=$plan+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    try{
        [IO.File]::WriteAllText($tmp,($pending | ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
        if(Test-Path -LiteralPath $plan){[IO.File]::Replace($tmp,$plan,[NullString]::Value)}
        else{[IO.File]::Move($tmp,$plan)}
    }finally{if(Test-Path -LiteralPath $tmp){Remove-Item -LiteralPath $tmp -Force}}
}
function Repair-QueueConnection {
    foreach($path in $bin,$versions,$data){Test-QueueDirectory $path}
    if((Get-FileHash -LiteralPath (Join-Path $bin 'publisher.xml')).Hash -ne $publisherHash){
        throw '修复包与已安装程序的发布公钥不同。'
    }
    if($existing.Status -notin 'Running','Stopped'){throw '服务状态正在变化，请稍后重新运行安装程序。'}
    Test-QueueRepairIdle
    Install-QueuePayload
    Test-QueueRepairIdle
    Write-Host '正在修复 v1.3.0 的本地连接权限。将短暂重启空闲的调度服务，保留队列、配置和用量。'
    $running=$existing.Status -eq 'Running'
    if($running){Stop-Service -Name $svc -ErrorAction Stop}
    try{
        Test-QueueRepairIdle
        Write-QueueRepairPlan
    }catch{
        if($running){Start-Service -Name $svc}
        throw
    }
    Start-Service -Name $svc
    Wait-QueueConnection $version 55
}

$existing = Get-Service -Name $svc -ErrorAction SilentlyContinue
if ($existing) {
    $image=(Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$svc" -Name ImagePath).ImagePath
    if ($image -ne $serviceCommand) {throw '同名 Windows 服务指向另一个程序，未作变更。'}
}
if ($Uninstall -and -not $CheckOnly) {
    if ($existing) {
        if ($existing.Status -eq 'Running') {
            $state=Get-QueueStatus
            if ($state.PSObject.Properties['update'] -and $state.update -and $state.update.phase -in 'scheduled','waiting','checking') {
                throw '存在更新计划，请先撤回或等待更新完成。'
            }
            if (Test-QueueHasWork $state) {
                throw '仍有未结束的实验，请先让各账号处理公共和个人队列中的任务，包括暂停和冻结的任务。'
            }
            $null=& $cli pause --json
            if ($LASTEXITCODE -ne 0) {throw '暂停派发失败。'}
            $confirmed=Get-QueueStatus
            if (Test-QueueHasWork $confirmed) {
                if (-not $state.paused) { $null=& $cli resume --json }
                throw '有新实验进入队列，未卸载。'
            }
            Stop-Service -Name $svc
        }
        & $sc delete $svc
        if ($LASTEXITCODE -ne 0) {throw '删除服务失败。'}
    }
    Test-QueueDirectory $bin
    $installedFiles=@(($required+@('current.json','publisher.xml')) | ForEach-Object {Join-Path $bin $_})
    if(Test-Path -LiteralPath $versions){
        Test-QueueDirectory $versions
        foreach($folder in Get-ChildItem -LiteralPath $versions -Directory -Force){
            if($folder.Name -notmatch '^\d{1,5}\.\d{1,5}\.\d{1,5}$' -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)){continue}
            foreach($name in ($required+@('README.md','AGENT.md','release.json','release.sig'))){
                $file=Join-Path $folder.FullName $name
                if(Test-Path -LiteralPath $file -PathType Leaf){Remove-Item -LiteralPath $file -Force}
            }
            if(!(Get-ChildItem -LiteralPath $folder.FullName -Force)){[IO.Directory]::Delete($folder.FullName)}
        }
        if(!(Get-ChildItem -LiteralPath $versions -Force)){[IO.Directory]::Delete($versions)}
    }
    foreach ($file in @($desktop,$shortcut,(Join-Path $bin 'AGENT.md'),(Join-Path $bin 'README.md'))+$installedFiles) {
        if (Test-Path -LiteralPath $file -PathType Leaf) {Remove-Item -LiteralPath $file -Force}
    }
    Write-Host "已卸载「$product」服务和快捷方式。保留历史、配置与个人日志。"
    exit 0
}
if ((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full').Release -lt 528040) {
    throw '需要 .NET Framework 4.8 或更新版本。'
}
$runtime=Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}' -Name pv -ErrorAction SilentlyContinue
if (!$runtime -or [version]$runtime.pv -lt [version]'110.0') {
    throw '桌面界面需要全机安装 Microsoft Edge WebView2 运行时。请由管理员安装或更新 Evergreen Runtime。'
}
Write-Host "WebView2 Runtime $($runtime.pv)"
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'dist\sha256.json') -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($file in ($required+$launchers)) {
    $source = Join-Path $PSScriptRoot "dist\$file"
    if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $manifest.$file) {
        throw "文件校验失败 $source"
    }
}
$releaseBytes=[IO.File]::ReadAllBytes("$PSScriptRoot\dist\release.json")
$releaseSignature=[IO.File]::ReadAllBytes("$PSScriptRoot\dist\release.sig")
$publisherBytes=[IO.File]::ReadAllBytes("$PSScriptRoot\dist\publisher.xml")
$hash=[Security.Cryptography.SHA256]::Create()
try{$publisherHash=[BitConverter]::ToString($hash.ComputeHash($publisherBytes)).Replace('-','')}
finally{$hash.Dispose()}
$rsa=[Security.Cryptography.RSACryptoServiceProvider]::new([Security.Cryptography.CspParameters]::new(24))
try{
    $rsa.PersistKeyInCsp=$false
    $rsa.FromXmlString([Text.Encoding]::UTF8.GetString($publisherBytes))
    if($rsa.KeySize -lt 2048 -or !$rsa.VerifyData($releaseBytes,'SHA256',$releaseSignature)){
        throw '发布签名无效。'
    }
}finally{$rsa.Dispose()}
$release=[Text.Encoding]::UTF8.GetString($releaseBytes) | ConvertFrom-Json
$version=[Reflection.AssemblyName]::GetAssemblyName("$PSScriptRoot\dist\gpuq.exe").Version.ToString(3)
if($release.product -ne $product -or $release.format -ne 1 -or $release.protocol -ne 1 -or $release.version -ne $version){throw '发布版本无效。'}
foreach($file in $required){if($manifest.$file -ne $release.files.$file){throw "发布清单不匹配 $file"}}
foreach($file in $launchers){
    $entry="dist/$file"
    if($manifest.$file -ne $release.setup.$entry){throw "启动器签名清单不匹配 $file"}
}
foreach($file in @('install.ps1','Install.cmd','Uninstall.cmd','Verify.ps1','Verify.cmd','Demo.cmd','MyUsage.cmd')){
    if((Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $file)).Hash -ne $release.setup.$file){throw "安装脚本校验失败 $file"}
}
foreach($file in @('README.md','AGENT.md')){
    if((Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $file)).Hash -ne $release.files.$file){throw "文档校验失败 $file"}
}
Write-Host "签名发布版本 v$version，发布公钥 SHA-256 $publisherHash"
$smi = Join-Path ([Environment]::SystemDirectory) 'nvidia-smi.exe'
if (-not (Test-Path -LiteralPath $smi)) {throw '未找到 System32\nvidia-smi.exe，请先安装 NVIDIA 驱动。'}
& $smi -L
if ($LASTEXITCODE -ne 0) {throw '无法读取 NVIDIA 显卡。'}
$plan=Join-Path $data 'update.json'
if ($CheckOnly) {
    Write-Host "「$product」安装包和环境检查通过。管理员权限 $admin，已有服务 $([bool]$existing)。未修改本机配置。"
    if($existing -and (Test-Path -LiteralPath $pointer)){
        $current=Get-Content -LiteralPath $pointer -Raw -Encoding UTF8 | ConvertFrom-Json
        Write-Host "已安装服务 v$($current.service)，状态 $($existing.Status)。"
        if($current.service -eq '1.3.0' -and [version]$version -gt [version]'1.3.0'){
            Write-Warning '检测到 v1.3.0，请运行本版 Install.cmd 修复本地连接权限并补齐公共快捷方式。'
        }
        $null=Get-QueueStatus
        Write-Host '已验证当前账号可以连接共享队列。'
    }
    exit 0
}
if ($existing) {
    if(!(Test-Path -LiteralPath $pointer)){
        throw '旧服务不支持在线升级。首次迁移请等待所有任务完成、退出看板和 MCP、关闭终端，再卸载旧版并安装本版。'
    }
    Test-QueueDirectory $bin
    $current=Get-Content -LiteralPath $pointer -Raw -Encoding UTF8 | ConvertFrom-Json
    if($current.service -eq '1.3.0' -and $current.desktop -eq '1.3.0' -and [version]$version -gt [version]'1.3.0'){
        Repair-QueueConnection
    }elseif($current.service -eq $version -and $current.desktop -eq $version){
        if($existing.Status -eq 'Stopped'){Start-Service -Name $svc}
        Wait-QueueConnection $version
    }else{throw '服务已安装。请以管理员身份打开看板，在「系统更新」选择新版 ZIP。'}
    New-QueueShortcut $desktop
    New-QueueShortcut $shortcut
    Write-Host "已验证 v$version 的共享服务，公共桌面和开始菜单快捷方式已就绪。"
    exit 0
}
New-QueueDirectory $bin $true
New-QueueDirectory $data $false
if(Test-Path -LiteralPath $plan){
    $oldPlan=Get-Content -LiteralPath $plan -Raw -Encoding UTF8 | ConvertFrom-Json
    if($oldPlan.phase -eq 'checking'){throw '存在未完成的回滚。请先检查受保护的数据备份。'}
    Remove-Item -LiteralPath $plan -Force
}
New-QueueDirectory $versions $true
Install-QueuePayload
foreach($file in $launchers){
    $target=if($file -eq 'QueueHost.exe'){$cli}else{$app}
    Copy-Item -LiteralPath "$PSScriptRoot\dist\$file" -Destination $target -Force
    if((Get-FileHash -LiteralPath $target).Hash -ne $manifest.$file){throw "启动器校验失败 $file"}
}
[IO.File]::WriteAllBytes((Join-Path $bin 'publisher.xml'),$publisherBytes)
[IO.File]::WriteAllText($pointer,(@{service=$version;desktop=$version} | ConvertTo-Json),[Text.UTF8Encoding]::new($false))
$cfg=Join-Path $data 'config.json'
if (-not (Test-Path -LiteralPath $cfg)) {
    [IO.File]::WriteAllText($cfg,(@{windowSeconds=60;thresholdPercent=10;gpuUuid='';maxMinutes=0;manualGraceMinutes=10;pauseMinutes=20;renewWindowMinutes=5} | ConvertTo-Json),
        [Text.UTF8Encoding]::new($false))
}
$null=New-Service -Name $svc -BinaryPathName $serviceCommand -DisplayName $product -StartupType Automatic -Description '按 Windows 账号调度单张 NVIDIA 显卡，实验使用提交者身份运行。'
try {
    & $sc failure $svc reset= 86400 actions= restart/5000/restart/15000/restart/60000
    if ($LASTEXITCODE -ne 0) {throw '设置服务故障恢复策略失败。'}
    Start-Service -Name $svc
    Wait-QueueConnection $version
}
catch {
    $item=Get-Service -Name $svc -ErrorAction SilentlyContinue
    if ($item -and $item.Status -eq 'Stopped') {& $sc delete $svc}
    throw
}
New-QueueShortcut $desktop
New-QueueShortcut $shortcut
Write-Host "安装完成。可从桌面或开始菜单打开「$product」。命令行位于 $cli"
