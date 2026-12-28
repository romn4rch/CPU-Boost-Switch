# Exercise the actual release signer against temporary fixtures. No real signing credentials.
$ErrorActionPreference = 'Stop'
$dir = [IO.Directory]::CreateTempSubdirectory('cbs-test-').FullName
$rsa = [Security.Cryptography.RSA]::Create(3072)
$oldKey = $env:UPDATE_SIGNING_KEY
try {
    $publicKey = Join-Path $dir 'pin'
    [IO.File]::WriteAllText($publicKey, [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()))
    [IO.File]::WriteAllText("$dir/CPUBoostSwitch_Portable_4.0.0.exe", 'app')
    [IO.File]::WriteAllText("$dir/CPUBoostSwitch_Setup_4.0.0.exe", 'setup')
    $env:UPDATE_SIGNING_KEY = [Convert]::ToBase64String($rsa.ExportPkcs8PrivateKey())
    $unconfiguredPin = Join-Path $dir 'unconfigured-pin'
    [IO.File]::WriteAllText($unconfiguredPin, 'UNCONFIGURED')
    $rejected = $false
    try {
        & "$PSScriptRoot/../../tools/Sign-Release.ps1" -Version 4.0.0 -Directory $dir -PublicKey $unconfiguredPin
    }
    catch { $rejected = $true }
    if (!$rejected -or [IO.File]::Exists("$dir/SHA256SUMS.txt")) {
        throw 'Signer accepted an unconfigured release key.'
    }
    & "$PSScriptRoot/../../tools/Sign-Release.ps1" -Version 4.0.0 -Directory $dir -PublicKey $publicKey
    $env:UPDATE_SIGNING_KEY = $null
    dotnet run --project "$PSScriptRoot/Updater.csproj" -c Release -- $dir
    if ($LASTEXITCODE) { throw 'Updater tests failed' }
}
finally {
    $env:UPDATE_SIGNING_KEY = $oldKey
    $rsa.Dispose()
    foreach ($file in [IO.Directory]::GetFiles($dir)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($dir)
}
