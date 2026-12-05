<#
.SYNOPSIS
    Lance VF to VO (fenetre) ou convertit directement un film.
.EXAMPLE
    .\vftovo.ps1                                   # Fenetre avec le dernier film telecharge
    .\vftovo.ps1 'D:\Films\film.mkv'               # Fenetre avec ce film
    .\vftovo.ps1 'D:\Films\film.mkv' 'D:\Films\film.VO.mkv'  # Conversion directe
#>
param([string]$InputVideo, [string]$OutputVideo)

$application = Join-Path $PSScriptRoot 'app\VfToVo.exe'

if ($OutputVideo -and -not $InputVideo) {
    Write-Error 'Indiquez aussi le film source.'
    return
}

if (-not (Test-Path -LiteralPath $application)) {
    & dotnet publish (Join-Path $PSScriptRoot 'VfToVo.csproj') -c Release -o (Join-Path $PSScriptRoot 'app') --nologo
    if ($LASTEXITCODE -ne 0) {
        Write-Error 'Impossible de compiler VF to VO.'
        return
    }
}

$start = [System.Diagnostics.ProcessStartInfo]::new($application)
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
if ($InputVideo) {
    $start.ArgumentList.Add($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InputVideo))
}
if ($OutputVideo) {
    $start.ArgumentList.Add($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputVideo))
    $start.RedirectStandardError = $true
}
$process = [System.Diagnostics.Process]::Start($start)
try {
    if ($OutputVideo) {
        $conversionError = $process.StandardError.ReadToEnd()
        $process.WaitForExit()
        $global:LASTEXITCODE = $process.ExitCode
        if ($process.ExitCode -ne 0) { Write-Error "Conversion impossible : $conversionError" }
        else { Write-Host "Conversion terminee : $OutputVideo" }
    }
}
finally {
    $process.Dispose()
}
