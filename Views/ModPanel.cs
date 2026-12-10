using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PoE2Modpack.RegexTools;

namespace PoE2Modpack.Views;

/// <summary>A titled, bordered panel with a checkbox list of entries, optional filter box, Any/All toggle and min-value boxes.</summary>
public sealed class ModPanel : Border
{
    public event Action? Changed;
    private readonly List<(ModEntry Entry, CheckBox Cb, TextBox Min, UIElement Row)> _rows = new();
    private readonly StackPanel _list = new();
    private readonly TextBox? _filter;
    private readonly RadioButton? _any, _all;

    public string Title { get; }
    public IReadOnlyList<ModEntry> Entries { get; }
    public MatchMode Mode => _all?.IsChecked == true ? MatchMode.All : MatchMode.Any;

    private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

    public ModPanel(string title, IReadOnlyList<ModEntry> entries, bool filter = false, bool modeToggle = false,
                    string allLabel = "All", double maxListHeight = double.PositiveInfinity)
    {
        Title = title; Entries = entries;
        BorderBrush = Res("LineBrush"); BorderThickness = new Thickness(1);
        Background = Res("PanelBrush"); Margin = new Thickness(0, 0, 8, 8); Padding = new Thickness(10);

        var root = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (modeToggle)
        {
            var mode = new StackPanel { Orientation = Orientation.Horizontal };
            _any = new RadioButton { Content = "Any", IsChecked = true, GroupName = Guid.NewGuid().ToString(), Margin = new Thickness(0, 0, 8, 0) };
            _all = new RadioButton { Content = allLabel, GroupName = _any.GroupName };
            mode.Children.Add(new TextBlock { Text = "Match", Foreground = Res("DimTextBrush"), Margin = new Thickness(0, 0, 8, 0) });
            mode.Children.Add(_any); mode.Children.Add(_all);
            DockPanel.SetDock(mode, Dock.Right);
            head.Children.Add(mode);
            _any.Checked += (_, _) => Changed?.Invoke();
            _all.Checked += (_, _) => Changed?.Invoke();
        }
        head.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Foreground = Res("DimTextBrush"), FontWeight = FontWeights.Bold });
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        if (filter)
        {
            _filter = new TextBox { Margin = new Thickness(0, 0, 0, 8), ToolTip = "Filter" };
            _filter.TextChanged += (_, _) => ApplyFilter();
            DockPanel.SetDock(_filter, Dock.Top);
            root.Children.Add(_filter);
        }

        foreach (var e in entries) AddRow(e);
        root.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = maxListHeight });
        Child = root;
    }

    private void AddRow(ModEntry m)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = m.Text.Replace("#", m.TierMin is { } lo && m.TierMax is { } hi && lo != hi ? $"({lo}-{hi})" : "#");
        var cb = new CheckBox
        {
            Content = PobText.Block(label, Res("TextBrush"), 13, null, true), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = m.Extra is { Count: > 0 } ? string.Join("\n", m.Extra) : null
        };
        bool numeric = m.Text.Contains('#') && m.Kind != "base";
        var min = new TextBox { Width = 48, Visibility = numeric ? Visibility.Visible : Visibility.Hidden, ToolTip = "Minimum value (optional)" };
        Grid.SetColumn(min, 1);
        g.Children.Add(cb); g.Children.Add(min);
        _list.Children.Add(g);
        _rows.Add((m, cb, min, g));
        cb.Checked += (_, _) => Changed?.Invoke();
        cb.Unchecked += (_, _) => Changed?.Invoke();
        min.TextChanged += (_, _) => Changed?.Invoke();
    }

    private string _globalFilter = "";

    /// <summary>The text of the page-wide search box. Combined with this panel's own filter: an entry must satisfy both.</summary>
    public void SetGlobalFilter(string text) { _globalFilter = text.Trim().ToLowerInvariant(); ApplyFilter(); }

    public bool HasSelection => _rows.Any(r => r.Cb.IsChecked == true);

    /// <summary>Every word of the query must appear somewhere in the entry's text, in any order.</summary>
    internal static bool Matches(string haystackLower, string queryLower) =>
        queryLower.Length == 0 || queryLower.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(haystackLower.Contains);

    private void ApplyFilter()
    {
        var local = _filter?.Text.Trim().ToLowerInvariant() ?? "";
        int shown = 0;
        foreach (var r in _rows)
        {
            var hay = string.Join(" ", r.Entry.AllLines).ToLowerInvariant();
            bool ok = Matches(hay, local) && Matches(hay, _globalFilter);
            r.Row.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            if (ok) shown++;
        }
        // While the page-wide search is active, a panel with no match is hidden, unless something in it is ticked (it still counts toward the pattern).
        Visibility = _globalFilter.Length == 0 || shown > 0 || HasSelection ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <param name="roundDown">Round minimums down to the nearest 10 (shorter patterns).</param>
    public IReadOnlyList<Selection> Selections(bool roundDown = false)
    {
        var list = new List<Selection>();
        foreach (var r in _rows)
        {
            if (r.Cb.IsChecked != true) continue;
            int? min = int.TryParse(r.Min.Text.Trim(), out var v) && v >= 0 ? v : null;
            if (roundDown && min is >= 10) min = min / 10 * 10;
            list.Add(new Selection(r.Entry, min));
        }
        return list;
    }

    /// <summary>What a preset stores for a panel: the match mode and each ticked entry with its minimum value.</summary>
    public sealed record PanelItem(string Key, string Min);
    public sealed record PanelState(bool All, List<PanelItem> Items);

    private static string KeyOf(ModEntry e) => e.Id + "\u001f" + e.Text;

    public string GetState() => JsonSerializer.Serialize(new PanelState(
        Mode == MatchMode.All,
        _rows.Where(r => r.Cb.IsChecked == true).Select(r => new PanelItem(KeyOf(r.Entry), r.Min.Text.Trim())).ToList()));

    /// <summary>Restores a saved state. Returns how many saved entries are no longer in this panel (for example after a game-data update).</summary>
    public int SetState(string json)
    {
        PanelState? st;
        try { st = JsonSerializer.Deserialize<PanelState>(json); } catch (JsonException) { return 0; }
        if (st is null) return 0;
        Clear();
        if (st.All && _all is not null) _all.IsChecked = true;
        int missing = 0;
        foreach (var item in st.Items)
        {
            var row = _rows.FirstOrDefault(r => KeyOf(r.Entry) == item.Key);
            if (row.Cb is null) { missing++; continue; }
            row.Cb.IsChecked = true;
            row.Min.Text = item.Min ?? "";
        }
        return missing;
    }

    public void Clear()
    {
        foreach (var r in _rows) { r.Cb.IsChecked = false; r.Min.Text = ""; }
        if (_filter is not null) _filter.Text = "";
        if (_any is not null) _any.IsChecked = true;
    }
}
