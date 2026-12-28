# PowerShell 7+. Sign exactly the two final win-x64 files consumed by UpdateService.
param(
    [Parameter(Mandatory)][string] $Version,
    [string] $Directory = 'release',
    [string] $PublicKey = "$PSScriptRoot/../wpf/ReleaseKey.txt"
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$' -or ([version]$Version).ToString() -cne $Version) {
    throw 'Expected a canonical three-part release version.'
}
if (!$env:UPDATE_SIGNING_KEY) { throw 'Missing UPDATE_SIGNING_KEY.' }
$rsa = [Security.Cryptography.RSA]::Create()
try {
    $key = [Convert]::FromBase64String($env:UPDATE_SIGNING_KEY)
    $consumed = 0
    $rsa.ImportPkcs8PrivateKey($key, [ref]$consumed)
    if ($consumed -ne $key.Length -or $rsa.KeySize -lt 3072 -or
        [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()) -cne [IO.File]::ReadAllText($PublicKey).Trim()) {
        throw 'Signing key does not match the pinned RSA public key or is too small.'
    }
    $lines = foreach ($kind in 'Portable','Setup') {
        $name = "CPUBoostSwitch_$($kind)_$Version.exe"
        $hash = (Get-FileHash -LiteralPath (Join-Path $Directory $name) -Algorithm SHA256).Hash
        '{0}  {1}' -f $hash.ToLowerInvariant(), $name
    }
    $bytes = [Text.Encoding]::ASCII.GetBytes(($lines -join "`n") + "`n")
    $signature = $rsa.SignData($bytes, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.RSASignaturePadding]::Pss)
    $path = Join-Path (Resolve-Path -LiteralPath $Directory).Path 'SHA256SUMS.txt'
    [IO.File]::WriteAllBytes($path, $bytes)
    [IO.File]::WriteAllBytes("$path.sig", $signature)
}
finally {
    if ($key) { [Array]::Clear($key, 0, $key.Length) }
    $rsa.Dispose()
}
