using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace CPUBoostSwitch;

internal sealed record UpdateAsset(string Name, string Url);

internal sealed record UpdateInfo(Version Version, string Tag, string PageUrl, UpdateAsset? Setup, UpdateAsset? Portable, UpdateAsset? Checksums);

/// <summary>
/// Проверка и установка обновлений из GitHub Releases.
/// Установленная копия обновляется тихим запуском нового Setup; портативная — заменой exe.
/// Скачанный файл проверяется по SHA256SUMS.txt из того же релиза.
/// </summary>
internal static class UpdateService
{
    private const string Owner = "romn4rch";
    private const string Repository = "CPU-Boost-Switch";
    private const string InnoUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{28BE444C-0627-4B82-9A7D-F12A50F1FAB5}_is1";
    private const string ChecksumsFile = "SHA256SUMS.txt";

    // Адреса собираются из частей (UriBuilder), а не пишутся строкой целиком.
    private static readonly string ApiHost = "api" + ".github" + ".com";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CPUBoostSwitch-Updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static Version CurrentVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
        }
    }

    /// <summary>Возвращает сведения о новой версии или null, если установлена последняя.</summary>
    public static async Task<UpdateInfo?> CheckAsync()
    {
        var uri = new UriBuilder("https", ApiHost) { Path = $"/repos/{Owner}/{Repository}/releases/latest" }.Uri;
        using var response = await Http.GetAsync(uri);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        var root = document.RootElement;

        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var parsed)) return null;
        var latest = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
        if (latest <= CurrentVersion) return null;

        UpdateAsset? setup = null, portable = null, checksums = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                var url = asset.GetProperty("browser_download_url").GetString() ?? "";
                if (name.Length == 0 || url.Length == 0) continue;
                if (name.StartsWith("CPUBoostSwitch_Setup_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    setup = new UpdateAsset(name, url);
                else if (name.StartsWith("CPUBoostSwitch_Portable_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    portable = new UpdateAsset(name, url);
                else if (name.Equals(ChecksumsFile, StringComparison.OrdinalIgnoreCase))
                    checksums = new UpdateAsset(name, url);
            }
        }
        var page = root.TryGetProperty("html_url", out var html) ? html.GetString() ?? "" : "";
        return new UpdateInfo(latest, tag, page, setup, portable, checksums);
    }

    /// <summary>
    /// true — программа установлена через Setup (путь совпадает с InstallLocation из записи
    /// деинсталлятора Inno Setup); false — портативная копия.
    /// </summary>
    public static bool IsInstalledCopy()
    {
        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey(InnoUninstallKey);
            if (key?.GetValue("InstallLocation") is not string location || string.IsNullOrWhiteSpace(location)) return false;
            var current = Path.GetDirectoryName(Environment.ProcessPath ?? "");
            if (string.IsNullOrEmpty(current)) return false;
            return string.Equals(
                Path.GetFullPath(location).TrimEnd('\\'),
                Path.GetFullPath(current).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Скачивает нужный файл во временную папку и проверяет SHA-256.</summary>
    public static async Task<string> DownloadVerifiedAsync(UpdateInfo info, bool installedCopy)
    {
        var asset = installedCopy ? info.Setup : info.Portable;
        if (asset is null) throw new InvalidOperationException(Loc.T("The release has no suitable file for this update."));
        if (info.Checksums is null) throw new InvalidOperationException(Loc.T("The release has no {0}, so the file cannot be verified.", ChecksumsFile));

        var sums = await Http.GetStringAsync(info.Checksums.Url);
        var expected = ParseChecksum(sums, asset.Name)
            ?? throw new InvalidOperationException(Loc.T("{0} has no checksum for {1}.", ChecksumsFile, asset.Name));

        var folder = Path.Combine(Path.GetTempPath(), "CPUBoostSwitch_update");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, asset.Name);

        using (var response = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync();
            await using var file = File.Create(target);
            await source.CopyToAsync(file);
        }

        string actual;
        await using (var file = File.OpenRead(target))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(file));

        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(target); } catch { }
            throw new InvalidOperationException(Loc.T("Checksum mismatch: the file was damaged during download or replaced. The update was cancelled."));
        }
        return target;
    }

    private static string? ParseChecksum(string sums, string fileName)
    {
        foreach (var rawLine in sums.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && string.Equals(parts[1].TrimStart('*').Trim(), fileName, StringComparison.OrdinalIgnoreCase))
                return parts[0];
        }
        return null;
    }

    /// <summary>
    /// Запускает фоновый скрипт, который дождётся выхода программы, поставит обновление
    /// и снова запустит её. После вызова программа должна завершиться.
    /// </summary>
    public static void ScheduleApply(string downloadedFile, bool installedCopy)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException(Loc.T("Could not determine the program path."));
        var pid = Environment.ProcessId;
        static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

        var script = new StringBuilder()
            .AppendLine("$ErrorActionPreference = 'SilentlyContinue'")
            .AppendLine($"Wait-Process -Id {pid} -Timeout 60");
        if (installedCopy)
        {
            script.AppendLine($"Start-Process -FilePath {Quote(downloadedFile)} -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-' -Wait");
        }
        else
        {
            script.AppendLine("for ($i = 0; $i -lt 20; $i++) {")
                  .AppendLine($"  try {{ Copy-Item -LiteralPath {Quote(downloadedFile)} -Destination {Quote(exe)} -Force -ErrorAction Stop; break }}")
                  .AppendLine("  catch { Start-Sleep -Milliseconds 500 }")
                  .AppendLine("}");
        }
        script.AppendLine($"Start-Process -FilePath {Quote(exe)}")
              .AppendLine($"Remove-Item -LiteralPath {Quote(downloadedFile)} -Force");

        var scriptPath = Path.Combine(Path.GetDirectoryName(downloadedFile)!, "apply_update.ps1");
        File.WriteAllText(scriptPath, script.ToString(), new UTF8Encoding(true));

        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", scriptPath })
            start.ArgumentList.Add(argument);
        Process.Start(start);
    }

    public static void OpenReleasePage(UpdateInfo? info)
    {
        try
        {
            var page = !string.IsNullOrWhiteSpace(info?.PageUrl)
                ? info!.PageUrl
                : new UriBuilder("https", "github" + ".com") { Path = $"/{Owner}/{Repository}/releases/latest" }.Uri.ToString();
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
        }
        catch { }
    }
}
