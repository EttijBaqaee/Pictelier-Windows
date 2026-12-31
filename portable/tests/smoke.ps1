#requires -Version 7.2
param([Parameter(Mandatory)][string]$Source,[Parameter(Mandatory)][string]$Scratch,[Parameter(Mandatory)][string]$Sdk,[Parameter(Mandatory)][string]$Packages)
$ErrorActionPreference='Stop'
$root=(Resolve-Path $Source).Path
if((Test-Path "$root\config") -or (Test-Path "$root\data") -or !(Test-Path "$root\core\portable\Device.exe")){throw 'Only a pristine distribution is allowed'}
$dest=Join-Path (Resolve-Path $Scratch).Path ('smoke-'+[guid]::NewGuid().ToString('N').Substring(0,8))
$sd="$dest\src\portable\native"; $target="$dest\绘坊 QA"; $core="$target\core"
Write-Output $dest
$null=New-Item -Type Directory -Path $sd,"$dest\src\public","$core\desktop"
. "$PSScriptRoot\..\dotnet-env.ps1" -Sdk $Sdk -Packages $Packages
Get-ChildItem -LiteralPath "$PSScriptRoot\..\native" -File |Where-Object { $_.Name -notin 'App.xaml.cs','Tray.cs' }|Copy-Item -Destination $sd
Copy-Item -LiteralPath "$PSScriptRoot\NativeSmoke.cs" -Destination "$sd\App.xaml.cs"
Copy-Item -LiteralPath "$PSScriptRoot\WindowsFeedTests.cs" -Destination $sd
Copy-Item -LiteralPath "$PSScriptRoot\GalleryBench.cs" -Destination $sd
Copy-Item -LiteralPath "$PSScriptRoot\gallery-samples.cjs" -Destination $target
Copy-Item -LiteralPath "$PSScriptRoot\..\windows-version.txt" -Destination "$dest\src\portable"
Copy-Item -LiteralPath "$PSScriptRoot\..\..\public\favicon.ico","$PSScriptRoot\..\..\public\pwa-icon-192.png" -Destination "$dest\src\public"
& $dotnet restore "$sd\Pictelier.csproj" -r win-x64 -p:Platform=x64 --locked-mode --source $env:NUGET_PACKAGES --disable-build-servers
if($LASTEXITCODE){throw 'QA restore failed'}
& $dotnet publish "$sd\Pictelier.csproj" -c Release -p:Platform=x64 -r win-x64 --self-contained --no-restore --disable-build-servers -p:UseSharedCompilation=false -o "$dest\qa-desktop" -m:1 --nologo
if($LASTEXITCODE){throw 'QA build failed'}
foreach($resource in 'App.xbf','Pictelier.pri','Pictelier.exe','Pictelier.deps.json','Pictelier.runtimeconfig.json','Microsoft.ui.xaml.dll','coreclr.dll'){
    if((Get-FileHash -LiteralPath "$root\core\desktop\$resource").Hash -ne (Get-FileHash -LiteralPath "$dest\qa-desktop\$resource").Hash){throw "QA and release resources differ: $resource"}
}
# Copy the actual distribution's runtime, never its GUI entry assembly.
Get-ChildItem -LiteralPath "$root\core\desktop" -Force |Where-Object { $_.Name -notin 'Pictelier.dll','Pictelier.pdb' }|Copy-Item -Destination "$core\desktop" -Recurse
Copy-Item -LiteralPath "$dest\qa-desktop\Pictelier.dll","$dest\qa-desktop\Pictelier.pdb" -Destination "$core\desktop"
if((Get-FileHash -LiteralPath "$core\desktop\Pictelier.dll").Hash -eq (Get-FileHash -LiteralPath "$root\core\desktop\Pictelier.dll").Hash){throw 'QA entrypoint required'}
Write-Output 'PASS release runtime and XAML resources; hidden QA entrypoint only'
foreach($item in 'node.exe','ffmpeg.exe','portable','server','dist'){Copy-Item -LiteralPath "$root\core\$item" -Destination $core -Recurse}
$null=New-Item -ItemType File -Path "$target\.test-only"
$info=[Diagnostics.ProcessStartInfo]::new("$core\desktop\Pictelier.exe")
$info.WorkingDirectory="$core\desktop";$info.UseShellExecute=$false;$info.CreateNoWindow=$true
$info.Environment['DOTNET_DISABLE_GUI_ERRORS']='1';$info.Environment['PATH']="$env:WINDIR\System32;$env:WINDIR"
$info.Environment['TEMP']=$target;$info.Environment['TMP']=$target
foreach($key in 'DOTNET_ROOT','DOTNET_ROOT_X64','DOTNET_STARTUP_HOOKS','DOTNET_ADDITIONAL_DEPS','DOTNET_SHARED_STORE'){$null=$info.Environment.Remove($key)}
$proc=[Diagnostics.Process]::Start($info)
if(!$proc.WaitForExit(120000)){ $proc.Kill($true);throw 'Smoke test timeout' }
if($proc.ExitCode){throw "Smoke test error $($proc.ExitCode)"}
if(!(Test-Path -LiteralPath "$target\smoke.txt")){throw 'No QA result'}
$log=[IO.File]::ReadAllLines("$target\smoke.txt")
foreach($sample in 'login zh','backup zh','announcements zh','home zh','backup en','announcements en','home en','detail zh'){
    if($log -notcontains "PASS centered viewport $sample"){throw "Missing viewport check: $sample"}
}
Write-Output 'PASS centered WinUI pages and cards at 1304 -> 560 -> 1920 -> 1304 DIP'
if(!(Test-Path -LiteralPath "$target\.relaunch") -or (Test-Path -LiteralPath "$target\config\desktop-session.bin")){throw 'Expected memory-only sign-in'}
& "$core\node.exe" -e 'const root=process.argv[1];const DB=require(root+"/core/server/node_modules/better-sqlite3");const db=new DB(root+"/data/app.db",{readonly:true,fileMustExist:true});const rows=db.prepare("SELECT status FROM tasks").all();db.close();if(rows.length!==3||rows.some(x=>x.status!=="succeeded"))throw Error("Exit cut off an active task");' $target
if($LASTEXITCODE){throw 'Waiting for tasks before shutdown failed'}
Write-Output 'PASS all three synthetic tasks persisted successfully before process exit'
$info.ArgumentList.Add('--relaunch-check')
$again=[Diagnostics.Process]::Start($info)
if(!$again.WaitForExit(45000)){ $again.Kill($true);throw 'New process timeout' }
if($again.ExitCode -or [IO.File]::ReadAllLines("$target\smoke.txt")[-1] -ne 'PASS clean shutdown'){throw 'Relaunch login check failed'}
Write-Output 'Hidden WinUI runner exited cleanly. Verify the final PASS entry in smoke.txt.'
