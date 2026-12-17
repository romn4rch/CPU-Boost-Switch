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

        var libraries = new List<string> { NormalizeFolder(steam) };
        var vdf = Path.Combine(libraries[0], "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                libraries.Add(NormalizeFolder(match.Groups[1].Value.Replace(@"\\", @"\")));
        }

        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps)) continue;
            foreach (var manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
            {
                string text;
                try { text = File.ReadAllText(manifest); }
                catch { continue; }

                var name = VdfValue(text, "name");
                var installDir = VdfValue(text, "installdir");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installDir)) continue;
                if (name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Steamworks", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase))
                    continue;

                var folder = Path.Combine(steamApps, "common", installDir);
                if (!Directory.Exists(folder)) continue;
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
        if (!Directory.Exists(manifests)) return result;

        foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var root = document.RootElement;
                if (root.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True) continue;
                var name = GetString(root, "DisplayName");
                var location = GetString(root, "InstallLocation");
                var launch = GetString(root, "LaunchExecutable");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(location) || string.IsNullOrWhiteSpace(launch)) continue;
                var exe = Path.GetFullPath(Path.Combine(location, launch));
                if (File.Exists(exe)) result.Add(new ScannedGame(name, "Epic Games", new[] { exe }, true));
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
                if (game.GetValue("exe") is not string exe || !File.Exists(exe)) continue;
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
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
        var files = new List<FileInfo>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.exe", options))
            {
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

    private static string NormalizeFolder(string path)
    {
        try { return Path.GetFullPath(path.Trim().Replace('/', '\\')); }
        catch { return path; }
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
