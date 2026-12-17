using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CPUBoostSwitch;

/// <summary>Диалог выбора найденных игр: галочка и выбор исполняемого файла для каждой игры.</summary>
internal sealed class GameScanWindow : Window
{
    private static readonly string[] SharedResources =
    {
        "WindowBrush", "SidebarBrush", "CardBrush", "CardAltBrush", "TextBrush", "MutedBrush", "BorderBrush",
        "AccentBrush", "AccentHoverBrush", "AccentSoftBrush", "GoodBrush", "GoodSoftBrush", "BadBrush", "WarnBrush",
        "FlatButton", "CheckBoxStyle", "CardBorder",
    };

    private readonly List<(CheckBox Check, ComboBox Executable)> _rows = new();

    public List<string> SelectedPaths { get; } = new();

    public GameScanWindow(Window owner, IReadOnlyList<ScannedGame> games, ICollection<string> existing)
    {
        Owner = owner;
        Title = Loc.T("Найденные игры");
        Width = 680;
        Height = 580;
        MinWidth = 440;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        foreach (var key in SharedResources)
            if (owner.TryFindResource(key) is { } value) Resources[key] = value;
        SetResourceReference(BackgroundProperty, "WindowBrush");

        var root = new DockPanel { Margin = new Thickness(18) };

        var header = MakeText(
            Loc.F("Найдено игр: {0}. Отметьте нужные и проверьте исполняемый файл. По умолчанию выбран самый крупный файл без лаунчеров, установщиков и античитов.", games.Count),
            13, "MutedBrush");
        header.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var all = MakeButton(Loc.T("Отметить все"));
        all.Click += (_, _) => SetAll(true);
        var none = MakeButton(Loc.T("Снять все"));
        none.Click += (_, _) => SetAll(false);
        var add = MakeButton(Loc.T("Добавить выбранные"));
        add.IsDefault = true;
        add.Click += (_, _) => Accept();
        var cancel = MakeButton(Loc.T("Отмена"));
        cancel.IsCancel = true;
        buttons.Children.Add(all);
        buttons.Children.Add(none);
        buttons.Children.Add(add);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);

        var list = new StackPanel();
        foreach (var game in games) list.Children.Add(BuildRow(game, existing));
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        Content = root;
    }

    private UIElement BuildRow(ScannedGame game, ICollection<string> existing)
    {
        var added = game.Executables.Any(existing.Contains);

        var check = new CheckBox
        {
            IsChecked = !added && game.Confident,
            IsEnabled = !added,
            VerticalAlignment = VerticalAlignment.Center,
            Content = MakeText(added ? Loc.F("{0} — уже добавлена", game.Name) : game.Name, 14, "TextBrush"),
        };
        if (TryFindResource("CheckBoxStyle") is Style checkStyle) check.Style = checkStyle;

        var combo = new ComboBox
        {
            Width = 240,
            IsEnabled = !added,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var path in game.Executables)
            combo.Items.Add(new ComboBoxItem { Content = Path.GetFileName(path), Tag = path, ToolTip = path });
        combo.SelectedIndex = 0;
        DockPanel.SetDock(combo, Dock.Right);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(check);
        var location = MakeText($"{game.Source} · {Path.GetDirectoryName(game.Executables[0])}", 11, "MutedBrush");
        location.TextWrapping = TextWrapping.NoWrap;
        location.TextTrimming = TextTrimming.CharacterEllipsis;
        location.Margin = new Thickness(0, 2, 0, 0);
        info.Children.Add(location);

        var row = new DockPanel();
        row.Children.Add(combo);
        row.Children.Add(info);

        var border = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 6),
            Child = row,
        };
        border.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        if (!added) _rows.Add((check, combo));
        return border;
    }

    private void SetAll(bool value)
    {
        foreach (var (check, _) in _rows) check.IsChecked = value;
    }

    private void Accept()
    {
        SelectedPaths.Clear();
        foreach (var (check, combo) in _rows)
            if (check.IsChecked == true && combo.SelectedItem is ComboBoxItem { Tag: string path })
                SelectedPaths.Add(path);
        DialogResult = true;
    }

    private TextBlock MakeText(string text, double size, string brush)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private Button MakeButton(string text)
    {
        var button = new Button { Content = text, Margin = new Thickness(8, 4, 0, 0), MinWidth = 90, Padding = new Thickness(12, 6, 12, 6) };
        if (TryFindResource("FlatButton") is Style style) button.Style = style;
        return button;
    }
}
