using System.Security.AccessControl;
using System.Security.Principal;

namespace CPUBoostSwitch;

internal static class UpdateStorage
{
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    private static bool Trusted(SecurityIdentifier? id) =>
        id == Admins || id == SystemSid || id?.Value == TrustedInstaller;

    internal static DirectorySecurity PrivateAcl()
    {
        var acl = new DirectorySecurity();
        acl.SetOwner(Admins);
        acl.SetAccessRuleProtection(true, false);
        foreach (var id in new[] { Admins, SystemSid })
            acl.AddAccessRule(new FileSystemAccessRule(id, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        return acl;
    }

    // Conservative allow-list. Do not "repair" an existing user-owned directory.
    internal static bool Protected(FileSystemSecurity security, bool ancestor)
    {
        var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (!Trusted(descriptor.Owner) || descriptor.DiscretionaryAcl is not { } rules) return false;

        const FileSystemRights dangerous = FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership |
            FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes;
        // An ancestor may allow creation of unrelated siblings (e.g. the drive root).
        var mask = (int)(ancestor ? dangerous : dangerous | FileSystemRights.Write) | 0x50000000; // GENERIC_ALL/WRITE
        foreach (GenericAce entry in rules)
        {
            if ((entry.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (entry is not QualifiedAce ace) return false;
            if (ace.AceQualifier == AceQualifier.AccessAllowed && (ace.AccessMask & mask) != 0 &&
                !Trusted(ace.SecurityIdentifier)) return false;
        }
        return true;
    }

    private static void Check(FileSystemInfo item, bool ancestor = false)
    {
        if (!item.Exists || (item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw UnsafePath();
        FileSystemSecurity acl = item is DirectoryInfo dir ? dir.GetAccessControl() : ((FileInfo)item).GetAccessControl();
        if (!Protected(acl, ancestor)) throw UnsafePath();
    }

    private static UnauthorizedAccessException UnsafePath() =>
        new("Небезопасный путь обновления. Выполните обновление вручную.");

    internal static void CheckTarget(string exe)
    {
        var file = new FileInfo(exe);
        var parent = file.Directory ?? throw UnsafePath();
        if (!Path.IsPathFullyQualified(exe) || exe.StartsWith(@"\\", StringComparison.Ordinal) ||
            parent.Root.FullName.Length != 3 || new DriveInfo(parent.Root.FullName).DriveType != DriveType.Fixed)
            throw UnsafePath();

        // Start at the volume root so that later components cannot be swapped from above.
        var chain = new Stack<DirectoryInfo>();
        for (var dir = parent; dir != null; dir = dir.Parent) chain.Push(dir);
        while (chain.TryPop(out var next)) Check(next, chain.Count > 0);
        Check(file);
    }

    internal static string CreateStage(string exe)
    {
        CheckTarget(exe);
        var stage = new DirectoryInfo(Path.Combine(Path.GetDirectoryName(exe)!, ".cbs-" + Guid.NewGuid().ToString("N")));
        if (stage.Exists) throw UnsafePath();
        stage.Create(PrivateAcl());
        Check(stage);
        return stage.FullName;
    }

    internal static void CheckStage(string folder)
    {
        var stage = new DirectoryInfo(folder);
        if (!stage.Name.StartsWith(".cbs-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(stage.Name[5..], "N", out _)) throw UnsafePath();
        Check(stage);
    }

    internal static void CheckFile(string path) => Check(new FileInfo(path));
}
