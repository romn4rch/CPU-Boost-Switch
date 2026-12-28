using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using CPUBoostSwitch;

var root = args.Single();
string PathFor(string name) => Path.Combine(root, name);
var pin = File.ReadAllText(PathFor("pin"));
var sums = File.ReadAllBytes(PathFor("SHA256SUMS.txt"));
var signature = File.ReadAllBytes(PathFor("SHA256SUMS.txt.sig"));
var version = new Version(4, 0, 0);
var current = new Version(3, 3, 0);
var manifest = ReleaseManifest.Verify(current, version, sums, signature, pin);

static void Assert(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

var edited = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(sums)
    .Replace(manifest.PortableHash.ToLowerInvariant(), Convert.ToHexString(SHA256.HashData("other"u8)).ToLowerInvariant()));
Reject<CryptographicException>(() => ReleaseManifest.Verify(current, version, edited, signature, pin));
Reject<CryptographicException>(() => ReleaseManifest.Verify(current, version, sums, [], pin));
Reject<InvalidDataException>(() => ReleaseManifest.Verify(version, version, sums, signature, pin));
Reject<InvalidDataException>(() => ReleaseManifest.Verify(current, new Version(4, 0, 1), sums, signature, pin));
using (var other = RSA.Create(3072))
{
    var foreign = Convert.ToBase64String(other.ExportSubjectPublicKeyInfo());
    Reject<CryptographicException>(() => ReleaseManifest.Verify(current, version, sums, signature, foreign));
    var duplicate = sums.Concat(sums).ToArray();
    var signed = other.SignData(duplicate, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    Reject<InvalidDataException>(() => ReleaseManifest.Verify(current, version, duplicate, signed, foreign));
}

var acl = UpdateStorage.PrivateAcl();
Assert(UpdateStorage.Protected(acl, false), "Private ACL rejected.");
acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
    FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Allow));
Assert(!UpdateStorage.Protected(acl, true), "Parent allows deletion.");
var unsafeAcl = UpdateStorage.PrivateAcl();
unsafeAcl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null));
Assert(!UpdateStorage.Protected(unsafeAcl, false), "Untrusted owner accepted.");
Console.WriteLine("PASS signature, manifest scope, downgrade and ACL policy");

var target = PathFor("target.exe");
var payload = PathFor("payload.exe");
var backup = PathFor("previous.exe");
foreach (bool installed in new[] { false, true })
{
    var kind = installed ? "installer" : "portable";
    foreach (var scenario in new[] { "success", "timeout", "swapped", "changed manifest", "locked", "early exit" }
             .Concat(installed ? ["setup error", "wrong image"] : new[] { "no confirmation" }))
    {
        File.WriteAllText(target, "old");
        File.WriteAllText(payload, scenario == "swapped" ? "other" : installed ? "setup" : "app");
        var starts = 0;
        var setups = 0;
        int Install()
        {
            setups++;
            Reject<IOException>(() => File.WriteAllText(payload, "changed"));
            if (scenario == "setup error") return 5;
            if (scenario != "wrong image") File.WriteAllText(target, "app");
            return 0;
        }
        void Start()
        {
            starts++;
            Assert(File.ReadAllText(target) == "app", "Starting a stale image.");
            Reject<IOException>(() => File.WriteAllText(target, "changed"));
            if (scenario == "early exit") throw new IOException("Simulated crash.");
            if (scenario == "no confirmation") throw new TimeoutException();
        }
        void Apply() => UpdateTransaction.Apply(target, payload, backup, installed, () => scenario != "timeout",
            () => scenario == "changed manifest" ? ReleaseManifest.Verify(current, version, edited, signature, pin) : manifest,
            Install, Start);

        using (scenario == "locked" ? File.OpenRead(target) : null)
        {
            switch (scenario)
            {
                case "success": Apply(); break;
                case "timeout": Reject<TimeoutException>(Apply); break;
                case "changed manifest": Reject<CryptographicException>(Apply); break;
                case "swapped": case "wrong image": Reject<InvalidDataException>(Apply); break;
                case "setup error": Reject<InvalidOperationException>(Apply); break;
                default: Reject<IOException>(Apply); break;
            }
        }
        Assert(starts == (scenario is "success" or "early exit" or "no confirmation" ? 1 : 0), "Unexpected restart.");
        Assert(setups == (installed && scenario is not ("timeout" or "swapped" or "changed manifest") ? 1 : 0), "Unexpected Setup call.");
        var updated = scenario is "success" or "no confirmation" || (installed && scenario == "early exit");
        Assert(File.ReadAllText(target) == (updated ? "app" : "old"), "Wrong final contents.");
        Assert(File.Exists(backup) == (scenario == "no confirmation"), "Unexpected backup state.");
        if (File.Exists(backup))
        {
            Assert(File.ReadAllText(backup) == "old", "Backup not usable.");
            File.Delete(backup);
        }
        Console.WriteLine($"PASS {kind}: {scenario}");
    }
}
