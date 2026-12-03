param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z')]
    [string]$Version,
    [Parameter(Mandatory)]
    [string]$UnityPath
)

$ErrorActionPreference = 'Stop'
$UnityPath = (Resolve-Path -LiteralPath $UnityPath).Path
$runDirectory = Join-Path $PSScriptRoot "Builds/$Version/Web-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
$webDirectory = Join-Path $runDirectory 'Web'
$logPath = Join-Path $runDirectory 'unity-web-build.log'
New-Item -ItemType Directory -Path $runDirectory | Out-Null
$arguments = "-batchmode -quit -projectPath `"$PSScriptRoot`" -buildTarget WebGL " +
    "-executeMethod DiceboundReleaseBuild.BuildWebGL -diceboundVersion $Version " +
    "-diceboundOutput `"$webDirectory`" -logFile `"$logPath`""
$process = Start-Process -FilePath $UnityPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
$process.WaitForExit()
if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $webDirectory 'index.html'))) {
    throw "Web build failed ($($process.ExitCode)). See $logPath."
}
$shipEntries = @(Get-ChildItem -LiteralPath $webDirectory | Where-Object Name -NotLike '*_BurstDebugInformation_DoNotShip')
$shipFiles = foreach ($entry in $shipEntries) {
    if ($entry.PSIsContainer) { Get-ChildItem -LiteralPath $entry.FullName -Recurse -File }
    else { $entry }
}
$largeFiles = @($shipFiles | Where-Object Length -GT 25MB)
if ($largeFiles.Count -gt 0) {
    throw "Cloudflare Pages file limit exceeded (25 MiB): $($largeFiles.FullName -join ', ')"
}
$manifest = Get-Content -LiteralPath (Join-Path $webDirectory 'version.json') -Raw | ConvertFrom-Json
if ($manifest.version -ne $Version) { throw 'Web build version mismatch.' }
$archive = Join-Path $runDirectory "Dicebound-Web-$Version.zip"
Compress-Archive -LiteralPath $shipEntries.FullName -DestinationPath $archive
Write-Output $archive
