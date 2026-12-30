# Compares every translation with en.json: missing or unknown keys, and {0} placeholders. Exit code 1 on errors.
$ErrorActionPreference = 'Stop'
$folder = Join-Path (Split-Path $PSScriptRoot) 'src\IinaWindows\Localization'

function Read-Texts($path) {
    $texts = New-Object 'System.Collections.Generic.Dictionary[string,string]'
    # wiina's JSON reader is stricter than PowerShell's: valid UTF-8, one "key": "text" per line.
    $utf8 = New-Object Text.UTF8Encoding($false, $true)
    try { $content = $utf8.GetString([IO.File]::ReadAllBytes($path)).TrimStart([char]0xFEFF) }
    catch { throw 'not saved as UTF-8' }
    $number = 0
    foreach ($line in $content -split '\r?\n') {
        $number++
        if ($line.Trim() -notin '', '{', '}' -and $line -notmatch '^\s*"(\\.|[^"\\\x00-\x1f])*"\s*:\s*"(\\.|[^"\\\x00-\x1f])*"\s*,?\s*$') {
            throw "line $number is not of the form ""key"": ""text"","
        }
    }
    if ($content -match ',\s*\}\s*$') { throw 'the last text must not end with a comma' }
    try { $json = $content | ConvertFrom-Json }
    catch { throw 'a comma or a brace is missing, or a key appears twice' }
    foreach ($p in $json.PSObject.Properties) { $texts[$p.Name] = [string]$p.Value }
    return $texts
}

function Get-Placeholders($text) {
    return (([regex]::Matches($text, '\{\d+\}') | ForEach-Object { $_.Value } | Sort-Object -Unique) -join ' ')
}

$codes = [Globalization.CultureInfo]::GetCultures('AllCultures') | ForEach-Object { $_.Name }
$english = Read-Texts (Join-Path $folder 'en.json')
$errors = 0

foreach ($file in Get-ChildItem $folder -Filter *.json | Where-Object Name -ne 'en.json') {
    Write-Host "$($file.Name)"
    if ($codes -cnotcontains $file.BaseName) {
        Write-Host "  ERROR  '$($file.BaseName)' is not a language code (examples: es, de, pt-BR)"; $errors++
    }
    try { $texts = Read-Texts $file.FullName }
    catch { Write-Host "  ERROR  invalid JSON: $($_.Exception.Message)"; $errors++; continue }

    $done = 0
    foreach ($key in $english.Keys) {
        if (-not $texts.ContainsKey($key)) { Write-Host "  missing (shown in English): $key"; continue }
        $done++
        $wanted = Get-Placeholders $english[$key]
        $found = Get-Placeholders $texts[$key]
        # Braces other than {0} would also break the text.
        $rest = $texts[$key] -replace '\{\d+\}', ''
        if ($wanted -ne $found -or ($wanted -and $rest -match '[{}]')) {
            Write-Host "  ERROR  $key : expected '$wanted', found '$found'"; $errors++
        }
        if (-not $texts[$key].Trim()) { Write-Host "  ERROR  $key : empty"; $errors++ }
    }
    foreach ($key in $texts.Keys) {
        if (-not $english.ContainsKey($key)) { Write-Host "  ERROR  unknown key: $key"; $errors++ }
    }
    Write-Host "  $done / $($english.Count) texts"
}

if ($errors) { Write-Host "$errors error(s)"; exit 1 }
Write-Host 'OK'
