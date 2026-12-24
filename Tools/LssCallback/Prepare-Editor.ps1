# Prepare the local callback bridge for Play Mode. No Unity Player build is required.
param([switch]$Unregister)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$output = Join-Path $root 'Library/LssEditorBridge'
$launcher = Join-Path $output 'DiceboundLauncher.exe'

if ($Unregister) {
    if (Test-Path -LiteralPath $launcher) {
        $process = Start-Process -FilePath $launcher -ArgumentList '--dicebound-lss-unregister' -WindowStyle Hidden -Wait -PassThru
        exit $process.ExitCode
    }
    exit 0
}

dotnet build (Join-Path $root 'Tools/DesktopUpdater/DiceboundLauncher.csproj') --configuration Release --output $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host 'LSS callback bridge is ready. Open the LSS page in Unity Play Mode.'
