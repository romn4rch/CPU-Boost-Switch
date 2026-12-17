using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;

namespace CPUBoostSwitch;

/// <summary>
/// Локализация интерфейса.
///
/// Исходный язык — русский: строки пишутся в коде по-русски и одновременно служат ключами.
/// Переводы лежат в Localization/Strings.&lt;культура&gt;.json (встраиваются в exe):
/// «русская строка»: «перевод». Чтобы добавить язык, достаточно скопировать
/// Strings.en-US.json в Strings.xx-XX.json и перевести значения — в коде ничего менять не нужно.
/// Полноту таблиц проверяет tools/check_l10n.py в CI.
///
/// Ключи с {0}, {1}… — шаблоны: они работают и для F(), и для сообщений, собранных вне
/// интерфейса (тексты исключений из PowerControl, UpdateService и т. п.) — их переводит Msg().
/// Записи, начинающиеся с «_», — служебные («_language» — название языка в списке).
/// </summary>
internal static class Loc
{
    public const string SourceLanguage = "ru-RU";
    public const string Auto = "auto";
    private const string ResourcePrefix = "CPUBoostSwitch.Localization.Strings.";
    private const string ResourceSuffix = ".json";
    private static readonly Regex Placeholder = new(@"\{(\d+)(?:[,:][^}]*)?\}", RegexOptions.Compiled);
    private static readonly Regex Cyrillic = new(@"\p{IsCyrillic}", RegexOptions.Compiled);

    private sealed class Table
    {
        public readonly Dictionary<string, string> Exact = new(StringComparer.Ordinal);
        public readonly List<(Regex Pattern, string Target, int Count)> Templates = new();
    }

    private sealed class Entry
    {
        public string Original = "";
        public string Applied = "";
    }

    private static readonly Dictionary<string, (string Name, Table? Table)> Languages = Discover();
    private static readonly ConditionalWeakTable<DependencyObject, Entry> TextEntries = new();
    private static readonly ConditionalWeakTable<DependencyObject, Entry> HeaderEntries = new();
    private static readonly ConditionalWeakTable<DependencyObject, Entry> ToolTipEntries = new();
    private static readonly object MissingLock = new();
    private static readonly SortedSet<string> Missing = new(StringComparer.Ordinal);
    private static volatile Table? _table;

    /// <summary>Действующий язык интерфейса (например, «en-US»).</summary>
    public static string Current { get; private set; } = SourceLanguage;

    /// <summary>Языки для списка в настройках: исходный русский и все встроенные таблицы перевода.</summary>
    public static IReadOnlyList<(string Code, string Name)> Available =>
        Languages.Select(pair => (Code: pair.Key, Name: pair.Value.Name))
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public static bool IsAvailable(string? code) => code is not null && Languages.ContainsKey(code);

    /// <summary>Включает язык по значению настройки («auto» или код культуры).</summary>
    public static void SetLanguage(string? setting)
    {
        var code = Resolve(setting);
        Current = code;
        _table = Languages.TryGetValue(code, out var language) ? language.Table : null;
    }

    /// <summary>Реальный язык для «auto»: язык Windows, если для него есть перевод, иначе английский.</summary>
    public static string Resolve(string? setting)
    {
        if (setting is not null && setting != Auto && Languages.ContainsKey(setting)) return setting;
        var ui = CultureInfo.CurrentUICulture;
        if (Languages.ContainsKey(ui.Name)) return ui.Name;
        var sameLanguage = Languages.Keys.FirstOrDefault(code =>
            string.Equals(code.Split('-')[0], ui.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase));
        if (sameLanguage is not null) return sameLanguage;
        return Languages.ContainsKey("en-US") ? "en-US" : SourceLanguage;
    }

    /// <summary>Перевод строки интерфейса. Если перевода нет, возвращается исходный текст.</summary>
    public static string T(string source)
    {
        var table = _table;
        if (table is null || string.IsNullOrEmpty(source)) return source;
        if (table.Exact.TryGetValue(source, out var value)) return value;
        NoteMissing(source);
        return source;
    }

