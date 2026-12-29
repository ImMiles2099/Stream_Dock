# Run in PowerShell after build.ps1 has prepared yt-dlp and edge/node_modules.
param(
    [string]$ArchiveName,
    [string]$FFmpegBin,
    [switch]$ForGitHub,
    [string]$NuGetSource='https://api.nuget.org/v3/index.json',
    [switch]$NoRestore
)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
Add-Type -AssemblyName System.IO.Compression.FileSystem
if (!$ArchiveName) {
    $ArchiveName=if ($ForGitHub) {'StreamDock-win-x64.zip'} else {'StreamDock-Portable-win-x64.zip'}
}
if ($ArchiveName -notmatch '^[\w.-]+\.zip$') { throw 'Specify a ZIP filename without a path.' }
$archive=Join-Path $PSScriptRoot $ArchiveName
if (Test-Path -LiteralPath $archive) { throw 'This ZIP already exists. Choose a new -ArchiveName.' }
if (!$ForGitHub) {
    if (!$FFmpegBin) {
        $FFmpegBin=Get-Command ffmpeg.exe -CommandType Application -All -ErrorAction SilentlyContinue |
            ForEach-Object { Split-Path $_.Source } |
            Where-Object { (Test-Path -LiteralPath "$_\..\LICENSE") -and (Test-Path -LiteralPath "$_\..\README.txt") } |
            Select-Object -First 1
    }
    if (!$FFmpegBin) { throw 'Specify -FFmpegBin pointing to the bin folder of a static Gyan build.' }
    $FFmpegBin=(Resolve-Path -LiteralPath $FFmpegBin).Path
    $ffroot=Split-Path $FFmpegBin
}
$cache=Join-Path $PSScriptRoot '.cli'
$null=New-Item -ItemType Directory -Force -Path $cache
$env:DOTNET_CLI_HOME=$cache
$env:APPDATA=$cache
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$env:DOTNET_NOLOGO='1'
$env:NUGET_PACKAGES=Join-Path $cache '.nuget\packages'
$node='node-v26.15.1-win-x64'
$nodeZip=Join-Path $cache "$node.zip"
$ytLicense=Join-Path $cache 'yt-dlp-2026.12.12-LICENSE.txt'

function Get-VerifiedComponent([string]$Url,[string]$File,[string]$Hash) {
    if (!(Test-Path -LiteralPath $File)) {
        curl.exe --fail --silent --show-error --location --retry 2 --connect-timeout 20 --max-time 180 $Url -o $File
        if ($LASTEXITCODE) {throw "Download failed for $Url"}
    }
    if ((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Hash) {throw "SHA256 mismatch for $File"}
}

$inputs=@('edge\node_modules\playwright-core\index.js','edge\node_modules\playwright-core\LICENSE')
if (!$ForGitHub) { $inputs+=@('tools\yt-dlp.exe',"$FFmpegBin\ffmpeg.exe","$FFmpegBin\ffprobe.exe","$ffroot\LICENSE","$ffroot\README.txt") }
foreach ($file in $inputs) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file missing: $file" }
}
if (!$ForGitHub -and (Get-FileHash -LiteralPath 'tools\yt-dlp.exe').Hash -ne '4ECF269CF8D492DF9A1E5C8B52658A2B531BB18CB7739045229707FA3D8C76B6') {
    throw 'yt-dlp version changed. Check the release SHA256 and matching license before updating the portable package.'
}
Get-VerifiedComponent "https://nodejs.org/dist/v26.15.1/$node.zip" $nodeZip 'D2547F11D5F9B9D227C73AE32CE7C47EA9ACFDF1FE77421268909C5E0C37DE1E'
if (!$ForGitHub) {
    Get-VerifiedComponent 'https://raw.githubusercontent.com/yt-dlp/yt-dlp/2026.12.12/LICENSE' $ytLicense '7E12E5DF4BAE12CB21581BA157CED20E1986A0508DD10D0E8A4AB9A4CF94E85C'
}

# Always publish into a fresh directory, separate from the user's settings and out/.
$stage=Join-Path $cache ('portable-'+[guid]::NewGuid().ToString('N'))
$props=@('-p:StreamDockPortable=true','-p:UseSharedCompilation=false',"-p:MSBuildProjectExtensionsPath=$PSScriptRoot\obj\portable/")
if ($ForGitHub) { $props+='-p:StreamDockOnline=true' }
if (!$NoRestore) {
    dotnet restore StreamDock.csproj @props --source $NuGetSource
    if ($LASTEXITCODE) {throw 'Restore failed'}
}
dotnet publish StreamDock.csproj --no-restore -c Release @props -o $stage
if ($LASTEXITCODE) {throw 'Publish failed'}
$licenses=New-Item -ItemType Directory -Path "$stage\licenses"
$null=New-Item -ItemType Directory -Path "$stage\tools" -Force
$zip=[IO.Compression.ZipFile]::OpenRead($nodeZip)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("$node/node.exe"),"$stage\tools\node.exe")
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("$node/LICENSE"),"$licenses\Node-LICENSE.txt")
} finally { $zip.Dispose() }

