param(
    [Parameter(Mandatory)]
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture
)

$ErrorActionPreference = 'Stop'
if ($Architecture -eq 'x64') {
    $target = 'win64'
    $sha256 = 'dbbd7275987024a34bfad96b3c3cc148a47bea604ff7100705d8f14ab1cabfb8'
} else {
    $target = 'winarm64'
    $sha256 = '4bcef4da66aa8258dc38697bb472f189e31bc17902f69157b8c99b0ff01f3172'
}

$asset = "ffmpeg-n8.1.3-41-ga8029b6528-$target-gpl-8.1.zip"
$archive = Join-Path $env:RUNNER_TEMP $asset
Invoke-WebRequest "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-11-26-12-56/$asset" -OutFile $archive
if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $sha256) { throw "FFmpeg digest mismatch" }
$unpacked = Join-Path $env:RUNNER_TEMP 'capturerack-ffmpeg'
Expand-Archive -LiteralPath $archive -DestinationPath $unpacked
$ffmpeg = Get-ChildItem -LiteralPath $unpacked -Filter ffmpeg.exe -Recurse | Select-Object -First 1
if (!$ffmpeg -or !(Test-Path (Join-Path $ffmpeg.DirectoryName 'ffprobe.exe'))) { throw 'Missing FFmpeg tools' }
$ffmpeg.DirectoryName >> $env:GITHUB_PATH
