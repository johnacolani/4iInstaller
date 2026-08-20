$ErrorActionPreference = 'Stop'

$repo = 'johnacolani/4iInstaller'
$installDir = Join-Path $env:LOCALAPPDATA '4iInstaller\bin'
$exePath = Join-Path $installDir '4iinstaller.exe'

Write-Host 'Installing 4iInstaller...' -ForegroundColor Cyan

New-Item -ItemType Directory -Force -Path $installDir | Out-Null

$releaseApi = "https://api.github.com/repos/$repo/releases/latest"
try {
    $release = Invoke-RestMethod -Uri $releaseApi -Headers @{ 'User-Agent' = '4iInstaller' }
    $asset = $release.assets | Where-Object { $_.name -eq '4iinstaller.exe' } | Select-Object -First 1
    if (-not $asset) {
        throw 'Latest GitHub release does not contain 4iinstaller.exe.'
    }
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $exePath
}
catch {
    throw "Could not install 4iInstaller from the latest GitHub release. Publish a release containing 4iinstaller.exe first. Details: $($_.Exception.Message)"
}

$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$parts = @($userPath -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
if ($parts -notcontains $installDir) {
    $newPath = (($parts + $installDir) -join ';')
    [Environment]::SetEnvironmentVariable('Path', $newPath, 'User')
    Write-Host "Added to user PATH: $installDir" -ForegroundColor Green
}

if (($env:Path -split ';') -notcontains $installDir) {
    $env:Path = "$env:Path;$installDir"
}

Write-Host ''
Write-Host "Installed: $exePath" -ForegroundColor Green
Write-Host 'Open a new terminal and run:' -ForegroundColor Cyan
Write-Host '  4iinstaller version'
Write-Host '  4iinstaller doctor'
