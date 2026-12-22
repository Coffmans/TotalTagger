# Installs what build.ps1 made, starts it, and removes it again. Meant for a machine without TotalTagger, such as the build server.
$ErrorActionPreference = 'Stop'
$setup = Get-Item (Join-Path (Split-Path $PSScriptRoot) 'artifacts\*-setup.exe') | Select-Object -Last 1
$folder = Join-Path $env:LOCALAPPDATA 'Programs\TotalTagger'
if (Test-Path $folder) { throw "TotalTagger is already installed in $folder." }

$install = Start-Process $setup '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER' -Wait -PassThru
if ($install.ExitCode -ne 0) { throw "Installing failed with exit code $($install.ExitCode)." }
foreach ($file in 'TotalTagger.exe', 'fpcalc.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt') {
    if (-not (Test-Path (Join-Path $folder $file))) { throw "$file was not installed." }
}
if (-not (Get-ChildItem $folder -Recurse -Filter libvlc.dll)) { throw 'LibVLC was not installed.' }
if (-not (Test-Path (Join-Path ([Environment]::GetFolderPath('Programs')) 'TotalTagger.lnk'))) { throw 'The Start menu has no shortcut.' }

& (Join-Path $folder 'fpcalc.exe') -version
if ($LASTEXITCODE -ne 0) { throw 'fpcalc does not start.' }

$app = Start-Process (Join-Path $folder 'TotalTagger.exe') -PassThru
for ($i = 0; $i -lt 40 -and -not $app.HasExited -and $app.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 500; $app.Refresh() }
if ($app.HasExited) { throw "TotalTagger stopped with exit code $($app.ExitCode)." }
if ($app.MainWindowTitle -notlike '*TotalTagger*') { throw "TotalTagger shows no window. Title: '$($app.MainWindowTitle)'" }
"TotalTagger started: $($app.MainWindowTitle)"
Stop-Process $app
$app.WaitForExit()

$uninstall = Start-Process (Join-Path $folder 'unins000.exe') '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru
if ($uninstall.ExitCode -ne 0) { throw "Uninstalling failed with exit code $($uninstall.ExitCode)." }
for ($i = 0; $i -lt 20 -and (Test-Path $folder); $i++) { Start-Sleep -Milliseconds 500 }
if (Test-Path $folder) { throw "Uninstalling left files in $folder." }
