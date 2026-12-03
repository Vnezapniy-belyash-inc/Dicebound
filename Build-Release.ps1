param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z')]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$UnityPath,

    [string]$UpdateSource = 'https://github.com/Vnezapniy-belyash-inc/Dicebound'
)

$ErrorActionPreference = 'Stop'
$UnityPath = (Resolve-Path -LiteralPath $UnityPath).Path
if ($UpdateSource -notmatch '^https://[^\s";]+$') {
    $UpdateSource = (Resolve-Path -LiteralPath $UpdateSource).Path
    if (-not (Test-Path -LiteralPath $UpdateSource -PathType Container)) {
        throw 'UpdateSource must be an HTTPS URL or a local update feed directory.'
    }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    $target = Join-Path $PSScriptRoot "Builds/$Version/$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
    $player = Join-Path $target 'Windows-x64'
    $release = Join-Path $target 'Release'
    $log = Join-Path $target 'unity-build.log'
    $project = Join-Path $PSScriptRoot 'Tools/DesktopUpdater/DiceboundLauncher.csproj'
    [xml]$launcherProject = Get-Content -LiteralPath $project
    $velopackVersion = $launcherProject.Project.ItemGroup.PackageReference.Version
    $tools = Join-Path $PSScriptRoot "Builds/.tools/velopack-$velopackVersion"
    $vpk = Join-Path $tools 'vpk.exe'

    if (-not (Test-Path -LiteralPath $vpk)) {
        dotnet tool install vpk --version $velopackVersion --tool-path $tools
        if ($LASTEXITCODE -ne 0) { throw 'Unable to install the Velopack CLI.' }
    }

    New-Item -ItemType Directory -Path $target | Out-Null
    $unityArgs = "-batchmode -quit -projectPath `"$PSScriptRoot`" " +
        '-executeMethod DiceboundReleaseBuild.BuildWindows ' +
        "-diceboundVersion $Version -diceboundOutput `"$player\Dicebound.exe`" -logFile `"$log`""
    $build = Start-Process -FilePath $UnityPath -ArgumentList $unityArgs -WindowStyle Hidden -PassThru
    $build.WaitForExit()
    if ($build.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $player 'Dicebound.exe'))) {
        throw "Unity build failed ($($build.ExitCode)). See $log. Close the Editor for this project before running a batch build."
    }

    dotnet publish $project -c Release -r win-x64 --self-contained -o $player "-p:DiceboundUpdateSource=$UpdateSource"
    if ($LASTEXITCODE -ne 0) { throw 'Unable to build the Dicebound launcher.' }

    & $vpk --skip-updates pack --packId Dicebound --packTitle Dicebound --packVersion $Version `
        --packDir $player --mainExe DiceboundLauncher.exe --runtime win-x64 --outputDir $release
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $release 'releases.win.json'))) {
        throw 'Velopack did not produce an update feed.'
    }

    $setupName = 'Dicebound-win-Setup.exe'
    $rawSetup = Join-Path $release $setupName
    $installer = Join-Path $PSScriptRoot 'Tools/DesktopInstaller/DiceboundSetup.csproj'
    $installerOutput = Join-Path $target 'Installer'
    dotnet publish $installer -c Release -r win-x64 --self-contained -o $installerOutput "-p:VelopackSetupPath=$rawSetup"
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $installerOutput $setupName))) {
        throw 'Unable to build the Dicebound installer with folder selection.'
    }
    Copy-Item -LiteralPath (Join-Path $installerOutput $setupName) -Destination $rawSetup -Force

    Get-ChildItem -LiteralPath $release -File | Select-Object -ExpandProperty FullName
}
finally {
    Pop-Location
}