    /// <summary>Перевод строки формата с подстановкой значений ({0}, {1:0} и т. д.).</summary>
    public static string F(string source, params object?[] args)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture, T(source), args);
        }
        catch (FormatException)
        {
            // Ошибка в переводе не должна ломать интерфейс: форматируем исходную строку.
            return string.Format(CultureInfo.CurrentCulture, source, args);
        }
    }

    /// <summary>
    /// Перевод готового сообщения, собранного вне интерфейса (например, текста исключения):
    /// точное совпадение, затем построчно, затем по шаблонам с {0}, {1}…
    /// </summary>
    public static string Msg(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var table = _table;
        return table is null ? text : Translate(table, text, 0);
    }

    private static string Translate(Table table, string text, int depth)
    {
        if (table.Exact.TryGetValue(text, out var exact)) return exact;
        var trimmed = text.Trim();
        if (trimmed.Length != text.Length && trimmed.Length > 0 && table.Exact.TryGetValue(trimmed, out var inner))
            return text.Replace(trimmed, inner);
        if (depth > 3 || text.Length == 0) return text;

        if (text.Contains('\n'))
            return string.Join("\n", text.Split('\n').Select(line => Translate(table, line, depth + 1)));

        foreach (var (pattern, target, count) in table.Templates)
        {
            var match = pattern.Match(text);
            if (!match.Success) continue;
            var args = new object?[count];
            for (var i = 0; i < count; i++)
            {
                var group = match.Groups["p" + i];
                args[i] = group.Success ? Translate(table, group.Value, depth + 1) : "";
            }
            try { return string.Format(CultureInfo.CurrentCulture, target, args); }
            catch (FormatException) { return text; }
        }

        if (text.Contains(", "))
        {
            var parts = text.Split(", ");
            var translated = parts.Select(part => Translate(table, part, depth + 1)).ToArray();
            if (!parts.SequenceEqual(translated)) return string.Join(", ", translated);
        }
        return text;
    }

    /// <summary>
    /// Переводит тексты, заданные в XAML (TextBlock, Run, содержимое и заголовки элементов, подсказки).
    /// Исходный текст запоминается при первом проходе, поэтому язык можно переключать туда и обратно
    /// без перезапуска. Если код сам изменил текст элемента, новый текст становится исходным.
    /// </summary>
    public static void TranslateTree(DependencyObject root)
    {
        switch (root)
        {
            case TextBlock block when block.Inlines.Count == 0 || (block.Inlines.Count == 1 && block.Inlines.FirstInline is Run):
                if (!BindingOperations.IsDataBound(block, TextBlock.TextProperty))
                    Apply(block, TextEntries, block.Text, value => block.Text = value);
                TranslateToolTip(block);
                return; // единственный Run уже обработан вместе с TextBlock
            case Run run:
                if (!BindingOperations.IsDataBound(run, Run.TextProperty))
                    Apply(run, TextEntries, run.Text, value => run.Text = value);
                return;
            case HeaderedContentControl headered when headered.Header is string header:
                Apply(headered, HeaderEntries, header, value => headered.Header = value);
                break;
        }
        if (root is ContentControl control && control.Content is string content)
            Apply(control, TextEntries, content, value => control.Content = value);
        TranslateToolTip(root);

        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            TranslateTree(child);
    }

    private static void TranslateToolTip(DependencyObject target)
    {
        if (target is FrameworkElement element && element.ToolTip is string tip)
            Apply(element, ToolTipEntries, tip, value => element.ToolTip = value);
    }

    private static void Apply(DependencyObject target, ConditionalWeakTable<DependencyObject, Entry> entries, string current, Action<string> set)
    {
        if (!entries.TryGetValue(target, out var entry))
        {
            entry = new Entry { Original = current, Applied = current };
            entries.Add(target, entry);
        }
        else if (!string.Equals(current, entry.Applied, StringComparison.Ordinal))
        {
            entry.Original = current; // текст изменил код — он и становится исходным
        }
        var translated = Msg(entry.Original);
        if (!string.Equals(translated, current, StringComparison.Ordinal)) set(translated);
        entry.Applied = translated;
    }

    private static void NoteMissing(string source)
    {
        if (!Cyrillic.IsMatch(source)) return;
        lock (MissingLock) Missing.Add(source);
    }

    /// <summary>
    /// Пишет строки без перевода, встретившиеся за сеанс, в
    /// %LOCALAPPDATA%\CPUBoostSwitch\missing-translations.&lt;язык&gt;.json — готовый список для переводчиков.
    /// </summary>
    public static void WriteMissing()
    {
        try
        {
            string[] lines;
            lock (MissingLock) lines = Missing.ToArray();
            if (lines.Length == 0 || Current == SourceLanguage) return;
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CPUBoostSwitch");
            Directory.CreateDirectory(folder);
            var json = JsonSerializer.Serialize(lines.ToDictionary(line => line, _ => ""), new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            File.WriteAllText(Path.Combine(folder, $"missing-translations.{Current}.json"), json, new UTF8Encoding(false));
        }
        catch { }
    }

    private static Dictionary<string, (string Name, Table? Table)> Discover()
    {
        var result = new Dictionary<string, (string, Table?)>(StringComparer.OrdinalIgnoreCase)
        {
            [SourceLanguage] = ("Русский", null),
        };

        // 1. Словари, встроенные в exe.
        var assembly = Assembly.GetExecutingAssembly();
        var embedded = 0;
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !resource.EndsWith(ResourceSuffix, StringComparison.Ordinal)) continue;
            var code = resource[ResourcePrefix.Length..^ResourceSuffix.Length];
            embedded++;
            try
            {
                using var stream = assembly.GetManifestResourceStream(resource);
                if (stream is not null) Load(result, code, stream);
            }
            catch (Exception error)
            {
                App.WriteCrashLog("Localization " + code, error);
            }
        }

        // 2. Запасной путь: Localization\Strings.<культура>.json рядом с exe.
        //    Встроенный словарь важнее, файл берётся только для языков, которых в exe нет.
        try
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "Localization");
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "Strings.*.json"))
                {
                    var name = Path.GetFileName(file);
                    var code = name["Strings.".Length..^ResourceSuffix.Length];
                    if (result.ContainsKey(code)) continue;
                    try
                    {
                        using var stream = File.OpenRead(file);
                        Load(result, code, stream);
                    }
                    catch (Exception error)
                    {
                        App.WriteCrashLog("Localization file " + code, error);
                    }
                }
            }
        }
        catch { }

        if (embedded == 0)
            App.WriteCrashLog("Localization", new InvalidOperationException(
                "No embedded translation tables (" + ResourcePrefix + "*" + ResourceSuffix + ") found in the executable."));
        return result;
    }

    private static void Load(Dictionary<string, (string Name, Table? Table)> result, string code, Stream stream)
    {
        if (string.Equals(code, SourceLanguage, StringComparison.OrdinalIgnoreCase)) return;
        var strings = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>();
        var name = strings.TryGetValue("_language", out var languageName) && !string.IsNullOrWhiteSpace(languageName) ? languageName : code;
        result[code] = (name, Build(strings));
    }

    private static Table Build(Dictionary<string, string> strings)
    {
        var table = new Table();
        var templates = new List<(Regex Pattern, string Target, int Count, int Literal)>();
        foreach (var (key, value) in strings)
        {
            if (key.StartsWith('_') || string.IsNullOrEmpty(value)) continue;
            table.Exact[key] = value;

            var matches = Placeholder.Matches(key);
            if (matches.Count == 0) continue;
            var pattern = new StringBuilder("^");
            var seen = new HashSet<int>();
            var last = 0;
            var count = 0;
            foreach (Match match in matches)
            {
                pattern.Append(Regex.Escape(key[last..match.Index]));
                var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                pattern.Append(seen.Add(index) ? $"(?<p{index}>.+?)" : $"\\k<p{index}>");
                count = Math.Max(count, index + 1);
                last = match.Index + match.Length;
            }
            pattern.Append(Regex.Escape(key[last..])).Append('$');
            var literal = key.Length - matches.Sum(match => match.Length);
            if (literal < 3) continue; // шаблон из одних подстановок совпал бы с чем угодно
            templates.Add((new Regex(pattern.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant), value, count, literal));
        }
        // Сначала самые конкретные шаблоны (с самым длинным постоянным текстом).
        foreach (var template in templates.OrderByDescending(item => item.Literal))
            table.Templates.Add((template.Pattern, template.Target, template.Count));
        return table;
    }
}
