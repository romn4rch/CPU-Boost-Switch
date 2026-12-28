using System.Runtime.InteropServices;
using System.Text;

namespace CPUBoostSwitch;

// Query the registration for the caller's token. Never follow an AppExecutionAlias
// or look up a command through the working directory, PATH or PowerShell.
internal static class TrustedWinGet
{
    private const string Family = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";
    private const int InsufficientBuffer = 122;
    internal enum Origin { Inbox = 2, Store = 3 } // appmodel.h PackageOrigin

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count,
        [Out] IntPtr[]? names, ref uint chars, IntPtr buffer);

    [DllImport("kernelbase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetStagedPackageOrigin(string name, out Origin origin);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string name, ref uint length, StringBuilder? path);

    internal static string? Candidate(string name, Origin origin, string directory)
    {
        if (origin is not (Origin.Inbox or Origin.Store)) return null;
        var fields = name.Split('_');
        if (fields.Length != 5 || fields[0] + "_" + fields[4] != Family || fields[3] != "" ||
            !Version.TryParse(fields[1], out _) || fields[2] is not ("x64" or "arm64" or "x86" or "neutral"))
            return null;
        var root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!Path.IsPathFullyQualified(root)) return null;
        var expected = Path.Combine(root, "WindowsApps", name);
        return string.Equals(directory, expected, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(expected, "winget.exe") : null;
    }

    internal static string? Resolve()
    {
        try { return ResolveRegisteredClient(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or EntryPointNotFoundException or NotSupportedException)
        {
            // In particular, a non-elevated caller may be denied READ_CONTROL on WindowsApps.
            return null;
        }
    }

    private static string? ResolveRegisteredClient()
    {
        uint count = 0, chars = 0;
        if (GetPackagesByPackageFamily(Family, ref count, null, ref chars, IntPtr.Zero) != InsufficientBuffer ||
            count is 0 or > 128 || chars is 0 or > 65536) return null;
        var names = new IntPtr[count];
        var buffer = Marshal.AllocHGlobal(checked((int)chars * sizeof(char)));
        try
        {
            if (GetPackagesByPackageFamily(Family, ref count, names, ref chars, buffer) != 0) return null;
            string? result = null;
            for (var i = 0; i < count; i++)
            {
                var name = Marshal.PtrToStringUni(names[i]);
                if (name == null || GetStagedPackageOrigin(name, out var origin) != 0) continue;
                uint length = 0;
                if (GetPackagePathByFullName(name, ref length, null) != InsufficientBuffer || length is 0 or > 32768)
                    continue;
                var path = new StringBuilder((int)length);
                if (GetPackagePathByFullName(name, ref length, path) != 0) continue;
                var exe = Candidate(name, origin, path.ToString());
                if (exe == null || !File.Exists(exe)) continue;
                if (result != null) return null; // Ambiguous registration.
                UpdateStorage.CheckTarget(exe);
                result = exe;
            }
            return result;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
