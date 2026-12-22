# Builds the Windows installer in artifacts\. Needs Inno Setup 6 (https://jrsoftware.org/isinfo.php).
# Set ACOUSTID_KEY to the app's AcoustID key to include it.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$files = Join-Path $artifacts 'TotalTagger'
$project = Join-Path $root 'src\TotalTagger\TotalTagger.csproj'

function Invoke-Checked([scriptblock] $command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "This failed with exit code ${LASTEXITCODE}: $command" }
}

if (Test-Path $files) { Remove-Item $files -Recurse }
Invoke-Checked { dotnet publish $project -c Release -r win-x64 --self-contained -o $files -p:DebugType=none "-p:AcoustIdKey=$env:ACOUSTID_KEY" }

# Chromaprint's fpcalc, which recognizes songs by their sound.
$name = 'chromaprint-fpcalc-1.6.0-windows-x86_64'
$zip = Join-Path $artifacts "$name.zip"
if (-not (Test-Path $zip)) {
    Invoke-WebRequest "https://github.com/acoustid/chromaprint/releases/download/v1.6.0/$name.zip" -OutFile $zip
}
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne '30179d3d0dc4cc92f1a0995c1a2e523fb4867724c2ee6a6ceae474f8e4d6937a') {
    Remove-Item $zip
    throw 'The downloaded fpcalc is not the expected file.'
}
Expand-Archive $zip $artifacts -Force
Copy-Item (Join-Path $artifacts "$name\fpcalc.exe") $files
Copy-Item (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt') $files
Copy-Item (Join-Path $root 'LICENSE.txt') $files

$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is not installed.' }
$version = (dotnet msbuild $project -getProperty:Version).Trim()
Invoke-Checked { & $iscc /Qp "/DVersion=$version" "/DFiles=$files" "/DOutput=$artifacts" (Join-Path $PSScriptRoot 'TotalTagger.iss') }
Get-Item (Join-Path $artifacts "TotalTagger-$version-setup.exe")
