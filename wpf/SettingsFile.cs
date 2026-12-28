using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CPUBoostSwitch;

// LocalAppData belongs to the user. Never truncate a pre-existing path from the
// elevated app. Keep the directory chain pinned and commit the very handle we wrote.
internal sealed class SettingsFile : IDisposable
{
    private const uint OpenReparse = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint ReadAttributes = 0x80;
    private const uint WriteAndDelete = 0x40010000;
    private const int FileRenameInfo = 3, FileDispositionInfo = 4;
    private readonly Stack<SafeFileHandle> _handles = new();
    private readonly string _path;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass,
        byte[] buffer, int size);

    public SettingsFile(string path)
    {
        _path = Path.GetFullPath(path);
        var folder = new FileInfo(_path).Directory!;
        if (folder.Root.FullName.Length != 3) throw new IOException("Local settings directory required.");
        var parents = new Stack<DirectoryInfo>();
        for (var dir = folder; dir != null; dir = dir.Parent) parents.Push(dir);
        try
        {
            while (parents.TryPop(out var dir))
            {
                if (parents.Count == 0 && !dir.Exists) dir.Create();
                var handle = Open(dir.FullName, ReadAttributes, FileShare.ReadWrite, FileMode.Open, BackupSemantics);
                _handles.Push(handle);
                if (!File.GetAttributes(handle).HasFlag(FileAttributes.Directory))
                    throw new IOException("Expected a settings directory.");
            }
            using var identity = WindowsIdentity.GetCurrent();
            if (!IsUserDirectory(folder.GetAccessControl(), identity.User!))
                throw new UnauthorizedAccessException("Unsafe settings directory permissions.");
            // Also serialize writers in different sessions. Never write to or remove the lock file.
            _handles.Push(Open(_path + ".lock", 0x80000000, FileShare.None, FileMode.OpenOrCreate));
        }
        catch { Dispose(); throw; }
    }

    // A per-user directory may be owned by the profile owner or an elevated installer.
    // Reject broad write grants without changing the user's existing permissions.
    internal static bool IsUserDirectory(DirectorySecurity security, SecurityIdentifier user)
    {
        var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.DiscretionaryAcl is not { } rules || descriptor.Owner is not { } owner) return false;
        if (owner != user && !owner.IsWellKnown(WellKnownSidType.LocalSystemSid) &&
            !owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) return false;
        const int mutations = 0x50000000 | (int)(FileSystemRights.Write | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership);
        foreach (GenericAce entry in rules)
        {
            if (entry is not QualifiedAce ace || ace.AceQualifier != AceQualifier.AccessAllowed ||
                (ace.AccessMask & mutations) == 0) continue;
            var sid = ace.SecurityIdentifier;
            if (sid.IsWellKnown(WellKnownSidType.WorldSid) || sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) ||
                sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid)) return false;
        }
        return true;
    }

    private static SafeFileHandle Open(string path, uint access, FileShare share, FileMode mode, uint flags = 0)
    {
        var file = CreateFileW(path, access, share, IntPtr.Zero, mode, flags | OpenReparse, IntPtr.Zero);
        if (file.IsInvalid)
        {
            var code = Marshal.GetLastWin32Error();
            file.Dispose();
            if (code == 2) throw new FileNotFoundException("File not found.", path);
            throw new IOException(new Win32Exception(code).Message);
        }
        try
        {
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Settings path contains a reparse point.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    public byte[]? Read(bool backup = false)
    {
        try
        {
            using var handle = Open(backup ? _path + ".bak" : _path, 0x80000000, FileShare.Read, FileMode.Open);
            using var input = new FileStream(handle, FileAccess.Read);
            var bytes = new byte[checked((int)input.Length)];
            input.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
    }

    public void Commit(byte[] data, bool backup = false)
    {
        var destination = backup ? _path + ".bak" : _path;
        // Reject existing links even though rename replaces the entry, not its contents.
        try { using var existing = Open(destination, ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open); }
        catch (FileNotFoundException) { }
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var handle = Open(temporary, WriteAndDelete | ReadAttributes, FileShare.None, FileMode.CreateNew);
        try
        {
            RandomAccess.Write(handle, data, 0);
            RandomAccess.FlushToDisk(handle);
            // FILE_RENAME_INFO: DWORD flags, aligned null HANDLE, DWORD byte count, UTF-16 name.
            var name = Encoding.Unicode.GetBytes(destination);
            var lengthOffset = 2 * IntPtr.Size;
            var info = new byte[lengthOffset + sizeof(int) + name.Length + sizeof(char)];
            info[0] = 1; // ReplaceIfExists
            BitConverter.TryWriteBytes(info.AsSpan(lengthOffset), name.Length);
            name.CopyTo(info, lengthOffset + sizeof(int));
            if (!SetFileInformationByHandle(handle, FileRenameInfo, info, info.Length))
                throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
        catch
        {
            // Delete only our own uncommitted object. Never reopen a path for cleanup.
            SetFileInformationByHandle(handle, FileDispositionInfo, BitConverter.GetBytes(1), sizeof(int));
            throw;
        }
    }

    public void Dispose()
    {
        while (_handles.TryPop(out var handle)) handle.Dispose();
    }
}
