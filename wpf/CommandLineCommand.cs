using System.Globalization;

namespace CPUBoostSwitch;

internal sealed record CommandLineCommand(string? Profile, int? BoostAc, int? BoostDc)
{
    public bool HasCommand => Profile is not null || BoostAc is not null || BoostDc is not null;

    public static bool TryParse(IReadOnlyList<string> arguments, out CommandLineCommand command)
    {
        string? profile = null;
        int? boostAc = null, boostDc = null;
        command = new CommandLineCommand(null, null, null);

        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (argument.Equals("--startup", StringComparison.OrdinalIgnoreCase)
                || argument.Equals("--tray", StringComparison.OrdinalIgnoreCase)
                || argument.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
                continue;

            if (argument.Equals("--profile", StringComparison.OrdinalIgnoreCase))
            {
                if (profile is not null || !TryReadValue(arguments, ref index, out var value)) return false;
                profile = value.ToLowerInvariant() switch
                {
                    "eco" or "economy" => "eco",
                    "balance" or "balanced" => "balance",
                    "max" or "maximum" => "max",
                    _ => null,
                };
                if (profile is null) return false;
                continue;
            }

            if (argument.Equals("--boost", StringComparison.OrdinalIgnoreCase))
            {
                if (boostAc is not null || boostDc is not null || !TryReadBoost(arguments, ref index, out var mode)) return false;
                boostAc = mode;
                boostDc = mode;
                continue;
            }

            if (argument.Equals("--boost-ac", StringComparison.OrdinalIgnoreCase))
            {
                if (boostAc is not null || !TryReadBoost(arguments, ref index, out var mode)) return false;
                boostAc = mode;
                continue;
            }

            if (argument.Equals("--boost-dc", StringComparison.OrdinalIgnoreCase))
            {
                if (boostDc is not null || !TryReadBoost(arguments, ref index, out var mode)) return false;
                boostDc = mode;
                continue;
            }

            return false;
        }

        command = new CommandLineCommand(profile, boostAc, boostDc);
        return true;
    }

    private static bool TryReadBoost(IReadOnlyList<string> arguments, ref int index, out int mode)
    {
        mode = 0;
        return TryReadValue(arguments, ref index, out var value)
               && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out mode)
               && mode is >= 0 and <= 6;
    }

    private static bool TryReadValue(IReadOnlyList<string> arguments, ref int index, out string value)
    {
        value = "";
        if (++index >= arguments.Count || arguments[index].StartsWith("--", StringComparison.Ordinal)) return false;
        value = arguments[index];
        return value.Length > 0;
    }
}
