param(
    [Parameter(Mandatory)][string]$Root,
    [ValidateSet('--player','--edge')][string[]]$Modes=@('--player','--edge')
)
$ErrorActionPreference='Stop'
$env:NO_PROXY='127.0.0.1,localhost,::1'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root=(Resolve-Path -LiteralPath $Root).Path
if (!$root.StartsWith((Join-Path (Split-Path $PSScriptRoot) '.test\'),[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Select a dedicated test extraction under .test'
}
$app=Join-Path $root 'StreamDock-Portable'
$bin=Join-Path $app 'tools'
$work=Join-Path $root ('test-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
$null=New-Item -ItemType Directory -Path $work
$null=New-Item -ItemType Directory -Path "$app\Data" -Force
$null=New-Item -ItemType Directory -Path "$app\Downloads" -Force
# Only run in a fresh extraction of the ZIP.
if ((Test-Path -LiteralPath "$app\Data\folder.txt") -and (Get-Content -LiteralPath "$app\Data\folder.txt" -Raw).Trim() -ne '.\Downloads') {
    throw 'Test requires a fresh extraction'
}
[IO.File]::WriteAllText("$app\Data\folder.txt",'.\Downloads')
[IO.File]::WriteAllText("$app\Data\speed.txt",'1.5')
$env:PATH="$env:SystemRoot\System32;$env:SystemRoot"
$env:DOTNET_ROOT=$env:DOTNET_ROOT_X64="$work\no-dotnet"
$env:DOTNET_MULTILEVEL_LOOKUP='0'
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR="$work\bundle"
$env:NODE_PATH=$env:NODE_OPTIONS=$null
$env:LOCALAPPDATA="$work\local"
$env:TEMP=$env:TMP="$work\temp"
$null=New-Item -ItemType Directory -Path $env:TEMP,$env:LOCALAPPDATA
foreach ($tool in @('dotnet','node','ffmpeg','ffprobe','yt-dlp')) {
    if (Get-Command "$tool.exe" -ErrorAction SilentlyContinue) {throw "Unexpected system tool $tool"}
}
& "$bin\ffmpeg.exe" -loglevel error -f lavfi -i 'testsrc2=size=320x180:rate=15' -f lavfi -i 'sine=frequency=440' -t 3 -c:v libx264 -c:a aac "$work\clip.mp4"
if ($LASTEXITCODE) {throw 'Test video creation failed'}
Push-Location -LiteralPath $work
try {
    & "$bin\ffmpeg.exe" -loglevel error -i clip.mp4 -map 0:v -map 0:a -c copy -f dash manifest.mpd
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath 'init-stream0.m4s')) {throw 'Creation of DASH fixture failed'}
} finally { Pop-Location }
$ui=[System.Windows.Automation.AutomationElement]
$tree=[System.Windows.Automation.TreeScope]
function Find-StreamDockControl([string]$Id) {
    $idMatch=[System.Windows.Automation.PropertyCondition]::new($ui::AutomationIdProperty,$Id)
    $windows=$ui::RootElement.FindAll($tree::Children,$testWindow)
    foreach ($wnd in $windows) {
        try {
            $found=$wnd.FindFirst($tree::Descendants,$idMatch)
            if ($null -ne $found) { return $found }
        } catch [System.Windows.Automation.ElementNotAvailableException] { }
    }
}
function Wait-StreamDockControl([string]$Id,[int]$Timeout=25) {
    $end=[datetime]::UtcNow.AddSeconds($Timeout)
    while ([datetime]::UtcNow -lt $end) {
        if ($proc.HasExited) { throw "Portable exited with $($proc.ExitCode)" }
        $element=Find-StreamDockControl $Id
        if ($element -and $element.Current.IsEnabled -and !$element.Current.IsOffscreen) {return $element}
        Start-Sleep -Milliseconds 300
    }
    foreach ($field in @('Info','Notice','Status','ActiveText')) { Write-Host $field (Find-StreamDockControl $field).Current.Name }
    throw "Timeout waiting for $Id"
}
function Invoke-StreamDockButton([string]$Id) {
    $button=Wait-StreamDockControl $Id
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Confirm-StreamDockDownload([string]$mode) {
    $end=[datetime]::UtcNow.AddSeconds(40)
    while ([datetime]::UtcNow -lt $end) {
        $windows=$ui::RootElement.FindAll($tree::Children,$testWindow)
        $labels=foreach ($wnd in $windows) {
            $all=$wnd.FindAll($tree::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
            foreach ($el in $all) { $el.Current.Name }
        }
        if ($labels -match '^Готово') {
            $output=Get-ChildItem -LiteralPath "$app\Downloads" -File | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
            $codecs=& "$bin\ffprobe.exe" -v error -show_entries stream=codec_type -of csv=p=0 $output.FullName
            if ($LASTEXITCODE -or $codecs -notcontains 'video' -or $codecs -notcontains 'audio') { throw 'Output has missing streams' }
            if ($mode -eq '--player' -and (Get-FileHash -LiteralPath $output.FullName).Hash -ne (Get-FileHash -LiteralPath "$work\clip.mp4").Hash) {
                throw 'Direct MP4 differs from the original'
            }
            Write-Host "OK $mode" $output.Name ($codecs -join ',')
            return
        }
        if ($labels -contains 'Повторить') {break}
        Start-Sleep -Milliseconds 400
    }
    throw "Failed to save video. $($labels -join ' ')"
}
$serverInfo=[Diagnostics.ProcessStartInfo]::new("$bin\node.exe",('"{0}\portable-site.cjs"' -f $PSScriptRoot))
$serverInfo.WorkingDirectory=$work
$serverInfo.CreateNoWindow=$true
$serverInfo.UseShellExecute=$false
$serverInfo.RedirectStandardInput=$serverInfo.RedirectStandardOutput=$true
$server=[Diagnostics.Process]::Start($serverInfo)
try {
    $url=$server.StandardOutput.ReadLine()
    if (!$url -or !$url.StartsWith('http://127.0.0.1:')) {throw 'Local test site unavailable'}
    foreach ($mode in $Modes) {
        $env:COREHOST_TRACE='1'
        $env:COREHOST_TRACEFILE="$work\host$mode.log"
        $proc=Start-Process -FilePath "$app\StreamDock.exe" -ArgumentList @($mode,$url) -WindowStyle Hidden -WorkingDirectory $work -PassThru
        $testWindow=[System.Windows.Automation.PropertyCondition]::new($ui::ProcessIdProperty,$proc.Id)
        try {
            $null=Wait-StreamDockControl 'Use' 100
            Write-Host $mode (Find-StreamDockControl 'Info').Current.Name
            $proc.Refresh()
            $modules=$proc.Modules | Where-Object { $_.ModuleName -in @('coreclr.dll','wpfgfx_cor3.dll','PresentationNative_cor3.dll') }
            if (!$modules -or ($modules | Where-Object { !$_.FileName.StartsWith("$work\bundle\") })) {
                throw "Unexpected .NET modules $($modules.FileName)"
            }
            Write-Host 'Local runtime modules' $modules.ModuleName
            if ($mode -eq '--edge' -and !(Get-Process -Name node -ErrorAction SilentlyContinue | Where-Object {$_.Id -ne $server.Id -and $_.Path -eq "$bin\node.exe"})) {
                throw 'The packaged Edge helper was not detected'
            }
            Invoke-StreamDockButton 'Use'
            $null=Wait-StreamDockControl 'Save'
            if ((Find-StreamDockControl 'Folder').Current.Name -ne "$app\Downloads") {throw 'Portable folder was not resolved'}
            if ((Find-StreamDockControl 'Status').Current.Name -notmatch 'FFmpeg подключён') {throw 'Packaged FFmpeg missing'}
            $limit=(Find-StreamDockControl 'Rate').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($limit -ne '1.5') {throw 'Portable settings were not loaded'}
            if ($mode -eq '--edge') {
                $textbox=Find-StreamDockControl 'Url'
                $textbox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($url+'manifest.mpd')
                Invoke-StreamDockButton 'Search'
                $null=Wait-StreamDockControl 'Save'
            }
            Invoke-StreamDockButton 'Save'
            Confirm-StreamDockDownload $mode
        } finally {
            $proc.Refresh()
            if (!$proc.HasExited) {
                $null=$proc.CloseMainWindow()
                if (!$proc.WaitForExit(3000)) {
                    $proc.Refresh()
                    $null=$proc.CloseMainWindow()
                    $null=$proc.WaitForExit(3000)
                }
            }
        }
    }
    & "$bin\yt-dlp.exe" --ignore-config --quiet --ffmpeg-location $bin --js-runtimes "node:$bin\node.exe" -x --audio-format mp3 -o "$work\sound.%(ext)s" ($url+'clip.mp4')
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath "$work\sound.mp3")) { throw 'MP3 export failure' }
    $codec=& "$bin\ffprobe.exe" -v error -show_entries stream=codec_name -of csv=p=0 "$work\sound.mp3"
    if ($codec -ne 'mp3') {throw 'Wrong sound codec'}
    Write-Host 'OK Portable runtime, settings, MP3 and selected player checks' ($Modes -join ', ')
} finally {
    $server.StandardInput.Close()
    $null=$server.WaitForExit(3000)
}
