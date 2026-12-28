using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CPUBoostSwitch;

// Best effort only. Never log an error from the exception logger itself.
internal static class CrashLog
{
    internal const int Limit = 1_000_000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint ReadAttributes = 0x80;
    private const uint ReadWrite = 0xc0000000;
    private static readonly object Gate = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        public long AllocationSize, EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending, Directory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass,
        out StandardInfo info, int size);

    internal static bool SafeAcl(FileSystemSecurity acl, SecurityIdentifier user)
    {
        var descriptor = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.Owner is not { } owner || descriptor.DiscretionaryAcl is not { } rules) return false;
        bool Trusted(SecurityIdentifier id) => id == user || id.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
            id.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        if (!Trusted(owner)) return false;
        const int modify = 0x50000000 | (int)(FileSystemRights.Write | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership);
        foreach (GenericAce entry in rules)
        {
            if ((entry.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (entry is not QualifiedAce ace) return false;
            if (ace.AceQualifier == AceQualifier.AccessAllowed && (ace.AccessMask & modify) != 0 &&
                !Trusted(ace.SecurityIdentifier)) return false;
        }
        return true;
    }

    internal static bool TryWrite(string path, string text)
    {
        try
        {
            lock (Gate)
            {
                var folder = new FileInfo(path).Directory!;
                if (!Path.IsPathFullyQualified(path) || folder.Root.FullName.Length != 3 ||
                    Path.GetFileName(path) != "crash.log") return false;
                var chain = new Stack<DirectoryInfo>();
                for (var dir = folder; dir != null; dir = dir.Parent) chain.Push(dir);
                var held = new Stack<SafeFileHandle>();
                try
                {
                    // Pin from the volume root down. Only create the last component.
                    while (chain.TryPop(out var dir))
                    {
                        if (chain.Count == 0 && !dir.Exists) dir.Create();
                        var handle = CreateFileW(dir.FullName, ReadAttributes, FileShare.ReadWrite, IntPtr.Zero,
                            FileMode.Open, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
                        held.Push(handle);
                        if (handle.IsInvalid || (File.GetAttributes(handle) &
                            (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                            return false;
                    }
                    using var identity = WindowsIdentity.GetCurrent();
                    if (identity.User is not { } user || !SafeAcl(folder.GetAccessControl(), user)) return false;

                    // OPEN_ALWAYS never truncates. Validate the exact object we will write.
                    using var file = CreateFileW(path, ReadWrite, FileShare.None, IntPtr.Zero,
                        FileMode.OpenOrCreate, OpenReparsePoint, IntPtr.Zero);
                    const int fileStandardInfo = 1;
                    if (file.IsInvalid || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) ||
                        !GetFileInformationByHandleEx(file, fileStandardInfo, out var info, Marshal.SizeOf<StandardInfo>()) ||
                        info.NumberOfLinks != 1 || info.Directory != 0 || info.DeletePending != 0) return false;

                    using var stream = new FileStream(file, FileAccess.ReadWrite);
                    if (!SafeAcl(stream.GetAccessControl(), user)) return false;
                    var bytes = Encoding.UTF8.GetBytes(text);
                    // Same one-file retention policy, without deleting or reopening a pathname.
                    if (stream.Length + bytes.Length > Limit) stream.SetLength(0);
                    stream.Seek(0, SeekOrigin.End);
                    stream.Write(bytes, 0, Math.Min(Limit, bytes.Length));
                    return true;
                }
                finally
                {
                    while (held.TryPop(out var dir)) dir.Dispose();
                }
            }
        }
        catch { return false; }
    }
}
