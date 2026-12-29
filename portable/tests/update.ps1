#requires -Version 7.2
param([Parameter(Mandatory)][string]$Source,[Parameter(Mandatory)][string]$Scratch,[string]$Zip)
$ErrorActionPreference='Stop'
$app=(Resolve-Path -LiteralPath $Source).Path
if(!(Test-Path "$app\core\portable\Updater.exe") -or (Test-Path "$app\config") -or (Test-Path "$app\data")){throw 'Use a pristine distribution'}
$dest=Join-Path (Resolve-Path -LiteralPath $Scratch).Path ('u'+[guid]::NewGuid().ToString('N').Substring(0,6))
if($dest.StartsWith($app+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Keep QA separate'}
$null=New-Item -ItemType Directory -Path $dest
$null=New-Item -ItemType File -Path "$dest\.test-only"
$env:TMP=$env:TEMP=$dest
$test="$dest\UpdateFixture.exe"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /codepage:65001 /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "/out:$test" "$PSScriptRoot\..\UpdateArchive.cs" "$PSScriptRoot\ArchiveTests.cs" "$PSScriptRoot\UpdateFixture.cs"
if($LASTEXITCODE){throw 'Update test compile failed'}
Write-Output $dest
if($Zip){ & $test $dest $app (Resolve-Path -LiteralPath $Zip).Path }else{ & $test $dest $app }
if($LASTEXITCODE){throw 'Update tests failed'}
