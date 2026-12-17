#requires -Version 5.1
[CmdletBinding()]
param([switch]$InitializePublisher,[switch]$DesktopCompatible,[Parameter(Mandatory)][string]$ReleaseNotes)
$ErrorActionPreference='Stop'
$dist=Join-Path $PSScriptRoot 'dist'
$utf8=[Text.UTF8Encoding]::new($false)
if ($ReleaseNotes.Length -gt 1800) {throw '更新说明最多 1800 字。'}
$version=[Reflection.AssemblyName]::GetAssemblyName((Join-Path $dist 'gpuq.exe')).Version.ToString(3)
$files=[ordered]@{}
foreach($file in @('gpuq.exe','实验室GPU排队.exe','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll','ThirdPartyNotices.txt','README.md','AGENT.md')){
    $dir=if($file.EndsWith('.md')){$PSScriptRoot}else{$dist}
    $files[$file]=(Get-FileHash -LiteralPath (Join-Path $dir $file) -Algorithm SHA256).Hash
}
$setup=[ordered]@{}
foreach($entry in @('dist/BoardLauncher.exe','dist/QueueHost.exe','install.ps1','Install.cmd','Uninstall.cmd','Verify.ps1','Verify.cmd','Demo.cmd','MyUsage.cmd')){
    $setup[$entry]=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $entry) -Algorithm SHA256).Hash
}
$payload=[ordered]@{format=1;product='实验室GPU排队';version=$version;protocol=1;desktopCompatible=[bool]$DesktopCompatible;notes=$ReleaseNotes;files=$files;setup=$setup}
$json=$utf8.GetBytes(($payload | ConvertTo-Json -Depth 4))
# A dedicated non-exportable signing key in the current Windows profile. No system trust changes.
$cp=[Security.Cryptography.CspParameters]::new(24)
$cp.KeyContainerName='LabGpuQueue.Release.v1'
$cp.Flags=[Security.Cryptography.CspProviderFlags]::UseNonExportableKey
if(!$InitializePublisher){$cp.Flags=[Security.Cryptography.CspProviderFlags]::UseExistingKey}
try{$rsa=[Security.Cryptography.RSACryptoServiceProvider]::new(3072,$cp)}
catch{throw '找不到发布密钥。首次建立发布身份时，使用 -InitializePublisher。升级已有安装须使用原发布账户和密钥。'}
try{
    $rsa.PersistKeyInCsp=$true
    $public=$rsa.ToXmlString($false)
    $sig=$rsa.SignData($json,'SHA256')
    if(!$rsa.VerifyData($json,'SHA256',$sig)){throw '发布签名自检失败。'}
    [IO.File]::WriteAllText("$dist\publisher.xml",$public,$utf8)
    [IO.File]::WriteAllBytes("$dist\release.json",$json)
    [IO.File]::WriteAllBytes("$dist\release.sig",$sig)
}finally{$rsa.Dispose()}
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$zip=Join-Path $PSScriptRoot '实验室GPU排队-Windows-x64.zip'
$temp=$zip+'.tmp'
if(Test-Path -LiteralPath $temp){throw "请先检查上次打包的临时文件 $temp"}
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$check=Join-Path ([IO.Path]::GetTempPath()) ('gpuq-check-'+[guid]::NewGuid().ToString('N')+'.exe')
try{
    $archive=[IO.Compression.ZipFile]::Open($temp,[IO.Compression.ZipArchiveMode]::Create)
    try{
        $items=@($setup.Keys)
        $items+=@($files.Keys | ForEach-Object {if($_.EndsWith('.md')){$_}else{"dist/$_"}})
        $items+=@('dist/sha256.json','dist/release.json','dist/release.sig','dist/publisher.xml')
        foreach($name in $items){
            $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $PSScriptRoot $name),$name)
        }
    }finally{$archive.Dispose()}
    & $compiler /nologo /platform:x64 /codepage:65001 "/out:$check" /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "$PSScriptRoot\src\Version.cs" "$PSScriptRoot\src\ReleaseStore.cs" "$PSScriptRoot\tests\CheckPackage.cs"
    if($LASTEXITCODE){throw '无法构建发布包检查程序。'}
    & $check $PSScriptRoot $temp
    if($LASTEXITCODE){throw '更新包检查失败，已保留原 ZIP。'}
    if(Test-Path -LiteralPath $zip){[IO.File]::Replace($temp,$zip,[NullString]::Value)}else{[IO.File]::Move($temp,$zip)}
}finally{
    if(Test-Path -LiteralPath $check){Remove-Item -LiteralPath $check -Force}
    if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp -Force}
}
Write-Host "已生成签名发布包 v$version  SHA-256 $((Get-FileHash -LiteralPath $zip).Hash)"
