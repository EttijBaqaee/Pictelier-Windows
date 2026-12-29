# Dot-source this file from a child PowerShell process. No machine-wide settings.
param([string]$Sdk,[string]$Packages)
$ErrorActionPreference='Stop'
$env:DOTNET_ROOT=(Resolve-Path -LiteralPath $Sdk).Path
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_NOLOGO='1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='0'
$env:MSBUILDDISABLENODEREUSE='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$env:DOTNET_MULTILEVEL_LOOKUP='0'
$env:DOTNET_CLI_HOME=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Packages)
$env:TMP=Join-Path $env:DOTNET_CLI_HOME 'tmp'
$env:TEMP=$env:TMP
$env:APPDATA=Join-Path $env:DOTNET_CLI_HOME 'roaming'
$env:LOCALAPPDATA=Join-Path $env:DOTNET_CLI_HOME 'local'
$null=New-Item -Type Directory -Force -Path $env:TMP,$env:APPDATA,$env:LOCALAPPDATA
$env:NUGET_PACKAGES=Join-Path $env:DOTNET_CLI_HOME 'packages'
$env:NUGET_HTTP_CACHE_PATH=Join-Path $env:DOTNET_CLI_HOME 'http-cache'
$env:NUGET_PLUGINS_CACHE_PATH=Join-Path $env:DOTNET_CLI_HOME 'plugins-cache'
$env:PATH="$env:DOTNET_ROOT;$env:PATH"
$dotnet="$env:DOTNET_ROOT\dotnet.exe"
