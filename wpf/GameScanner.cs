using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CPUBoostSwitch;

/// <summary>Игра из библиотеки лаунчера. Executables[0] — рекомендуемый исполняемый файл.</summary>
internal sealed record ScannedGame(string Name, string Source, IReadOnlyList<string> Executables, bool Confident);

/// <summary>
/// Поиск установленных игр: Steam (libraryfolders.vdf + appmanifest_*.acf), Epic Games (манифесты .item)
/// и GOG (реестр). Steam не хранит путь к exe, поэтому основной файл выбирается эвристикой:
/// отбрасываются лаунчеры, обработчики сбоев, установщики и античиты, из оставшихся берётся самый крупный.
/// </summary>
internal static class GameScanner
{
    private const int MaxExecutablesPerGame = 30;
    private const int MaxFilesPerFolder = 300;

    private static readonly string[] AuxiliaryParts =
    {
        "crash", "unins", "redist", "setup", "launcher", "easyanticheat", "battleye", "vcredist", "vc_redist",
        "dxsetup", "directx", "dotnet", "install", "updater", "prereq", "report", "cefprocess", "webhelper",
        "bugsplat", "sentry", "helper",
    };

    public static List<ScannedGame> Scan()
    {
        var games = new List<ScannedGame>();
        TryAdd(games, ScanSteam);
        TryAdd(games, ScanEpic);
        TryAdd(games, ScanGog);
        return games
            .GroupBy(game => game.Executables[0], StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void TryAdd(List<ScannedGame> target, Func<List<ScannedGame>> scanner)
    {
        try { target.AddRange(scanner()); }
        catch (Exception error) { App.WriteCrashLog("Game scan", error); }
    }

    private static List<ScannedGame> ScanSteam()
    {
        var result = new List<ScannedGame>();
        var steam = ReadRegistry(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Steam", "SteamPath")
                    ?? ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Valve\Steam", "InstallPath");
        if (string.IsNullOrWhiteSpace(steam)) return result;

        if (!SafeLocal(steam)) return result;
        var libraries = new List<string> { Path.GetFullPath(steam) };
        var vdf = Path.Combine(libraries[0], "steamapps", "libraryfolders.vdf");
        if (SafeLocal(vdf) && File.Exists(vdf))
        {
            try
            {
                foreach (Match match in Regex.Matches(InputLimits.Read(vdf), "\"path\"\\s+\"([^\"]+)\""))
                {
                    var path = match.Groups[1].Value.Replace(@"\\", @"\");
                    if (SafeLocal(path)) libraries.Add(Path.GetFullPath(path));
                    if (libraries.Count >= 64) break;
                }
            }
            catch (IOException) { }
            catch (InvalidDataException) { }
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var steamApps = Path.Combine(library, "steamapps");
            if (!SafeLocal(steamApps) || !Directory.Exists(steamApps)) continue;
            foreach (var manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
            {
                string text;
                if (clock.Elapsed >= TimeSpan.FromSeconds(10) || result.Count >= InputLimits.MaxEntries) return result;
                if (!SafeLocal(manifest)) continue;
                try { text = InputLimits.Read(manifest); }
                catch { continue; }

                var name = VdfValue(text, "name");
                var installDir = VdfValue(text, "installdir");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installDir)) continue;
                if (name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Steamworks", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase))
                    continue;

                var folder = ResolveChild(Path.Combine(steamApps, "common"), installDir);
                if (folder == null || !Directory.Exists(folder)) continue;
                var (files, confident) = FindExecutables(folder);
                if (files.Count > 0) result.Add(new ScannedGame(name, "Steam", files, confident));
            }
        }
        return result;
    }

    private static List<ScannedGame> ScanEpic()
    {
        var result = new List<ScannedGame>();
        var manifests = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!SafeLocal(manifests) || !Directory.Exists(manifests)) return result;

        foreach (var file in Directory.EnumerateFiles(manifests, "*.item").Take(InputLimits.MaxEntries))
        {
            try
            {
                if (!SafeLocal(file)) continue;
                using var document = InputLimits.Parse(InputLimits.Read(file));
                var root = document.RootElement;
                if (root.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True) continue;
                var name = GetString(root, "DisplayName");
                var location = GetString(root, "InstallLocation");
                var launch = GetString(root, "LaunchExecutable");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(location) || string.IsNullOrWhiteSpace(launch)) continue;
                var exe = ResolveChild(location, launch);
                if (exe != null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe))
                    result.Add(new ScannedGame(name, "Epic Games", new[] { exe }, true));
            }
            catch { }
        }
        return result;
    }

    private static List<ScannedGame> ScanGog()
    {
        var result = new List<ScannedGame>();
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var games = root.OpenSubKey(@"SOFTWARE\GOG.com\Games");
        if (games is null) return result;

        foreach (var id in games.GetSubKeyNames())
        {
            try
            {
                using var game = games.OpenSubKey(id);
                if (game is null) continue;
                if (game.GetValue("exe") is not string exe || !SafeLocal(exe) || !File.Exists(exe)) continue;
                var name = game.GetValue("gameName") as string ?? Path.GetFileNameWithoutExtension(exe);
                result.Add(new ScannedGame(name, "GOG", new[] { Path.GetFullPath(exe) }, true));
            }
            catch { }
        }
        return result;
    }

    /// <summary>
    /// Исполняемые файлы папки игры: сначала «основные» по убыванию размера, затем вспомогательные.
    /// Confident = нашли хотя бы один файл, не похожий на лаунчер, античит или установщик.
    /// </summary>
    internal static (List<string> Files, bool Confident) FindExecutables(string folder)
    {
        if (!SafeLocal(folder)) return (new List<string>(), false);
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var files = new List<FileInfo>();
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(folder, "*", options).Take(10000))
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(2)) break;
                if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !SafeLocal(path) || !File.Exists(path)) continue;
                try { files.Add(new FileInfo(path)); } catch { }
                if (files.Count >= MaxFilesPerFolder) break;
            }
        }
        catch { }

        var main = files.Where(file => !IsAuxiliary(file.Name)).OrderByDescending(SafeLength).ToList();
        var auxiliary = files.Where(file => IsAuxiliary(file.Name)).OrderByDescending(SafeLength).ToList();
        var ordered = main.Concat(auxiliary).Take(MaxExecutablesPerGame).Select(file => file.FullName).ToList();
        return (ordered, main.Count > 0);
    }

    private static bool IsAuxiliary(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        // «eac» и «be» — только как префикс, иначе попадут игры вроде «BeachGame».
        return name.StartsWith("eac") || name.StartsWith("beservice") || AuxiliaryParts.Any(part => name.Contains(part));
    }

    private static long SafeLength(FileInfo file)
    {
        try { return file.Length; }
        catch { return 0; }
    }

    private static string? VdfValue(string text, string key)
    {
        var match = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static string? ResolveChild(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            relative.Split('\\', '/').Any(part => part.Trim() == "..") || !SafeLocal(root)) return null;
        try
        {
            var parent = Path.GetFullPath(root);
            var path = Path.GetFullPath(relative, parent);
            var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && SafeLocal(path) ? path : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    private static bool SafeLocal(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || path[1] != ':' || path.AsSpan(2).Contains(':')) return false;
            var full = Path.GetFullPath(path);
            var current = Path.GetPathRoot(full)!;
            if (new DriveInfo(current).DriveType != DriveType.Fixed) return false;
            foreach (var part in full[current.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    private static string? ReadRegistry(RegistryHive hive, RegistryView view, string keyPath, string valueName)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(keyPath);
            return key?.GetValue(valueName) as string;
        }
        catch { return null; }
    }
}
