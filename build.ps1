#requires -Version 5.1
[CmdletBinding()]
param([switch]$Tests,[switch]$Package,[switch]$InitializePublisher,[switch]$DesktopCompatible,
    [string]$ReleaseNotes)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) {throw 'Install .NET Framework 4.8 x64.'}
$cache=Join-Path $env:LOCALAPPDATA 'LabGpuQueue.Build'
$front=Join-Path $cache 'ui'
$null=New-Item -ItemType Directory -Force -Path 'dist',$front
# Keep package-manager output and compiler intermediates out of the source tree.
foreach ($name in 'src','tests','index.html','vite.config.mjs','tsconfig.json','package.json','pnpm-lock.yaml') {
    Copy-Item -LiteralPath (Join-Path 'ui' $name) -Destination $front -Force -Recurse
}
$pnpm=(Get-Command pnpm.cmd -CommandType Application).Source
& $pnpm --dir $front install --frozen-lockfile --ignore-scripts --prefer-offline
if ($LASTEXITCODE) {throw 'Frontend dependency restore failed.'}
& $pnpm --dir $front run build
if ($LASTEXITCODE) {throw 'React build failed.'}
if ($Tests) {
    & $pnpm --dir $front run test
    if ($LASTEXITCODE) {throw 'Frontend tests failed.'}
}
$version='1.0.4370.26'
$pkg=Join-Path $cache "webview2-$version.zip"
if (!(Test-Path -LiteralPath $pkg)) {
    [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg" -OutFile $pkg
}
if ((Get-FileHash -LiteralPath $pkg).Hash -ne '1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4') {throw 'WebView2 SDK checksum mismatch.'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive=[IO.Compression.ZipFile]::OpenRead($pkg)
$licenses=New-Object Text.StringBuilder
$files=@('lib/net462/Microsoft.Web.WebView2.Core.dll','lib/net462/Microsoft.Web.WebView2.WinForms.dll','runtimes/win-x64/native/WebView2Loader.dll')
try {
    foreach($name in $files) {
        $file=Join-Path "$PSScriptRoot\dist" ([IO.Path]::GetFileName($name))
        [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($name),$file,$true)
    }
    foreach($notice in 'LICENSE.txt','NOTICE.txt') {
        $reader=[IO.StreamReader]::new($archive.GetEntry($notice).Open())
        try {$null=$licenses.AppendLine("Microsoft.Web.WebView2 $notice").AppendLine($reader.ReadToEnd())}
        finally {$reader.Dispose()}
    }
} finally {$archive.Dispose()}
foreach($name in 'react','react-dom','lucide-react','react-dom\node_modules\scheduler') {
    $license=Join-Path "$front\node_modules\$name" 'LICENSE'
    if ($name -match 'scheduler' -and !(Test-Path -LiteralPath $license)) {
        $license=(Get-ChildItem -Path "$front\node_modules\.pnpm\scheduler@*\node_modules\scheduler\LICENSE" -File | Select-Object -First 1).FullName
    }
    $null=$licenses.AppendLine().AppendLine([IO.Path]::GetFileName($name)).AppendLine([IO.File]::ReadAllText($license))
}
$utf8=[Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText("$PSScriptRoot\dist\ThirdPartyNotices.txt",$licenses.ToString(),$utf8)
# Embed the same plain text in both clients and the signed manifest. Keep old releases
# available after cleanup without shipping old executables or reading the Git checkout.
$history=[IO.File]::ReadAllText("$PSScriptRoot\src\releases.json",$utf8) | ConvertFrom-Json
$current=[regex]::Match([IO.File]::ReadAllText("$PSScriptRoot\src\Version.cs"),'const string Value="([0-9.]+)"').Groups[1].Value
if (!$history.Count -or $history[0].version -ne $current) {
    if (!$ReleaseNotes) {throw 'Add the current release to src/releases.json or supply -ReleaseNotes.'}
    $today=[TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([datetime]::UtcNow,'China Standard Time').ToString('yyyy-MM-dd')
    $history=@([pscustomobject]@{version=$current;date=$today;notes=$ReleaseNotes})+$history
}
if ($PSBoundParameters.ContainsKey('ReleaseNotes')) {$history[0].notes=$ReleaseNotes}
$ReleaseNotes=$history[0].notes
$last=$null
foreach ($entry in $history) {
    $v=[version]$entry.version
    if ($v.ToString(3) -ne $entry.version -or ($last -and $v -ge $last) -or
        [string]::IsNullOrWhiteSpace($entry.notes) -or $entry.notes.Length -gt 1800) {throw "Invalid release entry $v"}
    $null=[datetime]::ParseExact($entry.date,'yyyy-MM-dd',[Globalization.CultureInfo]::InvariantCulture)
    $last=$v
}
$catalog=Join-Path $cache 'releases.json'
[IO.File]::WriteAllText($catalog,(ConvertTo-Json -InputObject @($history) -Depth 4 -Compress),$utf8)
$sources=@(Get-ChildItem -LiteralPath src -Filter '*.cs' | ForEach-Object {$_.FullName})
$flags=@('/nologo','/platform:x64','/codepage:65001','/optimize+','/win32icon:src\Queue.ico','/warn:4','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Security.dll','/r:System.ServiceProcess.dll')
$flags+=@('/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
function Build-QueueExecutable([string[]]$extra) {
    & $csc @flags "/resource:$catalog,queue.releases" @extra @sources
    if ($LASTEXITCODE) {throw "C# build failed ($LASTEXITCODE)"}
}
Build-QueueExecutable @('/target:exe','/out:dist\gpuq.exe')
$app='实验室GPU排队.exe'
$desktop=@('/target:winexe',"/out:dist\$app",'/define:DESKTOP','ui\Board.cs','ui\BoardUpdates.cs','ui\WindowFrame.cs','ui\Tray.cs','/r:dist\Microsoft.Web.WebView2.Core.dll','/r:dist\Microsoft.Web.WebView2.WinForms.dll')
foreach($asset in 'index.html','app.js','app.css') {$desktop+="/resource:$front\dist\$asset,queue.$asset"}
Build-QueueExecutable $desktop
& $csc @flags /target:exe /out:dist\QueueHost.exe bootstrap\Launcher.cs bootstrap\Supervisor.cs src\ReleaseStore.cs src\Version.cs
if ($LASTEXITCODE) {throw 'Service bootstrap build failed.'}
& $csc @flags /target:winexe /define:BOARD_ENTRY /out:dist\BoardLauncher.exe bootstrap\Launcher.cs src\ReleaseStore.cs src\Version.cs
if ($LASTEXITCODE) {throw 'Desktop launcher build failed.'}
$manifest=[ordered]@{}
foreach($name in @('gpuq.exe',$app,'Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll','ThirdPartyNotices.txt','QueueHost.exe','BoardLauncher.exe')) {
    $manifest[$name]=(Get-FileHash -LiteralPath (Join-Path 'dist' $name)).Hash
}
[IO.File]::WriteAllText("$PSScriptRoot\dist\sha256.json",($manifest | ConvertTo-Json),$utf8)
if ($Tests) {
    $unit=Join-Path $cache 'gpuq.exe'
    Build-QueueExecutable @('/target:exe','/main:LabQueue.Tests',"/out:$unit",'tests\Tests.cs','tests\PersonalQueues.cs','tests\PushTests.cs','tests\Mail.cs','tests\Updates.cs','bootstrap\Supervisor.cs','/define:UPDATE_TEST')
    $testSource=Join-Path $cache 'NextVersion.cs'
    $next=Join-Path $cache 'next.exe'
    $broken=Join-Path $cache 'broken.exe'
    $v=[Reflection.AssemblyName]::GetAssemblyName("$PSScriptRoot\dist\gpuq.exe").Version
    $nextV="$($v.Major).$($v.Minor).$($v.Build+1)"
    $badV="$($v.Major).$($v.Minor).$($v.Build+2)"
    $versionSource=[IO.File]::ReadAllText("$PSScriptRoot\src\Version.cs")
    $newSources=@($sources | Where-Object {[IO.Path]::GetFileName($_) -ne 'Version.cs'})
    [IO.File]::WriteAllText($testSource,$versionSource.Replace($v.ToString(3),$nextV),$utf8)
    & $csc @flags /target:exe "/out:$next" "/resource:$catalog,queue.releases" $testSource @newSources
    if ($LASTEXITCODE) {throw 'Next version fixture failed.'}
    [IO.File]::WriteAllText($testSource,$versionSource.Replace($v.ToString(3),$badV),$utf8)
    & $csc @flags /target:exe "/out:$broken" $testSource tests\BrokenRelease.cs
    if ($LASTEXITCODE) {throw 'Failure fixture failed.'}
    $previousConsole=$env:GPUQ_TEST_SHOW_CONSOLE
    try{
        $env:GPUQ_TEST_SHOW_CONSOLE='0'
        & $unit
        if ($LASTEXITCODE) {throw "Tests failed ($LASTEXITCODE)"}
    }finally{
        $env:GPUQ_TEST_SHOW_CONSOLE=$previousConsole
        foreach($file in $unit,$testSource,$next,$broken){
            if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file -Force}
        }
    }
}
if ($Package) {
    & "$PSScriptRoot\package.ps1" -InitializePublisher:$InitializePublisher -DesktopCompatible:$DesktopCompatible -ReleaseNotes $ReleaseNotes
}
Write-Host "Built Windows x64 CLI and desktop app in $PSScriptRoot\dist"
