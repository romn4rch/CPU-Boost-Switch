# Signing CPU Boost Switch updates

## First release

1. In GitHub Settings → Environments create `release-signing`. Allow only
   protected `main` and protected release tags (`v*`). Restrict tag creation and
   updates with rulesets. Require review before signing. Review the exact commit,
   including the release workflow, signer, pinned key and build inputs.
2. Generate an RSA key (3072 bits or larger) on a trusted machine. Keep an
   encrypted offline backup. The public file is Base64 DER SubjectPublicKeyInfo.
   The environment secret `UPDATE_SIGNING_KEY` is Base64 DER PKCS#8, without PEM
   headers or a passphrase. Never store the private key in the checkout, logs or
   workflow artifacts.
3. Replace `UNCONFIGURED` in `wpf/ReleaseKey.txt` with the public value and commit
   that file through review. The application embeds it at build time.
   The signing step checks the public key against the private key and fails on a
   missing or mismatched key. Test jobs use ephemeral keys and no release secrets.
4. Ship the first trusted build through a verified manual installation. Confirm
   its digest through an independent trusted channel. Clients through 3.3.0 do
   not authenticate the signature. Distribute a new pin through an already
   trusted release before retiring the old key, or bootstrap again manually.

Example for PowerShell 7 with an authenticated GitHub CLI, run from the repo
root. Create and protect the environment first. The example loads an existing
encrypted PKCS#8 PEM from outside the repository and passes the secret on stdin.
Use `openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -aes-256-cbc -out <private-path>`
to create that encrypted PEM once.

```powershell
$rsa = [Security.Cryptography.RSA]::Create()
try {
    $pem = [IO.File]::ReadAllText((Read-Host 'Absolute path to encrypted private PEM'))
    $rsa.ImportFromEncryptedPem($pem, (Read-Host 'PEM password' -MaskInput))
    [IO.File]::WriteAllText("$PWD/wpf/ReleaseKey.txt", [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()))
    [Convert]::ToBase64String($rsa.ExportPkcs8PrivateKey()) |
        gh secret set UPDATE_SIGNING_KEY --env release-signing --repo romn4rch/CPU-Boost-Switch
    if ($LASTEXITCODE) { throw 'Secret upload failed' }
} finally { $rsa.Dispose() }
```

## Protocol and recovery

The build job publishes two win-x64 files to the signing job on a separate
runner. Only the signer step receives the secret. The signature covers the exact
ASCII bytes of `SHA256SUMS.txt` (portable first, then setup, two spaces after
each digest, LF after each row). The signing algorithm is RSA-PSS with SHA-256.
This authenticates the release manifest. Windows Authenticode and SmartScreen
reputation are separate. Never overwrite an existing release. Publish a higher
three-part version for fixes.

The updater checks the signed names and versions, rejects unsafe paths, then
runs a copy of the current single-file app in a protected, same-volume staging
directory. A second verification happens after the old app exits. The installer
must install the exact same executable as the portable build. The worker checks
the exit code, file digest, file version and first WPF render before reporting
completion. Keep the readiness handshake compatible across releases.

* Portable — previous.exe is kept until the new window renders. If startup fails
  immediately, the worker restores the previous file. If startup is uncertain,
  close the application before manually restoring the backup at the reported path.
* Installer — on failure check the installer result and actual installed version.
  If necessary, reinstall a verified previous Setup after backing up settings.
  A single-file rollback cannot restore Inno Setup registration.
* Staging — the running worker and empty staging directory are scheduled for
  removal at reboot. After a failed apply, the dialog gives the location of
  `update-error.txt` if it could be written. Failed rollback backups must be
  recovered manually.

## Windows acceptance

Run `./tests/Updater/Run.ps1`. It runs the production signer and real file
operations. Setup and application startup are simulated. Before release, use
a disposable Windows VM with two signed versions. Check the installer in Program
Files and portable in a protected folder. Check rejection under a writable
folder and a junction, UAC cancellation, a held executable, a bad signature,
failed Setup, first-start failure and restoration. Confirm that the old process
exits before replacement and that an update never reports success for an old EXE.
