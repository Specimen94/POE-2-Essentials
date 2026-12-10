using System.Windows;
using System.Windows.Controls;

namespace PoE2Modpack.Views;

/// <summary>A scrolling list that only builds the rows currently on screen (plus a few spare), so a category with
/// hundreds of rows costs the same as one with twenty. Rows have a fixed height. The scroll bar is always shown so a header
/// above the list can leave exactly its width free and stay lined up with the rows.</summary>
public sealed class VirtualList : Grid
{
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Canvas _canvas = new();
    private readonly Dictionary<int, FrameworkElement> _rows = new();
    private int _count;

    public double RowHeight { get; set; } = 38;
    public Func<int, FrameworkElement>? Build { get; set; }

    public VirtualList()
    {
        _scroll.Content = _canvas;
        Children.Add(_scroll);
        _scroll.ScrollChanged += (_, _) => Refresh();
        SizeChanged += (_, _) => Refresh();
        _canvas.SizeChanged += (_, _) => { foreach (var r in _rows.Values) r.Width = _canvas.ActualWidth; };
    }

    /// <summary>Replace the contents (new filter, new sort, new category) and go back to the top.</summary>
    public void SetCount(int count)
    {
        _count = count;
        _canvas.Height = count * RowHeight;
        Reset();
        _scroll.ScrollToTop();
        Refresh();
    }

    /// <summary>Rebuild the visible rows but keep the scroll position (for example after selecting a row).</summary>
    public void Rebuild() { Reset(); Refresh(); }

    private void Reset() { _canvas.Children.Clear(); _rows.Clear(); }

    private void Refresh()
    {
        if (Build is null || _count == 0 || ActualHeight <= 0) return;
        double top = _scroll.VerticalOffset;
        int first = Math.Max(0, (int)(top / RowHeight) - 4);
        int last = Math.Min(_count - 1, (int)((top + ActualHeight) / RowHeight) + 4);

        foreach (var i in _rows.Keys.Where(i => i < first || i > last).ToList())
        {
            _canvas.Children.Remove(_rows[i]); _rows.Remove(i);
        }
        for (int i = first; i <= last; i++)
        {
            if (_rows.ContainsKey(i)) continue;
            var el = Build(i);
            el.Height = RowHeight; el.Width = _canvas.ActualWidth;
            Canvas.SetTop(el, i * RowHeight);
            _canvas.Children.Add(el); _rows[i] = el;
        }
    }
}
