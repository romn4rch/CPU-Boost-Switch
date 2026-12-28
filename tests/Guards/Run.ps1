param([switch] $NoRestore)
$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateTempSubdirectory('CBS-guards-').FullName
$games = [IO.Directory]::CreateDirectory("$root/games").FullName
$outside = [IO.Directory]::CreateDirectory("$root/outside").FullName
$link = Join-Path $games 'redirect'
try {
    New-Item -ItemType Junction -Path $link -Target $outside | Out-Null
    $options = @('run', '--project', "$PSScriptRoot/GuardTests.csproj", '-c', 'Release')
    if ($NoRestore) { $options += '--no-restore' }
    dotnet @options -- $root
    if ($LASTEXITCODE) { throw 'Guard tests failed' }
}
finally {
    if ([IO.Directory]::Exists($link)) { [IO.Directory]::Delete($link) }
    foreach ($folder in $games, $outside) {
        [IO.File]::Delete("$folder/game.exe")
        [IO.Directory]::Delete($folder)
    }
    [IO.File]::Delete("$root/import.json")
    [IO.Directory]::Delete($root)
}
