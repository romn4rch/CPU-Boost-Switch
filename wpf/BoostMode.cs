namespace CPUBoostSwitch;

/// <summary>
/// Значения параметра схемы питания PERFBOOSTMODE (Processor performance boost mode).
/// Числовые значения совпадают с теми, что хранятся в схеме питания Windows.
/// </summary>
internal enum BoostMode : uint
{
    Disabled = 0,
    Enabled = 1,
    Aggressive = 2,
    EfficientEnabled = 3,
    EfficientAggressive = 4,
    AggressiveAtGuaranteed = 5,
    EfficientAggressiveAtGuaranteed = 6,
}

/// <summary>Названия и краткие подсказки режимов буста (RU/EN).</summary>
internal static class BoostModeInfo
{
    public const uint MinValue = 0;
    public const uint MaxValue = 6;

    public static readonly BoostMode[] All =
    {
        BoostMode.Disabled,
        BoostMode.Enabled,
        BoostMode.Aggressive,
        BoostMode.EfficientEnabled,
        BoostMode.EfficientAggressive,
        BoostMode.AggressiveAtGuaranteed,
        BoostMode.EfficientAggressiveAtGuaranteed,
    };

    public static bool IsValid(uint value) => value <= MaxValue;

    public static bool TryFromValue(uint value, out BoostMode mode)
    {
        mode = (BoostMode)value;
        return value <= MaxValue;
    }

    public static bool IsEnabled(BoostMode mode) => mode != BoostMode.Disabled;

    /// <summary>Режим для «включить буст»: последний ненулевой, иначе запасной.</summary>
    public static BoostMode RestoreTarget(BoostMode? lastNonZero, BoostMode fallback = BoostMode.Aggressive)
        => lastNonZero is { } m && m != BoostMode.Disabled ? m : fallback;

    private static bool English => Loc.Current.StartsWith("en", StringComparison.OrdinalIgnoreCase);

    public static string Name(BoostMode mode)
    {
        var en = English;
        return mode switch
        {
            BoostMode.Disabled => en ? "Disabled" : "Отключён",
            BoostMode.Enabled => en ? "Enabled" : "Включён",
            BoostMode.Aggressive => en ? "Aggressive" : "Агрессивный",
            BoostMode.EfficientEnabled => en ? "Efficient Enabled" : "Эффективный",
            BoostMode.EfficientAggressive => en ? "Efficient Aggressive" : "Эффективный агрессивный",
            BoostMode.AggressiveAtGuaranteed => en ? "Aggressive at Guaranteed" : "Агрессивный от гарантированного",
            BoostMode.EfficientAggressiveAtGuaranteed => en ? "Efficient Aggressive at Guaranteed" : "Эффективный агрессивный от гарантированного",
            _ => ((uint)mode).ToString(),
        };
    }

    /// <summary>«Название (число)» — для главного экрана, OSD, трея и диагностики.</summary>
    public static string Display(BoostMode mode) => $"{Name(mode)} ({(uint)mode})";

    public static string Display(uint value) => IsValid(value) ? Display((BoostMode)value) : $"? ({value})";

    /// <summary>Краткая подсказка для выпадающего списка. Без обещаний по температуре/FPS/TDP.</summary>
    public static string Hint(BoostMode mode)
    {
        var en = English;
        return mode switch
        {
            BoostMode.Disabled => en ? "no boost above the base frequency" : "без буста выше базовой частоты",
            BoostMode.Enabled => en ? "standard boost" : "стандартный буст",
            BoostMode.Aggressive => en ? "performance first" : "приоритет производительности",
            BoostMode.EfficientEnabled => en ? "boost with efficiency in mind" : "буст с учётом энергоэффективности",
            BoostMode.EfficientAggressive => en ? "aggressive boost with efficiency in mind" : "агрессивный буст с учётом энергоэффективности",
            BoostMode.AggressiveAtGuaranteed => en ? "aggressive, relative to the guaranteed performance level" : "агрессивный, относительно гарантированного уровня",
            BoostMode.EfficientAggressiveAtGuaranteed => en ? "efficient aggressive, relative to the guaranteed performance level" : "эффективный агрессивный, относительно гарантированного уровня",
            _ => "",
        };
    }

    /// <summary>Дисклеймер: поведение зависит от оборудования; режимы 5 и 6 не являются ограничителями TDP.</summary>
    public static string Disclaimer => English
        ? "Actual behavior depends on the CPU, firmware and Windows power management; some modes may behave identically on some systems. Modes 5 and 6 are not TDP limits."
        : "Фактическое поведение зависит от процессора, прошивки и управления питанием Windows; на некоторых системах часть режимов работает одинаково. Режимы 5 и 6 не являются ограничителями TDP.";
}