$packages=$env:NUGET_PACKAGES
[xml]$project=Get-Content -LiteralPath 'StreamDock.csproj' -Raw
$runtime=($project.SelectSingleNode('//RuntimeFrameworkVersion')).InnerText
$webview=$project.SelectSingleNode('//PackageReference[@Include="Microsoft.Web.WebView2"]').Version
Copy-Item -LiteralPath "$packages\microsoft.netcore.app.runtime.win-x64\$runtime\LICENSE.TXT" -Destination "$licenses\DotNet-LICENSE.txt"
Copy-Item -LiteralPath "$packages\microsoft.netcore.app.runtime.win-x64\$runtime\THIRD-PARTY-NOTICES.TXT" -Destination "$licenses\DotNet-NOTICES.txt"
Copy-Item -LiteralPath "$packages\microsoft.windowsdesktop.app.runtime.win-x64\$runtime\LICENSE" -Destination "$licenses\WindowsDesktop-LICENSE.txt"
Copy-Item -LiteralPath "$packages\microsoft.web.webview2\$webview\LICENSE.txt" -Destination "$licenses\WebView2-LICENSE.txt"
Copy-Item -LiteralPath "$packages\microsoft.web.webview2\$webview\NOTICE.txt" -Destination "$licenses\WebView2-NOTICE.txt"
Copy-Item -LiteralPath 'THIRD-PARTY.md' -Destination $licenses
$mediaTools=@('tools\yt-dlp.exe','tools\ffmpeg.exe','tools\ffprobe.exe')
if (!$ForGitHub) {
    Copy-Item -LiteralPath $ytLicense -Destination "$licenses\yt-dlp-LICENSE.txt"
    Copy-Item -LiteralPath "$ffroot\LICENSE" -Destination "$licenses\FFmpeg-LICENSE.txt"
    Copy-Item -LiteralPath "$ffroot\README.txt" -Destination "$licenses\FFmpeg-README.txt"
    Copy-Item -LiteralPath "$FFmpegBin\ffmpeg.exe","$FFmpegBin\ffprobe.exe" -Destination "$stage\tools"
}
foreach ($tool in $mediaTools) {
    if ((Test-Path -LiteralPath "$stage\$tool") -eq [bool]$ForGitHub) { throw "Unexpected packaging state for $tool" }
}
$guide=Get-Content -LiteralPath 'Portable.txt' -Raw -Encoding utf8
[IO.File]::WriteAllText("$stage\Portable.txt",$guide,[Text.UTF8Encoding]::new($true))
foreach ($file in @('StreamDock.exe','edge\player.cjs','edge\probe.js','edge\node_modules\playwright-core\index.js',
    'tools\node.exe','edge\node_modules\playwright-core\LICENSE','edge\node_modules\playwright-core\NOTICE')) {
    if (!(Test-Path -LiteralPath "$stage\$file" -PathType Leaf)) {throw "Publish missing $file"}
}
$files=Get-ChildItem -LiteralPath $stage -Recurse -File -Force |
    Where-Object { $_.DirectoryName -ne $stage -or $_.Extension -notin @('.xml','.pdb') }
$zip=[IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $files) {
        $name='StreamDock-Portable/'+$file.FullName.Substring($stage.Length+1).Replace('\','/')
        $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,$name,[IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $zip.Dispose() }
$zip=[IO.Compression.ZipFile]::OpenRead($archive)
try {
    if ($zip.Entries.Count -ne $files.Count) { throw 'Invalid ZIP file count' }
    foreach ($file in $files) {
        $name='StreamDock-Portable/'+$file.FullName.Substring($stage.Length+1).Replace('\','/')
        $data=$zip.GetEntry($name).Open()
        try { $actual=(Get-FileHash -InputStream $data -Algorithm SHA256).Hash } finally { $data.Dispose() }
        if ($actual -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {throw "ZIP entry mismatch for $name"}
    }
} finally { $zip.Dispose() }
Write-Host "Verified $($files.Count) files"
Get-Item -LiteralPath $archive | Select-Object FullName,Length
