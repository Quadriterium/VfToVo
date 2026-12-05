param(
    [string]$FFmpeg = "$PSScriptRoot\ffmpeg\ffmpeg.exe",
    [string]$FFprobe = "$PSScriptRoot\ffmpeg\ffprobe.exe",
    [switch]$DownloadsOnly
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'VfToVo.csproj'
dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Compilation impossible.' }
$assembly = [System.Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'bin\Release\net10.0-windows\VfToVo.dll')))
$previousFFmpeg = $env:VFTOVO_FFMPEG
$previousFFprobe = $env:VFTOVO_FFPROBE
$env:VFTOVO_FFMPEG = $FFmpeg
$env:VFTOVO_FFPROBE = $FFprobe
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('VfToVo-test-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $temporary)

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) { throw $message }
}

function Get-Media([string]$file) {
    $json = & $FFprobe -v error -show_streams -show_chapters -print_format json $file
    if ($LASTEXITCODE -ne 0) { throw 'Analyse de test impossible.' }
    return ($json | ConvertFrom-Json)
}

try {
    $downloads = [string](Join-Path $temporary 'Downloads')
    [void][IO.Directory]::CreateDirectory($downloads)
    $findLatest = $assembly.GetType('VfToVo.App').GetMethod('FindLatestDownloadedVideo')
    $parameters = [object[]]::new(1)
    $parameters[0] = $downloads
    Assert-True ($null -eq $findLatest.Invoke($null, $parameters)) 'Un dossier vide ne doit pas preselectionner de film.'
    $oldMovie = Join-Path $downloads 'ancien.mkv'
    $newMovie = Join-Path $downloads 'recent.MP4'
    foreach ($file in @($oldMovie, $newMovie, (Join-Path $downloads 'recent.txt'), (Join-Path $downloads 'film.mkv.crdownload'))) {
        [IO.File]::WriteAllBytes($file, [byte[]]@())
    }
    [IO.File]::SetLastWriteTimeUtc($oldMovie, [DateTime]::UtcNow.AddHours(-2))
    [IO.File]::SetLastWriteTimeUtc($newMovie, [DateTime]::UtcNow.AddHours(-1))
    $nested = Join-Path $downloads 'sous-dossier'
    [void][IO.Directory]::CreateDirectory($nested)
    [IO.File]::WriteAllBytes((Join-Path $nested 'plus recent.mkv'), [byte[]]@())
    Assert-True ($findLatest.Invoke($null, $parameters) -eq $newMovie) 'Choisir la video la plus recente directement dans Telechargements.'
    Write-Host 'OK : preselection du dernier film, dossier vide, extensions et exclusions.'
    if ($DownloadsOnly) { return }

    $subtitle = Join-Path $temporary 'subtitle.srt'
    @'
1
00:00:00,000 --> 00:00:01,800
Test subtitle
'@ | Set-Content $subtitle -Encoding utf8
    $metadata = Join-Path $temporary 'chapters.txt'
    @'
;FFMETADATA1
title=Test film
[CHAPTER]
TIMEBASE=1/1000
START=0
END=1800
title=Test chapter
'@ | Set-Content $metadata -Encoding utf8
    $inputFile = Join-Path $temporary 'film avec espaces & apostrophe''s.mkv'
    & $FFmpeg -v error -nostdin -n -f lavfi -i 'testsrc=size=160x90:rate=10:duration=2' `
        -f lavfi -i 'sine=frequency=440:duration=2' -f lavfi -i 'sine=frequency=880:duration=2' `
        -i $subtitle -i $subtitle -f ffmetadata -i $metadata `
        -map 0:v -map 1:a -map 2:a -map 3:s -map 4:s -map_metadata 5 -map_chapters 5 `
        -c:v mpeg4 -c:a aac -c:s srt -metadata:s:a:0 language=fra -metadata:s:a:1 language=eng `
        -metadata:s:s:0 language=eng -metadata:s:s:1 language=fra `
        -disposition:a:0 default -disposition:a:1 default -disposition:s:0 default -disposition:s:1 0 `
        -attach $subtitle -metadata:s:t:0 mimetype=text/plain $inputFile
    if ($LASTEXITCODE -ne 0) { throw 'Creation du film de test impossible.' }

    $converter = [VfToVo.MediaConverter]::new()
    $none = [Threading.CancellationToken]::None
    $media = $converter.InspectAsync($inputFile, $none).GetAwaiter().GetResult()
    Assert-True $media.DefaultAudio.IsEnglish 'La piste anglaise doit etre preselectionnee.'
    Assert-True $media.DefaultSubtitle.IsFrench 'Les sous-titres francais doivent etre preselectionnes.'
    $sourceHash = (Get-FileHash $inputFile).Hash
    $output = Join-Path $temporary 'nouveau nom VO.mkv'
    [void]$converter.ConvertAsync($media, $output, $media.DefaultAudio, $media.DefaultSubtitle, $null, $none).GetAwaiter().GetResult()
    $converted = Get-Media $output
    $audio = @($converted.streams | Where-Object codec_type -eq audio)
    $subtitles = @($converted.streams | Where-Object codec_type -eq subtitle)
    Assert-True ($audio.Count -eq 2 -and $subtitles.Count -eq 2) 'Toutes les pistes doivent etre conservees.'
    Assert-True ($audio[0].tags.language -eq 'eng' -and $audio[0].disposition.default -eq 1) 'Anglais en premiere piste et par defaut.'
    Assert-True (@($audio | Where-Object { $_.disposition.default -eq 1 }).Count -eq 1) 'Une seule piste audio par defaut.'
    Assert-True (@($subtitles | Where-Object { $_.disposition.default -eq 1 -and $_.tags.language -eq 'fra' }).Count -eq 1) 'Sous-titres francais par defaut.'
    Assert-True (@($subtitles | Where-Object { $_.disposition.default -eq 1 }).Count -eq 1) 'Une seule piste de sous-titres par defaut.'
    Assert-True (@($converted.streams | Where-Object codec_type -eq attachment).Count -eq 1) 'Pieces jointes conservees.'
    Assert-True ($converted.chapters.Count -eq 1 -and $converted.chapters[0].tags.title -eq 'Test chapter') 'Chapitres conserves.'
    $beforeVideo = & $FFmpeg -v error -i $inputFile -map 0:v:0 -c copy -f hash -hash sha256 -
    $afterVideo = & $FFmpeg -v error -i $output -map 0:v:0 -c copy -f hash -hash sha256 -
    Assert-True ($beforeVideo -eq $afterVideo) 'La video ne doit pas etre reencodee.'
    Assert-True ((Get-FileHash $inputFile).Hash -eq $sourceHash) 'Le fichier source doit rester intact.'
    Write-Host 'OK : anglais/francais, conservation des pistes, chapitres, pieces jointes et video sans perte.'

    $manualOutput = Join-Path $temporary 'choix manuel.mkv'
    $frenchAudio = @($media.Audio | Where-Object IsFrench)[0]
    [void]$converter.ConvertAsync($media, $manualOutput, $frenchAudio, $null, $null, $none).GetAwaiter().GetResult()
    $manual = Get-Media $manualOutput
    $manualAudio = @($manual.streams | Where-Object codec_type -eq audio)
    Assert-True ($manualAudio[0].tags.language -eq 'fra' -and $manualAudio[0].disposition.default -eq 1) 'Le choix audio manuel doit etre respecte.'
    Assert-True (@($manual.streams | Where-Object { $_.codec_type -eq 'subtitle' -and $_.disposition.default -eq 1 }).Count -eq 0) 'Aucun sous-titre par defaut si ce choix est fait.'
    Write-Host 'OK : choix manuel audio et aucun sous-titre par defaut.'

    $outputHash = (Get-FileHash $output).Hash
    $rejected = $false
    try { $converter.ConvertAsync($media, $output, $media.DefaultAudio, $media.DefaultSubtitle, $null, $none).GetAwaiter().GetResult() }
    catch { $rejected = $true }
    Assert-True ($rejected -and (Get-FileHash $output).Hash -eq $outputHash) 'Ne jamais ecraser une sortie existante.'
    $rejected = $false
    try { $converter.ConvertAsync($media, $inputFile, $media.DefaultAudio, $media.DefaultSubtitle, $null, $none).GetAwaiter().GetResult() }
    catch { $rejected = $true }
    Assert-True ($rejected -and (Get-FileHash $inputFile).Hash -eq $sourceHash) 'Ne jamais ecraser la source.'

    $cancellation = [Threading.CancellationTokenSource]::new()
    $cancelledOutput = Join-Path $temporary 'annule.mkv'
    $cancellation.Cancel()
    $rejected = $false
    try { $converter.ConvertAsync($media, $cancelledOutput, $media.DefaultAudio, $media.DefaultSubtitle, $null, $cancellation.Token).GetAwaiter().GetResult() }
    catch { $rejected = $_.Exception.ToString().Contains('OperationCanceledException') }
    $cancellation.Dispose()
    Assert-True ($rejected -and -not (Test-Path $cancelledOutput)) 'Annulation sans fichier de sortie.'
    $cancellation = [Threading.CancellationTokenSource]::new()
    $running = $converter.ConvertAsync($media, $cancelledOutput, $media.DefaultAudio, $media.DefaultSubtitle, $null, $cancellation.Token)
    Assert-True (-not $running.IsCompleted) 'Le processus FFmpeg doit etre en cours pour tester son annulation.'
    $cancellation.Cancel()
    $rejected = $false
    try { [void]$running.GetAwaiter().GetResult() }
    catch { $rejected = $_.Exception.ToString().Contains('OperationCanceledException') }
    $cancellation.Dispose()
    Assert-True ($rejected -and -not (Test-Path $cancelledOutput)) 'Annulation du processus en cours sans fichier de sortie.'
    Assert-True (@(Get-ChildItem $temporary -Force -Filter '.vftovo-*').Count -eq 0) 'Aucun fichier partiel restant.'
    Write-Host 'OK : protection des fichiers et annulation.'

    $simpleInput = Join-Path $temporary 'sans anglais ni sous-titres.mkv'
    & $FFmpeg -v error -nostdin -n -i $inputFile -map 0:v -map 0:a:0 -c copy $simpleInput
    if ($LASTEXITCODE -ne 0) { throw 'Creation du second film impossible.' }
    $simple = $converter.InspectAsync($simpleInput, $none).GetAwaiter().GetResult()
    Assert-True ($simple.DefaultAudio.IsFrench -and $null -eq $simple.DefaultSubtitle) 'Repli sur la piste existante sans inventer de sous-titres.'
    $simpleOutput = Join-Path $temporary 'sans sous-titres VO.mkv'
    [void]$converter.ConvertAsync($simple, $simpleOutput, $simple.DefaultAudio, $simple.DefaultSubtitle, $null, $none).GetAwaiter().GetResult()
    Assert-True (Test-Path $simpleOutput) 'La conversion sans sous-titres doit fonctionner.'
    Write-Host 'OK : absence de pistes anglaises et de sous-titres.'

    $dtsInput = Join-Path $temporary 'film DTS.mkv'
    & $FFmpeg -v error -nostdin -n -i $inputFile -f lavfi -i 'sine=frequency=660:duration=2:sample_rate=48000' `
        -map 0:v -map 0:a:0 -map 1:a -c:v copy -c:a:0 copy -c:a:1 dca -strict -2 -ac:a:1 2 `
        -metadata:s:a:1 language=eng -metadata:s:a:1 'title=ENG VO DTS 2.0' $dtsInput
    if ($LASTEXITCODE -ne 0) { throw 'Creation du film DTS impossible.' }
    $dts = $converter.InspectAsync($dtsInput, $none).GetAwaiter().GetResult()
    Assert-True ($dts.DefaultAudio.IsDts) 'Le film de test doit contenir une piste anglaise DTS.'
    $dtsOutput = Join-Path $temporary 'film DTS VO.mkv'
    [void]$converter.ConvertAsync($dts, $dtsOutput, $dts.DefaultAudio, $null, $null, $none).GetAwaiter().GetResult()
    $dtsAudio = @((Get-Media $dtsOutput).streams | Where-Object codec_type -eq audio)
    Assert-True ($dtsAudio[0].codec_name -eq 'ac3' -and $dtsAudio[0].channels -eq 2 -and $dtsAudio[0].tags.title -eq 'ENG VO AC3 2.0') 'Le DTS doit etre converti en AC3 avec un titre a jour.'
    Assert-True ($dtsAudio[1].codec_name -eq 'aac') 'Les pistes non DTS doivent etre copiees sans reencodage.'
    Write-Host 'OK : conversion DTS vers AC3.'

    $cliOutput = Join-Path $temporary 'appel avec arguments.mkv'
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSScriptRoot 'bin\Release\net10.0-windows\VfToVo.exe'))
    # Sans variables d'environnement ni PATH : l'executable doit utiliser le FFmpeg livre a cote de lui.
    [void]$start.Environment.Remove('VFTOVO_FFMPEG')
    [void]$start.Environment.Remove('VFTOVO_FFPROBE')
    $start.Environment['PATH'] = [Environment]::GetFolderPath('System')
    $start.ArgumentList.Add($inputFile)
    $start.ArgumentList.Add($cliOutput)
    $process = [Diagnostics.Process]::Start($start)
    $process.WaitForExit()
    Assert-True ($process.ExitCode -eq 0 -and (Test-Path $cliOutput)) 'L appel avec deux arguments doit fonctionner.'
    $process.Dispose()
    Write-Host 'OK : executable avec arguments, FFmpeg integre et noms contenant espaces/apostrophes.'
}
finally {
    $env:VFTOVO_FFMPEG = $previousFFmpeg
    $env:VFTOVO_FFPROBE = $previousFFprobe
    Remove-Item $temporary -Recurse -Force
}