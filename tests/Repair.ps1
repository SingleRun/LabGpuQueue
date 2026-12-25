#requires -Version 5.1
[CmdletBinding()]
param([switch]$WithInstalled130)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$sourceRoot=Split-Path -Parent $PSScriptRoot
$installer=Join-Path $sourceRoot 'install.ps1'
$errors=$null
$tokens=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($installer,[ref]$tokens,[ref]$errors)
if($errors.Count){throw $errors[0]}
# Load just the data validation and staging functions, never the service or elevation code.
foreach($name in 'Test-QueueHasWork','Test-QueueRepairIdle','Write-QueueRepairPlan','Install-QueuePayload','New-QueueShortcut'){
    $item=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$true)
    . ([scriptblock]::Create($item.Extent.Text))
}
if(!(Test-QueueHasWork ([pscustomobject]@{hasUnfinishedTasks=$true;tasks=@()})) -or
   !(Test-QueueHasWork ([pscustomobject]@{tasks=@([pscustomobject]@{status='paused'})})) -or
   (Test-QueueHasWork ([pscustomobject]@{hasUnfinishedTasks=$false;tasks=@()}))){
    throw 'Uninstall must protect private and reserved experiments.'
}
Write-Host 'PASS  uninstall protects private queues and legacy paused reservations without listing them'
function New-QueueDirectory([string]$Path,[bool]$Readable) {
    if($Path -ne (Join-Path $versions $version) -or !$Readable){throw 'Unexpected stage path'}
    $null=[IO.Directory]::CreateDirectory($Path)
}
function Assert-RepairRefused([string]$reason) {
    $denied=$false
    try{Test-QueueRepairIdle}catch{$denied=$true}
    if(!$denied){throw "Unsafe repair allowed for $reason"}
    Write-Host "PASS  repair refuses $reason"
}
$prior=$env:GPUQ_TEST_ID
$env:GPUQ_TEST_ID=[Guid]::NewGuid().ToString('N').Substring(0,16)
$base=[IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'LabGpuQueue'))
$root=Join-Path $base ('test-'+$env:GPUQ_TEST_ID)
$bin=Join-Path $root 'app'
$app=Join-Path $bin '实验室GPU排队.exe'
$product='实验室GPU排队'
$versions=Join-Path $bin 'versions'
$pointer=Join-Path $bin 'current.json'
$data=Join-Path $root 'preview'
$queuePath=Join-Path $data 'queue.json'
$plan=Join-Path $data 'update.json'
$releaseBytes=[IO.File]::ReadAllBytes("$sourceRoot\dist\release.json")
$releaseSignature=[IO.File]::ReadAllBytes("$sourceRoot\dist\release.sig")
$release=[Text.Encoding]::UTF8.GetString($releaseBytes) | ConvertFrom-Json
$version=$release.version
$required=@($release.files.PSObject.Properties.Name | Where-Object {!$_.EndsWith('.md')})
$utf8=[Text.UTF8Encoding]::new($false)
if(Test-Path -LiteralPath $root){throw 'Test directory already exists'}
$null=New-Item -ItemType Directory -Path $root
try{
    $null=[IO.Directory]::CreateDirectory($versions)
    $null=[IO.Directory]::CreateDirectory($data)
    [IO.File]::WriteAllText($pointer,'{"service":"1.3.0","desktop":"1.3.0"}',$utf8)
    Assert-RepairRefused 'missing queue'
    foreach($status in 'ready','running','queued','held','unknown'){
        [IO.File]::WriteAllText($queuePath,('{"version":1,"jobs":[{"status":"'+$status+'"}]}'),$utf8)
        Assert-RepairRefused $status
    }
    [IO.File]::WriteAllText($queuePath,'{"version":1,"jobs":null}',$utf8)
    Assert-RepairRefused 'invalid job list'
    [IO.File]::WriteAllText($queuePath,'{"version":1,"jobs":[],"paused":true}',$utf8)
    Test-QueueRepairIdle
    foreach($phase in 'scheduled','waiting','checking'){
        [IO.File]::WriteAllText($plan,('{"phase":"'+$phase+'"}'),$utf8)
        Assert-RepairRefused "existing $phase plan"
    }
    [IO.File]::WriteAllText($plan,'{"phase":"rolled_back"}',$utf8)
    Test-QueueRepairIdle
    Install-QueuePayload
    Write-QueueRepairPlan
    $result=Get-Content -LiteralPath $plan -Raw -Encoding UTF8 | ConvertFrom-Json
    if($result.previous.service -ne '1.3.0' -or $result.phase -ne 'waiting' -or $result.target -ne $version){throw 'Wrong plan'}
    Write-Host 'PASS  stage verified payload and create a full repair plan for an empty queue'
    Copy-Item -LiteralPath "$sourceRoot\dist\BoardLauncher.exe" -Destination $app
    New-QueueShortcut (Join-Path $root 'test.lnk')
    Write-Host 'PASS  Windows shell shortcut target round trip in private fixture'
    if($WithInstalled130){
        $old=Join-Path $env:ProgramFiles 'LabGpuQueue'
        if((Get-FileHash -LiteralPath "$sourceRoot\dist\publisher.xml").Hash -ne (Get-FileHash -LiteralPath "$old\publisher.xml").Hash){throw 'Expected same publisher'}
        Copy-Item -LiteralPath "$old\publisher.xml","$old\gpuq.exe" -Destination $bin
        Copy-Item -LiteralPath "$old\versions\1.3.0" -Recurse -Destination $versions
        $probe=Join-Path $root 'RepairTest.exe'
        & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 /define:UPDATE_TEST "/out:$probe" /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.ServiceProcess.dll "$sourceRoot\bootstrap\Supervisor.cs" "$sourceRoot\src\ReleaseStore.cs" "$sourceRoot\src\Version.cs" "$PSScriptRoot\Repair.cs"
        if($LASTEXITCODE){throw 'Repair test compilation failed'}
        & $probe
        if($LASTEXITCODE){throw 'Demo supervisor repair failed'}
        $state=Get-Content -LiteralPath $queuePath -Raw -Encoding UTF8 | ConvertFrom-Json
        if(!$state.paused -or @($state.jobs).Count){throw 'Unexpected changes to saved queue'}
        Write-Host 'PASS  previous pause preserved, no jobs created'
    }
}finally{
    $env:GPUQ_TEST_ID=$prior
    $folder=Get-Item -LiteralPath $root -Force
    if($folder.Parent.FullName -eq $base -and $folder.Name -match '^test-[a-f0-9]{16}$' -and
        !($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        Remove-Item -LiteralPath $folder.FullName -Recurse -Force
    }
}
