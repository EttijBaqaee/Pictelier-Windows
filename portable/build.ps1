#requires -Version 7.2
param([Parameter(Mandatory)][string]$Runtime,[Parameter(Mandatory)][string]$Media,
      [Parameter(Mandatory)][string]$Destination,[Parameter(Mandatory)][string]$Sdk,
      [Parameter(Mandatory)][string]$Packages,[string]$Cache,[switch]$Offline)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\dotnet-env.ps1" -Sdk $Sdk -Packages $Packages
$src = Split-Path -Parent $PSScriptRoot
$tag=[IO.File]::ReadAllText("$PSScriptRoot\windows-version.txt").Trim()
$version=([IO.File]::ReadAllText("$src\package.json") | ConvertFrom-Json).version
if($tag -cnotmatch '^v(\d+\.\d+\.\d+\.\d+)-win\.[1-9][0-9]{0,8}$' -or $Matches[1] -cne $version){throw 'Check the Windows build tag and core version'}
$rt = (Resolve-Path -LiteralPath $Runtime).Path
$ff = (Resolve-Path -LiteralPath $Media).Path
$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if ((Test-Path -LiteralPath $out) -or !$IsWindows -or $out.StartsWith("$src\",[StringComparison]::OrdinalIgnoreCase)) {throw 'Use Windows and a NEW output directory outside the source tree'}
if ((Get-FileHash -LiteralPath "$ff\ffmpeg.exe").Hash -ne 'e345b39b4310a8934e11e335e67743a887c2cc26a3530878a45af570ac11b013') {throw 'Wrong FFmpeg build'}
if (!(Test-Path -LiteralPath "$ff\licenses\ffmpeg\LICENSE.txt")) {throw 'FFmpeg notices required'}
if ($Cache) {$env:npm_config_cache=(Resolve-Path -LiteralPath $Cache).Path}
$env:PATH="$rt;$env:PATH"
$env:VITE_DEFAULT_API_URL='__VITE_DEFAULT_API_URL_PLACEHOLDER__'
$env:npm_config_update_notifier='false'
if ($Offline) {$env:npm_config_offline='true'}
$node="$rt\node.exe"; $npm="$rt\npm.cmd"
$compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if ((& $node -p 'process.version+process.arch') -ne 'v26.15.1x64') {throw 'Need the official x64 Node 26.15.1 distribution'}
function Check([string]$step) {if ($LASTEXITCODE -ne 0) {throw "Failed: $step ($LASTEXITCODE)"}}
Push-Location $src
try {
    foreach ($item in @('manager.mjs','config.mjs','recovery.mjs')) {& $node --check "portable\$item"; Check $item}
    & $npm run build:server; Check 'server'
    & $npm run build:web | Where-Object {$_ -notmatch 'woff2'}; Check 'web'
    $core="$out\core"; $server="$core\server"; $app="$core\portable"
    $null=New-Item -ItemType Directory -Path $server,$app,"$out\licenses\Node"
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /win32icon:public\favicon.ico /win32manifest:portable\app.manifest "/out:$out\Pictelier.exe" portable\Entry.cs; Check 'Windows host'
    Copy-Item -LiteralPath "$out\Pictelier.exe" -Destination "$out\Settings.exe"
    & $compiler /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 /r:System.Security.dll "/out:$app\Device.exe" portable\Device.cs; Check 'Device'
    & $compiler /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /win32manifest:portable\app.manifest "/out:$app\Updater.exe" portable\Updater.cs portable\UpdateArchive.cs; Check 'Windows updater'
    Copy-Item -LiteralPath 'portable\config.mjs','portable\manager.mjs','portable\recovery.mjs','portable\windows-version.txt' -Destination $app
    Copy-Item -LiteralPath 'dist',$node,"$ff\ffmpeg.exe" -Destination $core -Recurse
    Copy-Item -LiteralPath 'server\dist','server\package.json','server\package-lock.json' -Destination $server -Recurse
    Copy-Item -LiteralPath 'LICENSE','NOTICE' -Destination $out
    Copy-Item -LiteralPath "$rt\LICENSE" -Destination "$out\licenses\Node\LICENSE.txt"
    Copy-Item -LiteralPath "$ff\licenses\ffmpeg" -Destination "$out\licenses" -Recurse
    & $npm --prefix $server ci --omit=dev --ignore-scripts --no-audit --no-fund; Check 'locked production modules'
    $modules=(Resolve-Path -LiteralPath "$server\node_modules").Path
    if ($modules -ne "$out\core\server\node_modules") {throw 'Unexpected modules path'}
    & $node deploy\prune-runtime-deps.mjs $modules; Check 'runtime pruning'
    $project='portable\native\Pictelier.csproj'
    $feed=if($Offline){$env:NUGET_PACKAGES}else{'https://api.nuget.org/v3/index.json'}
    & $dotnet restore $project -r win-x64 -p:Platform=x64 --locked-mode --source $feed --disable-build-servers;Check 'NuGet'
    & $dotnet publish $project -r win-x64 -p:Platform=x64 -c Release --no-restore --self-contained -p:UseSharedCompilation=false --disable-build-servers -p:DebugType=None -p:DebugSymbols=false -o "$core\desktop" -m:1;Check 'WinUI 3'
    if (!(Test-Path -LiteralPath "$core\desktop\Microsoft.UI.Xaml.dll") -or !(Test-Path -LiteralPath "$core\desktop\Pictelier.exe")) {throw 'Missing desktop binaries'}
    $null=New-Item -Type Directory -Path "$out\licenses\Microsoft"
    foreach ($module in (Get-ChildItem -LiteralPath $env:NUGET_PACKAGES -Directory | Where-Object Name -Match '^(microsoft\.windowsappsdk|microsoft\.netcore\.app\.runtime\.win-x64|microsoft\.windows\.sdk\.net\.ref|system\.numerics\.tensors)')) {
        foreach($version in Get-ChildItem -LiteralPath $module.FullName -Directory){
            foreach($notice in Get-ChildItem -LiteralPath $version.FullName -File | Where-Object Name -Match '^(LICENSE|NOTICE|THIRD-PARTY-NOTICES|THIRDPARTYNOTICES)'){
                Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path "$out\licenses\Microsoft" ($module.Name+'-'+$version.Name+'-'+$notice.Name))
            }
        }
    }
    foreach ($package in @('react','react-dom','scheduler','zustand','fabric','@tailwindcss\vite','tailwindcss')) {
        $licenses=Get-ChildItem -LiteralPath "node_modules\$package" -File -Filter 'LICENSE*'
        foreach ($license in $licenses) { Copy-Item -LiteralPath $license.FullName -Destination (Join-Path "$out\licenses" (($package -replace '\\','-')+'-'+$license.Name+'.txt')) }
    }
    if (Test-Path -LiteralPath 'portable\使用说明.txt') {Copy-Item -LiteralPath 'portable\使用说明.txt' -Destination $out}
    Write-Output "Built $out"
} finally {Pop-Location}
