param([ValidateSet('Auto', 'Standard', 'Administrator')] [string] $ExpectRole = 'Auto',
      [switch] $NoRestore)
$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateTempSubdirectory('CBS-Windows-')
$real = Join-Path $root.FullName 'real'
$links = Join-Path $root.FullName 'links'
$junction = Join-Path $root.FullName 'junction'
try {
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.WindowsIdentity]::GetCurrent().User, 'FullControl',
        'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    foreach ($path in $real,$links) {
        [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($path), $acl)
    }
    $sentinel = Join-Path $real 'crash.log'
    [IO.File]::WriteAllText($sentinel, 'sentinel')
    New-Item -ItemType HardLink -Path (Join-Path $links 'crash.log') -Target $sentinel | Out-Null
    New-Item -ItemType Junction -Path $junction -Target $real | Out-Null
    $options = @('run', '--project', "$PSScriptRoot/WindowsBoundaryTests.csproj", '-c', 'Release')
    if ($NoRestore) { $options += '--no-restore' }
    $options += @('--', $root.FullName, $ExpectRole)
    dotnet @options
    if ($LASTEXITCODE) { throw 'Windows boundary tests failed' }
}
finally {
    if ([IO.Directory]::Exists($junction)) { [IO.Directory]::Delete($junction) }
    foreach ($leaf in 'links','real','private','restricted') {
        $path = Join-Path $root.FullName $leaf
        if ([IO.Directory]::Exists($path)) {
            $log = Join-Path $path 'crash.log'
            if ([IO.File]::Exists($log)) { [IO.File]::Delete($log) }
            [IO.Directory]::Delete($path)
        }
    }
    foreach ($leaf in 'powercfg.exe','winget.exe') { [IO.File]::Delete((Join-Path $root.FullName $leaf)) }
    $root.Delete()
}
