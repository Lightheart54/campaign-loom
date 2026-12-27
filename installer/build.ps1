# Builds the Windows installer into installer/output. It works in PowerShell on Windows, and in pwsh on Linux and Mac.
# Anything after the command goes to Velopack's "vpk pack", such as --signParams once there is a certificate.
#
# The package name and the channel have to stay the same for ever: an installed copy finds its updates by them.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$app = Join-Path $root 'app/CampaignLoom.csproj'
$built = Join-Path $PSScriptRoot 'build'
$output = Join-Path $PSScriptRoot 'output'

function Run($program) {
    & $program @args
    if ($LASTEXITCODE -ne 0) { throw "$program $($args[0]) failed." }
}

Push-Location $root
try {
    $version = ([xml](Get-Content $app -Raw)).SelectSingleNode('//Version').InnerText
    # Files of an earlier build would end up in the installer, and vpk refuses to make the same version twice.
    foreach ($old in $built, $output) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }
    Run dotnet publish $app -c Release -r win-x64 --self-contained -o $built
    # Without this script every page is blank. .NET has left it out before, without a warning.
    if (-not (Test-Path (Join-Path $built 'wwwroot/_framework/blazor.web.js'))) { throw 'blazor.web.js is missing from the build, so every page would be blank.' }
    # In a Windows program, 2 means that it has no console window, and 3 that it has one.
    $exe = [IO.File]::ReadAllBytes((Join-Path $built 'CampaignLoom.exe'))
    if ([BitConverter]::ToUInt16($exe, [BitConverter]::ToInt32($exe, 0x3c) + 92) -ne 2) { throw 'CampaignLoom.exe would open a console window.' }
    Run dotnet tool restore
    # Elsewhere, vpk has to be told that this is for Windows.
    [string[]]$for = if ([Environment]::OSVersion.Platform -eq 'Win32NT') { @() } else { '[win]' }
    Run dotnet vpk @for pack --packId CampaignLoom --packVersion $version --packDir $built --mainExe CampaignLoom.exe `
        --packTitle 'Campaign Loom' --packAuthors 'Cullen Sarles' --icon (Join-Path $PSScriptRoot 'campaign-loom.ico') `
        --runtime win10-x64 --channel win-x64 --noPortable --outputDir $output @args
    Write-Host "Campaign Loom $version is in $output"
}
finally { Pop-Location }
