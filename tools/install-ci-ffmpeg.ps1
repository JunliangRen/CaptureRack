param(
    [Parameter(Mandatory)]
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture
)

$ErrorActionPreference = 'Stop'
if ($Architecture -eq 'x64') {
    $target = 'win64'
    $sha256 = 'cd04d08dba2fc0a76337deb05c1f017c7655e033ab1e7463c7b4c67e00885bd4'
} else {
    $target = 'winarm64'
    $sha256 = '3e465aa810d251ce0063ac897ddb6e519aacb9678eb1935a593ea73c415ebab2'
}

$asset = "ffmpeg-n8.1.4-54-gc9f829d653-$target-gpl-8.1.zip"
$archive = Join-Path $env:RUNNER_TEMP $asset
Invoke-WebRequest "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-29-12-42/$asset" -OutFile $archive
if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $sha256) { throw "FFmpeg digest mismatch" }
$unpacked = Join-Path $env:RUNNER_TEMP 'capturerack-ffmpeg'
Expand-Archive -LiteralPath $archive -DestinationPath $unpacked
$ffmpeg = Get-ChildItem -LiteralPath $unpacked -Filter ffmpeg.exe -Recurse | Select-Object -First 1
if (!$ffmpeg -or !(Test-Path (Join-Path $ffmpeg.DirectoryName 'ffprobe.exe'))) { throw 'Missing FFmpeg tools' }
$ffmpeg.DirectoryName >> $env:GITHUB_PATH
