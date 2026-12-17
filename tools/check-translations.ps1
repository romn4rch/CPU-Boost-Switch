# Checks that every English source string used in the code (Loc.T("...") and the XAML table in Loc.cs)
# has a translation in each wpf/Localization/Strings.<culture>.json, and that placeholders such as
# {0} or {1:0.0} match. Run locally: pwsh tools/check-translations.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$wpf = Join-Path $root 'wpf'

function Unescape([string] $value) {
    [regex]::Replace($value, '\\(.)', {
        param($match)
        switch -CaseSensitive ($match.Groups[1].Value) {
            'n' { "`n" }
            'r' { "`r" }
            't' { "`t" }
            default { $match.Groups[1].Value }
        }
    })
}

$keys = [System.Collections.Generic.List[string]]::new()
foreach ($file in Get-ChildItem $wpf -Filter *.cs) {
    $text = Get-Content $file.FullName -Raw -Encoding UTF8
    foreach ($match in [regex]::Matches($text, '(?<![\w.])(?:Loc\.)?T\(\s*"((?:[^"\\]|\\.)*)"')) {
        $keys.Add((Unescape $match.Groups[1].Value))
    }
    if ($file.Name -eq 'Loc.cs') {
        foreach ($match in [regex]::Matches($text, '\] = "((?:[^"\\]|\\.)*)",')) {
            $keys.Add((Unescape $match.Groups[1].Value))
        }
    }
}
$unique = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
foreach ($key in $keys) { [void]$unique.Add($key) }
Write-Host "Source strings in code: $($unique.Count)"

$placeholder = '\{\d+(?::[^}]*)?\}'
function Placeholders([string] $value) {
    (@([regex]::Matches($value, $placeholder) | ForEach-Object Value) | Sort-Object -CaseSensitive) -join '|'
}

$failed = $false
foreach ($json in Get-ChildItem (Join-Path $wpf 'Localization') -Filter 'Strings.*.json') {
    try {
        $data = Get-Content $json.FullName -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
    }
    catch {
        Write-Host "::error file=$($json.Name)::Invalid JSON: $($_.Exception.Message)"
        $failed = $true
        continue
    }
    $strings = $data['strings']
    if ($null -eq $strings) {
        Write-Host "::error file=$($json.Name)::The ""strings"" object is missing"
        $failed = $true
        continue
    }

    $missing = @($unique | Where-Object { -not $strings.ContainsKey($_) })
    $broken = @($unique | Where-Object { $strings.ContainsKey($_) -and $strings[$_] -and ((Placeholders $_) -cne (Placeholders $strings[$_])) })
    $unused = @($strings.Keys | Where-Object { -not $unique.Contains($_) })

    foreach ($key in $missing) { Write-Host "::error file=$($json.Name)::Missing translation: $key" }
    foreach ($key in $broken) { Write-Host "::error file=$($json.Name)::Placeholders differ: $key" }
    foreach ($key in $unused) { Write-Host "::warning file=$($json.Name)::Unused key: $key" }
    Write-Host "$($json.Name): $($strings.Count) strings, missing $($missing.Count), placeholder errors $($broken.Count), unused $($unused.Count)"
    if ($missing.Count -gt 0 -or $broken.Count -gt 0) { $failed = $true }
}

if ($failed) { exit 1 }
Write-Host 'Translations OK'
