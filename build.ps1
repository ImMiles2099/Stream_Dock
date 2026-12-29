param([switch]$UseExistingNodeModules)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$ytHash='4ECF269CF8D492DF9A1E5C8B52658A2B531BB18CB7739045229707FA3D8C76B6'
if (!(Test-Path -LiteralPath tools/yt-dlp.exe -PathType Leaf)) {
    $null=New-Item -ItemType Directory -Force tools
    $tmp=Join-Path $PSScriptRoot ('tools/yt-dlp-'+[guid]::NewGuid().ToString('N')+'.tmp')
    try {
        curl.exe -fsSL --retry 2 'https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe' -o $tmp
        if ($LASTEXITCODE -or (Get-FileHash -LiteralPath $tmp).Hash -ne $ytHash) {throw 'yt-dlp download or SHA256 check failed'}
        Move-Item -LiteralPath $tmp -Destination tools/yt-dlp.exe
    } finally { if (Test-Path -LiteralPath $tmp) {Remove-Item -LiteralPath $tmp} }
}
if ((Get-FileHash -LiteralPath tools/yt-dlp.exe).Hash -ne $ytHash) {throw 'Expected yt-dlp 2026.12.12. Check tools/yt-dlp.exe.'}
if (!$UseExistingNodeModules) {
    npm.cmd ci --prefix edge --ignore-scripts --no-audit --no-fund
    if ($LASTEXITCODE) {throw 'Could not install playwright-core'}
}
if ((Get-Content edge/node_modules/playwright-core/package.json -Raw | ConvertFrom-Json).version -ne
    (Get-Content edge/package.json -Raw | ConvertFrom-Json).dependencies.'playwright-core') {
    throw 'Unexpected playwright-core version. Run build.ps1 without -UseExistingNodeModules.'
}
dotnet publish StreamDock.csproj -c Release -p:UseSharedCompilation=false -o out
if ($LASTEXITCODE) {throw 'Publish failed'}
