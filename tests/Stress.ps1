[CmdletBinding()]
param([ValidateRange(1,100)][int]$Rounds=5,[ValidateRange(1,200)][int]$PerRound=20,[ValidateRange(3,7200)][int]$IdleSeconds=60)
$ErrorActionPreference='Stop'
$dist=Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
$oldId=$env:GPUQ_TEST_ID
$oldWeb=$env:WEBVIEW2_USER_DATA_FOLDER
$root=Join-Path $env:LOCALAPPDATA 'LabGpuQueue'
$env:GPUQ_TEST_ID=[guid]::NewGuid().ToString('N').Substring(0,16)
$dir=Join-Path $root ('test-'+$env:GPUQ_TEST_ID)
$env:WEBVIEW2_USER_DATA_FOLDER=Join-Path $dir 'profile'
$null=New-Item -ItemType Directory -Path $dir
try {
    $core='Microsoft.Web.WebView2.Core.dll'
    $forms='Microsoft.Web.WebView2.WinForms.dll'
    $app='实验室GPU排队.exe'
    foreach($file in $core,$forms,'WebView2Loader.dll',$app,'gpuq.exe') {
        Copy-Item -LiteralPath (Join-Path $dist $file) -Destination $dir
    }
    $test=Join-Path $dir 'Stress.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 "/out:$test" /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/r:$dir\$app" "/r:$dir\$core" "/r:$dir\$forms" (Join-Path $PSScriptRoot 'Stress.cs')
    if($LASTEXITCODE){throw 'Compilation failed.'}
    & $test $Rounds $PerRound $IdleSeconds
    if($LASTEXITCODE){throw "Stress probe failed ($LASTEXITCODE)"}
} finally {
    $env:GPUQ_TEST_ID=$oldId
    $env:WEBVIEW2_USER_DATA_FOLDER=$oldWeb
    $full=(Resolve-Path -LiteralPath $dir).Path
    if([IO.Path]::GetDirectoryName($full) -eq $root -and [IO.Path]::GetFileName($full) -match '^test-[0-9a-f]{16}$' -and
       !((Get-Item -LiteralPath $full).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        for($i=0;$i -lt 10;$i++){
            try {Remove-Item -LiteralPath $full -Recurse -Force;break}
            catch {if($i -eq 9){throw}; Start-Sleep -Milliseconds 500}
        }
    }
}
