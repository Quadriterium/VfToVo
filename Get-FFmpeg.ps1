<#
.SYNOPSIS
    Telecharge FFmpeg/FFprobe (build « essentials » de gyan.dev) dans le dossier ffmpeg\ du projet.
.DESCRIPTION
    FFmpeg n'est pas versionne dans git (environ 200 Mo). Ce script recupere la version testee
    et place ffmpeg.exe, ffprobe.exe et la licence la ou la compilation les attend.
#>
param(
    [string]$Version = '8.0',
    [string]$Destination = (Join-Path $PSScriptRoot 'ffmpeg'),
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ffmpeg = Join-Path $Destination 'ffmpeg.exe'
$ffprobe = Join-Path $Destination 'ffprobe.exe'
if (-not $Force -and (Test-Path $ffmpeg) -and (Test-Path $ffprobe)) {
    Write-Host "FFmpeg est deja present dans $Destination (utilisez -Force pour le remplacer)."
    return
}

$name = "ffmpeg-$Version-essentials_build"
$url = "https://github.com/GyanD/codexffmpeg/releases/download/$Version/$name.zip"
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('vftovo-ffmpeg-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $temporary)
try {
    $archive = Join-Path $temporary "$name.zip"
    Write-Host "Telechargement de $url"
    $previous = $ProgressPreference
    $ProgressPreference = 'SilentlyContinue'
    try { Invoke-WebRequest $url -OutFile $archive } finally { $ProgressPreference = $previous }
    Expand-Archive $archive -DestinationPath $temporary
    $root = Join-Path $temporary $name
    [void](New-Item -ItemType Directory -Path $Destination -Force)
    Copy-Item (Join-Path $root 'bin\ffmpeg.exe'), (Join-Path $root 'bin\ffprobe.exe') $Destination -Force
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $Destination 'LICENSE.txt') -Force
    Copy-Item (Join-Path $root 'README.txt') (Join-Path $Destination 'README.txt') -Force
    Write-Host "FFmpeg $Version installe dans $Destination"
}
finally {
    Remove-Item $temporary -Recurse -Force
}
