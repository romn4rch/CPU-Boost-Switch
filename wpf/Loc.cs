using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace CPUBoostSwitch;

/// <summary>
/// Localization. Source strings are written in English directly in the code: Loc.T("Economy").
/// Translations live in embedded JSON files Localization/Strings.&lt;culture&gt;.json
/// ("_language" is the language name in that language, "strings" maps English source → translation).
/// A missing translation falls back to English, so a partial translation never breaks the UI.
/// To add a language, copy Strings.ru-RU.json, rename it (for example Strings.de-DE.json) and translate the values.
/// </summary>
internal static class Loc
{
    public const string SourceLanguage = "en-US";
    private const string ResourcePrefix = "CPUBoostSwitch.Localization.Strings.";

    // Static texts of MainWindow.xaml are written in Russian. This table maps them to English source strings,
    // after which they are translated like any other string. Named elements are filled from code.
    private static readonly Dictionary<string, string> XamlSource = new(StringComparer.Ordinal)
    {
        ["Больше производительности. На ваших условиях."] = "More performance. On your terms.",
        ["Главная"] = "Home",
        ["Профили"] = "Profiles",
        ["Настройки"] = "Settings",
        ["Мониторинг"] = "Monitoring",
        ["Журнал"] = "Log",
        ["О программе"] = "About",
        ["Открыть параметры\nпитания Windows"] = "Open Windows\npower settings",
        ["Переключить светлую и тёмную тему"] = "Toggle light and dark theme",
        ["Управляйте производительностью процессора в один клик"] = "Control processor performance in one click",
        ["Приложение активно"] = "App is running",
        ["Включить или выключить CPU Boost"] = "Turn CPU Boost on or off",
        ["СОСТОЯНИЕ ПРОЦЕССОРА"] = "PROCESSOR STATE",
        ["Быстрые режимы"] = "Quick modes",
        ["Экономия"] = "Economy",
        ["Баланс"] = "Balanced",
        ["Максимум"] = "Maximum",
        ["Boost выключен\nот сети и батареи"] = "Boost off\non AC and battery",
        ["Включён от сети\nвыключен от батареи"] = "On when plugged in,\noff on battery",
        ["Boost включён\nвсегда"] = "Boost always\non",
        ["Состояние питания"] = "Power state",
        ["От сети"] = "Plugged in",
        ["От батареи"] = "On battery",
        ["Текущие параметры"] = "Current readings",
        ["Загрузка ЦП"] = "CPU load",
        ["Частота"] = "Frequency",
        ["Температура"] = "Temperature",
        ["Питание"] = "Power",
        ["Активная схема питания"] = "Active power plan",
        ["Восстановить Windows"] = "Restore Windows",
        ["Изменить…"] = "Change…",
        ["Последние события"] = "Recent events",
        ["Все события"] = "All events",
    };

    private static readonly DependencyProperty SourceTextProperty =
        DependencyProperty.RegisterAttached("SourceText", typeof(string), typeof(Loc));
    private static readonly DependencyProperty SourceToolTipProperty =
        DependencyProperty.RegisterAttached("SourceToolTip", typeof(string), typeof(Loc));

    private static readonly CultureInfo SystemCulture = CultureInfo.CurrentUICulture;
    private static Dictionary<string, string> _strings = new(StringComparer.Ordinal);

    /// <summary>Culture code of the active language, for example en-US or ru-RU.</summary>
    public static string Language { get; private set; } = SourceLanguage;

    /// <summary>Culture used for numbers and dates in the interface.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo(SourceLanguage);

    /// <summary>Available languages: English plus every embedded translation, with names in their own language.</summary>
    public static IReadOnlyList<(string Code, string Name)> Available { get; } = DiscoverLanguages();

    /// <summary>Applies a language setting: "auto" (follow Windows) or a culture code.</summary>
    public static void SetLanguage(string? setting)
    {
        var code = Resolve(setting);
        _strings = code == SourceLanguage ? new Dictionary<string, string>(StringComparer.Ordinal) : LoadStrings(code);
        Language = code;
        try { Culture = CultureInfo.GetCultureInfo(code); }
        catch (CultureNotFoundException) { Culture = CultureInfo.GetCultureInfo(SourceLanguage); }

        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
    }

