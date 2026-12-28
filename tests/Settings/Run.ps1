$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateTempSubdirectory('CBS-path-').FullName
$target = [IO.Directory]::CreateDirectory("$root/real").FullName
$link = Join-Path $root 'junction'
try {
    New-Item -ItemType Junction -Path $link -Target $target | Out-Null
    $env:CBS_TEST_JUNCTION = $link
    dotnet run --project "$PSScriptRoot/SettingsTests.csproj" -c Release @args
    if ($LASTEXITCODE) { throw 'Settings tests failed' }
    if ([IO.Directory]::GetFileSystemEntries($target).Length) { throw 'Junction target was modified' }
}
finally {
    $env:CBS_TEST_JUNCTION = $null
    if ([IO.Directory]::Exists($link)) { [IO.Directory]::Delete($link) }
    [IO.Directory]::Delete($target)
    [IO.Directory]::Delete($root)
}
