# Fabrique dist\wiina-<version>-setup.exe. La version vient de IinaWindows.csproj.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$app = Join-Path $root 'dist\app'
$mpv = Join-Path $root 'publish\libmpv-2.dll'
if (-not (Test-Path $mpv)) { throw "libmpv-2.dll introuvable : $mpv (voir README.md)" }

& (Join-Path $root 'src\VstHost\build.ps1')   # publish\wiina-vst.exe

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
# .NET est inclus : rien d'autre à installer sur le PC.
dotnet publish (Join-Path $root 'src\IinaWindows') -c Release -r win-x64 --self-contained true -p:DebugType=none -o $app
if ($LASTEXITCODE -ne 0) { throw 'La publication a échoué.' }
Copy-Item $mpv, (Join-Path $root 'publish\wiina-vst.exe') $app -Force

# Licences de wiina et des composants redistribués.
$licences = New-Item -ItemType Directory -Force "$app\licences"
Copy-Item "$root\LICENSE" "$licences\wiina-LICENSE.txt"
Copy-Item "$root\THIRD-PARTY.md" $licences
Copy-Item "$PSScriptRoot\licences\*" $licences
Copy-Item "$root\third_party\vst3sdk\LICENSE.txt" "$licences\vst3sdk-LICENSE.txt"
# Celles de .NET viennent du paquet qui a servi à la publication.
$net = (Get-Content "$app\wiina.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks |
    Where-Object name -eq 'Microsoft.NETCore.App'
$packages = (dotnet nuget locals global-packages --list) -replace '^[^:]*:\s*', ''
$pack = Join-Path $packages "microsoft.netcore.app.runtime.win-x64\$($net.version)"
Copy-Item "$pack\LICENSE.TXT" "$licences\dotnet-LICENSE.txt"
Copy-Item "$pack\THIRD-PARTY-NOTICES.TXT" "$licences\dotnet-ThirdPartyNotices.txt"

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 est introuvable (winget install JRSoftware.InnoSetup).' }
& $iscc /Qp (Join-Path $PSScriptRoot 'wiina.iss')
if ($LASTEXITCODE -ne 0) { throw 'La compilation de l''installeur a échoué.' }
Get-Item (Join-Path $root 'dist\*-setup.exe') | Select-Object Name, Length