    /// <summary>Translates an English source string; with arguments it works like string.Format.</summary>
    public static string T(string text, params object?[] args)
    {
        var value = _strings.TryGetValue(text, out var translated) && !string.IsNullOrEmpty(translated) ? translated : text;
        if (args.Length == 0) return value;
        try { return string.Format(Culture, value, args); }
        catch (FormatException) { return string.Format(Culture, text, args); }
    }

    /// <summary>
    /// Translates static texts defined in XAML (TextBlock.Text, string Content, string ToolTip).
    /// The original text is remembered on the element, so the tree can be switched between languages repeatedly.
    /// Named TextBlocks are skipped: their text is set from code.
    /// </summary>
    public static void TranslateTree(DependencyObject? root)
    {
        if (root is null) return;

        if (root is TextBlock text && string.IsNullOrEmpty(text.Name))
        {
            var source = SourceFor(text, SourceTextProperty, text.Text);
            if (source is not null) text.Text = T(source);
        }
        else if (root is ContentControl control && control.Content is string content)
        {
            var source = SourceFor(control, SourceTextProperty, content);
            if (source is not null) control.Content = T(source);
        }

        if (root is FrameworkElement element && element.ToolTip is string tip)
        {
            var source = SourceFor(element, SourceToolTipProperty, tip);
            if (source is not null) element.ToolTip = T(source);
        }

        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().ToList())
            TranslateTree(child);
    }

    private static string? SourceFor(DependencyObject element, DependencyProperty property, string current)
    {
        if (element.GetValue(property) is string stored) return stored;
        if (!XamlSource.TryGetValue(current.Replace("\r\n", "\n"), out var source)) return null;
        element.SetValue(property, source);
        return source;
    }

    private static string Resolve(string? setting)
    {
        if (!string.IsNullOrWhiteSpace(setting) && !setting.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var exact = Available.FirstOrDefault(language => language.Code.Equals(setting, StringComparison.OrdinalIgnoreCase));
            return exact.Code ?? SourceLanguage;
        }

        var system = Available.FirstOrDefault(language => language.Code.Equals(SystemCulture.Name, StringComparison.OrdinalIgnoreCase));
        if (system.Code is not null) return system.Code;
        var sameLanguage = Available.FirstOrDefault(language =>
            language.Code.StartsWith(SystemCulture.TwoLetterISOLanguageName + "-", StringComparison.OrdinalIgnoreCase));
        return sameLanguage.Code ?? SourceLanguage;
    }

    private static IReadOnlyList<(string Code, string Name)> DiscoverLanguages()
    {
        var languages = new List<(string Code, string Name)> { (SourceLanguage, "English") };
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var resource in assembly.GetManifestResourceNames()
                     .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                     .OrderBy(name => name, StringComparer.Ordinal))
        {
            var code = resource[ResourcePrefix.Length..^".json".Length];
            if (code.Equals(SourceLanguage, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var stream = assembly.GetManifestResourceStream(resource);
                if (stream is null) continue;
                using var document = JsonDocument.Parse(stream);
                var name = document.RootElement.TryGetProperty("_language", out var value) ? value.GetString() : null;
                languages.Add((code, string.IsNullOrWhiteSpace(name) ? code : name!));
            }
            catch (Exception error)
            {
                App.WriteCrashLog("Localization", error);
            }
        }
        return languages;
    }

    private static Dictionary<string, string> LoadStrings(string code)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourcePrefix + code + ".json");
            if (stream is null) return result;
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("strings", out var strings) || strings.ValueKind != JsonValueKind.Object) return result;
            foreach (var item in strings.EnumerateObject())
                if (item.Value.ValueKind == JsonValueKind.String) result[item.Name] = item.Value.GetString() ?? "";
        }
        catch (Exception error)
        {
            App.WriteCrashLog("Localization", error);
        }
        return result;
    }
}
