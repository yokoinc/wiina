# Compile publish\wiina-vst.exe, le programme qui ouvre les plugins VST3. Il faut Visual Studio (ou ses Build Tools)
# avec « Développement Desktop en C++ », et git. Le kit VST3 de Steinberg est téléchargé la première fois.
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$sdk = Join-Path $root 'third_party\vst3sdk'
$tag = 'v3.8.1_build_84'

if (@('public.sdk\source', 'pluginterfaces\base', 'base\source') | Where-Object { -not (Test-Path "$sdk\$_") }) {
    if (-not (Test-Path "$sdk\.git")) {
        git clone --quiet --depth 1 --branch $tag https://github.com/steinbergmedia/vst3sdk.git $sdk
        if ($LASTEXITCODE -ne 0) { throw 'Le téléchargement du kit VST3 a échoué.' }
    }
    git -C $sdk submodule update --quiet --init --depth 1 base pluginterfaces public.sdk
    if ($LASTEXITCODE -ne 0) { throw 'Le téléchargement du kit VST3 a échoué.' }
}

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = if (Test-Path $vswhere) { & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath }
if (-not $vs) { throw 'Visual Studio avec le développement Desktop en C++ est introuvable.' }

$objects = Join-Path $PSScriptRoot 'obj'
New-Item -ItemType Directory -Force $objects, (Join-Path $root 'publish') | Out-Null
$sources = @("$PSScriptRoot\wiina-vst.cpp") + (@(
    'public.sdk\source\vst\hosting\module.cpp', 'public.sdk\source\vst\hosting\module_win32.cpp',
    'public.sdk\source\vst\hosting\hostclasses.cpp', 'public.sdk\source\vst\hosting\plugprovider.cpp',
    'public.sdk\source\vst\hosting\connectionproxy.cpp', 'public.sdk\source\vst\hosting\parameterchanges.cpp',
    'public.sdk\source\vst\hosting\eventlist.cpp', 'public.sdk\source\vst\hosting\processdata.cpp',
    'public.sdk\source\vst\hosting\pluginterfacesupport.cpp', 'public.sdk\source\vst\utility\stringconvert.cpp',
    'public.sdk\source\common\commonstringconvert.cpp', 'public.sdk\source\common\threadchecker_win32.cpp',
    'public.sdk\source\common\memorystream.cpp', 'public.sdk\source\vst\vstinitiids.cpp',
    'pluginterfaces\base\coreiids.cpp', 'pluginterfaces\base\funknown.cpp', 'base\source\fobject.cpp',
    'base\source\fdebug.cpp', 'base\source\updatehandler.cpp', 'base\thread\source\flock.cpp'
) | ForEach-Object { "$sdk\$_" })

# /MT : rien d'autre à installer sur le PC.
# NDEBUG : sinon les contrôles du kit laissent dans le programme le chemin des sources, donc le nom de l'utilisateur.
$options = @('/nologo', '/std:c++17', '/EHsc', '/O2', '/MT', '/MP', '/utf-8', '/DUNICODE', '/D_UNICODE', '/DRELEASE=1', '/DNDEBUG', '/DNOMINMAX',
    '/D_CRT_SECURE_NO_WARNINGS', "/I`"$sdk`"", "/Fo`"$objects\\`"", "/Fe`"$root\publish\wiina-vst.exe`"")
$libraries = 'ole32.lib', 'user32.lib', 'shell32.lib', 'advapi32.lib', 'gdi32.lib', "`"$objects\wiina-vst.res`""
$batch = @(
    '@echo off', 'chcp 65001 >nul',
    "set PATH=%PATH%;$(Split-Path $vswhere)",
    "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul",
    "rc /nologo /fo `"$objects\wiina-vst.res`" `"$PSScriptRoot\wiina-vst.rc`" || exit /b 1",
    "cl @`"$objects\cl.txt`" /link /SUBSYSTEM:WINDOWS /ENTRY:mainCRTStartup || exit /b 1"
)
$utf8 = New-Object System.Text.UTF8Encoding $true
[IO.File]::WriteAllLines("$objects\cl.txt", $options + ($sources | ForEach-Object { "`"$_`"" }) +
    $libraries, $utf8)
[IO.File]::WriteAllLines("$objects\build.cmd", $batch, (New-Object System.Text.UTF8Encoding $false))
& cmd.exe /c "`"$objects\build.cmd`""
if ($LASTEXITCODE -ne 0) { throw 'La compilation de wiina-vst.exe a échoué.' }
Get-Item "$root\publish\wiina-vst.exe" | Select-Object Name, Length
