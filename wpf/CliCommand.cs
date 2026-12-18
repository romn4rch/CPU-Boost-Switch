using System.Globalization;

namespace CPUBoostSwitch;

/// <summary>
/// Команда командной строки (3.3.0):
///   --profile eco|economy|balance|balanced|max|maximum
///   --boost N            — режим PERFBOOSTMODE для сети и батареи (N = 0–6)
///   --boost-ac N         — только от сети
///   --boost-dc N         — только от батареи
/// Значение можно писать через пробел или через «=» (--boost=4). Коды выхода: 0 — успех,
/// 1 — неверные аргументы (ничего не меняется), 2 — режим не применён.
/// </summary>
internal sealed record CliCommand(string? Profile, int? Ac, int? Dc)
{
    public const int ExitOk = 0;
    public const int ExitInvalid = 1;
    public const int ExitFailed = 2;

    private static readonly string[] Switches = { "--profile", "--boost", "--boost-ac", "--boost-dc" };

    /// <summary>Есть ли среди аргументов команда (даже с ошибкой в значении).</summary>
    public static bool HasCommand(IEnumerable<string> args) =>
        args.Any(arg => Switches.Contains(SplitSwitch(arg).Name.ToLowerInvariant()));

    /// <returns>
    /// Команда или null. null и error == null — команды нет (обычный запуск);
    /// null и error != null — аргументы неверны. Прочие ключи (--startup, --tray, --minimized) игнорируются.
    /// </returns>
    public static CliCommand? Parse(IReadOnlyList<string> args, out string? error)
    {
        error = null;
        string? profile = null;
        int? both = null, ac = null, dc = null;
        var found = false;
        for (var i = 0; i < args.Count; i++)
        {
            var (rawName, inline) = SplitSwitch(args[i]);
            var name = rawName.ToLowerInvariant();
            if (!Switches.Contains(name)) continue;
            found = true;

            var value = inline;
            if (value is null)
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = $"{name}: value is missing";
                    return null;
                }
                value = args[++i];
            }

            if (name == "--profile")
            {
                profile = NormalizeProfile(value);
                if (profile is null)
                {
                    error = $"--profile: unknown profile '{value}' (use eco, balance or max)";
                    return null;
                }
                continue;
            }

            if (!TryParseMode(value, out var mode))
            {
                error = $"{name}: '{value}' is not a boost mode 0-6";
                return null;
            }
            switch (name)
            {
                case "--boost": both = mode; break;
                case "--boost-ac": ac = mode; break;
                default: dc = mode; break;
            }
        }

        if (!found) return null;
        var boost = both is not null || ac is not null || dc is not null;
        if (profile is not null && boost)
        {
            error = "--profile cannot be combined with --boost options";
            return null;
        }
        return profile is not null
            ? new CliCommand(profile, null, null)
            : new CliCommand(null, ac ?? both, dc ?? both);
    }

    public static string? NormalizeProfile(string value) => value.Trim().ToLowerInvariant() switch
    {
        "eco" or "economy" => "eco",
        "balance" or "balanced" => "balance",
        "max" or "maximum" => "max",
        _ => null,
    };

    private static bool TryParseMode(string text, out int mode) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out mode) && mode is >= 0 and <= 6;

    private static (string Name, string? Value) SplitSwitch(string arg)
    {
        var eq = arg.IndexOf('=');
        return arg.StartsWith("--", StringComparison.Ordinal) && eq > 2 ? (arg[..eq], arg[(eq + 1)..]) : (arg, null);
    }

    // ---------- Передача команды запущенному экземпляру: «profile|ac|dc», «-» — нет значения ----------

    public string ToWire() => string.Join('|', Profile ?? "-", Format(Ac), Format(Dc));

    private static string Format(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

    public static CliCommand? FromWire(string line)
    {
        var parts = line.Trim().Split('|');
        if (parts.Length != 3) return null;

        string? profile = null;
        if (parts[0] != "-")
        {
            profile = NormalizeProfile(parts[0]);
            if (profile is null) return null;
        }
        int? ac = null, dc = null;
        if (parts[1] != "-")
        {
            if (!TryParseMode(parts[1], out var value)) return null;
            ac = value;
        }
        if (parts[2] != "-")
        {
            if (!TryParseMode(parts[2], out var value)) return null;
            dc = value;
        }

        var boost = ac is not null || dc is not null;
        if (profile is null == !boost) return null; // ровно одно из двух: профиль или режим
        return new CliCommand(profile, ac, dc);
    }
}
