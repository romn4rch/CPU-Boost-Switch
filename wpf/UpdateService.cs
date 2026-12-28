using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Microsoft.Win32;

namespace CPUBoostSwitch;

internal sealed record UpdateInfo(Version Version);

internal static class UpdateService
{
    private const string Repo = "romn4rch/CPU-Boost-Switch";
    private const string Releases = "https://github.com/" + Repo + "/releases";
    private const string InnoUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{28BE444C-0627-4B82-9A7D-F12A50F1FAB5}_is1";
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CPUBoostSwitch-Updater");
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

    public static async Task<UpdateInfo?> CheckAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest",
            HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(InputLimits.MaxBytes, timeout.Token);
        return ParseRelease(await response.Content.ReadAsStringAsync(timeout.Token));
    }

    internal static UpdateInfo? ParseRelease(string json)
    {
        static InvalidDataException Invalid() => new("Не удалось проверить данные релиза GitHub.");
        static string Field(JsonElement obj, string field) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(field, out var value) &&
            value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()! : throw Invalid();
        JsonDocument parsed;
        try { parsed = InputLimits.Parse(json); }
        catch (JsonException) { throw Invalid(); }
        using var document = parsed;
        var root = document.RootElement;
        var tag = Field(root, "tag_name");
        if (tag is not ['v', ..] || !Version.TryParse(tag[1..], out var latest) ||
            latest.Build < 0 || latest.Revision != -1 || tag != $"v{latest}")
            throw Invalid();
        if (latest <= CurrentVersion) return null;
        if (Field(root, "html_url") != $"{Releases}/tag/{tag}" ||
            !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw Invalid();
        var required = new HashSet<string>(StringComparer.Ordinal)
        {
            ReleaseManifest.Asset(latest, false), ReleaseManifest.Asset(latest, true),
            "SHA256SUMS.txt", "SHA256SUMS.txt.sig"
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in assets.EnumerateArray())
        {
            var name = Field(asset, "name");
            if (!seen.Add(name) || Field(asset, "browser_download_url") !=
                $"{Releases}/download/{tag}/{Uri.EscapeDataString(name)}") throw Invalid();
            required.Remove(name);
        }
        if (required.Count != 0) throw Invalid();
        return new UpdateInfo(latest);
    }

    // An inaccessible or malformed registration must not silently select portable mode.
    internal static bool IsInstalledCopy(string exe)
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hive.OpenSubKey(InnoUninstallKey);
        if (key is null) return false;
        if (key.GetValue("InstallLocation") is not string location || !Path.IsPathFullyQualified(location))
            throw new InvalidDataException("Invalid Inno Setup registration.");
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(location)), Path.GetDirectoryName(exe),
                StringComparison.OrdinalIgnoreCase)) return false;
        if (!Path.GetFileName(exe).Equals("CPUBoostSwitch.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected application name in installation directory.");
        return true;
    }

    internal static bool? CopyKind()
    {
        try { return IsInstalledCopy(Environment.ProcessPath!); }
        catch { return null; }
    }

    private static async Task DownloadAsync(string url, string path, long limit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("HTTPS required.");
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        int count;
        while ((count = await input.ReadAsync(buffer, timeout.Token)) != 0)
        {
            if ((limit -= count) < 0) throw new InvalidDataException("Update size limit exceeded.");
            await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
        }
        await output.FlushAsync(timeout.Token);
        output.Flush(true);
    }

    public static async Task PrepareAsync(UpdateInfo info, bool installed)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException();
        var version = info.Version;
        var key = ReleaseManifest.PinnedKey();
        var stage = new UpdateStage(UpdateStorage.CreateStage(exe));
        try
        {
            var url = $"{Releases}/download/v{version}/";
            await DownloadAsync(url + "SHA256SUMS.txt", stage.Sums, 4096);
            await DownloadAsync(url + "SHA256SUMS.txt.sig", stage.Signature, 1024);
            var manifest = stage.Verify(version, key);
            await DownloadAsync(url + ReleaseManifest.Asset(version, installed), stage.Payload, 512L * 1024 * 1024);
            await Task.Run(() =>
            {
                using var verified = ReleaseManifest.OpenVerified(stage.Payload,
                    installed ? manifest.SetupHash : manifest.PortableHash);
                stage.StartWorker(exe, version, installed);
            });
        }
        catch
        {
            stage.Cleanup(false);
            throw;
        }
    }

    public static void OpenReleasePage(UpdateInfo? info)
    {
        try
        {
            var page = info is null ? $"{Releases}/latest" : $"{Releases}/tag/v{info.Version}";
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
        }
        catch { }
    }
}
