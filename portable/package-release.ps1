#requires -Version 7.2
param([Parameter(Mandatory)][string]$Source,[Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Source).Path
$outputDir=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if(!$IsWindows -or $outputDir.Equals($root,[StringComparison]::OrdinalIgnoreCase) -or $outputDir.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Use Windows and place output outside of the app'}
$tag=[IO.File]::ReadAllText("$PSScriptRoot\windows-version.txt").Trim()
if($tag -cnotmatch '^v([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)-win\.[1-9][0-9]*$'){throw 'Invalid Windows tag'}
$version=$Matches[1]
if([IO.File]::ReadAllText("$root\core\portable\windows-version.txt").Trim() -cne $tag){throw 'Installed and source tags differ'}
$names=@('Pictelier.exe','Settings.exe','LICENSE','NOTICE','使用说明.txt','core','licenses')
if(Compare-Object -ReferenceObject $names -DifferenceObject @(Get-ChildItem -LiteralPath $root -Force -Name) -CaseSensitive){throw 'Use pristine build output only'}
foreach($exe in 'Pictelier.exe','Settings.exe','core\desktop\Pictelier.exe'){
    if((Get-Item -LiteralPath "$root\$exe").VersionInfo.FileVersion -cne $version){throw "Version mismatch: $exe"}
}
foreach($required in 'core\portable\Updater.exe','core\portable\recovery.mjs','core\desktop\Pictelier.dll','core\desktop\App.xbf','core\desktop\Pictelier.pri','core\dist\index.html','core\server\dist\index.js','licenses\Node\LICENSE.txt','licenses\ffmpeg\LICENSE.txt'){
    if((Get-Item -LiteralPath "$root\$required").Length -le 0){throw "Missing $required"}
}
$paths=@(Get-ChildItem -LiteralPath $root -Force -Recurse | ForEach-Object {
    if($_.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Unexpected link: $_"}
    if(!$_.PSIsContainer){
        $relative=[IO.Path]::GetRelativePath($root,$_.FullName).Replace('\','/')
        if($relative -match '\.(pictelier-key|recovery)$'){throw 'No recovery files may be distributed'}
        if($relative -match '(^|/)(\.env|desktop-session.bin|smoke.txt|portable.json|app.db.*|\.test-only|UpdateFixture.exe|NativeSmoke.cs)$|\.(pdb|log|sqlite|db|tmp|part|key|pfx)$'){throw "Unexpected file: $relative"}
        $relative
    }
} | Sort-Object)
$null=[IO.Directory]::CreateDirectory($outputDir)
$zip=Join-Path $outputDir "Pictelier-$version-Windows-x64.zip"
if(Test-Path -LiteralPath $zip){throw 'Use a fresh output path; never overwrite a published asset'}
$writer=[IO.Compression.ZipFile]::Open($zip,[IO.Compression.ZipArchiveMode]::Create,[Text.Encoding]::UTF8)
try {
    foreach($name in $paths){
        $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($writer,(Join-Path $root $name),"Pictelier/$name",[IO.Compression.CompressionLevel]::Optimal)
    }
} finally {$writer.Dispose()}
if((Get-Item -LiteralPath $zip).Length -gt 768MB){throw 'ZIP too large for the Windows feed'}
$archive=[IO.Compression.ZipFile]::OpenRead($zip)
try {
    if($archive.Entries.Count -ne $paths.Count){throw 'Incomplete archive'}
    for($i=0;$i -lt $paths.Count;$i++){
        $name=$paths[$i];$entry=$archive.Entries[$i]
        if($entry.FullName -cne "Pictelier/$name"){throw "Incorrect entry: $name"}
        $stream=$entry.Open()
        try{$hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}finally{$stream.Dispose()}
        if($hash -ne (Get-FileHash -LiteralPath (Join-Path $root $name)).Hash){throw "Content mismatch: $name"}
    }
} finally {$archive.Dispose()}
Write-Output "PASS $tag Windows x64: $($paths.Count) entries / $((Get-Item -LiteralPath $zip).Length) bytes, verified by SHA256"
Write-Output ((Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant()+'  '+[IO.Path]::GetFileName($zip))
