using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PoE2Modpack.Theming;

namespace PoE2Modpack.Views;

/// <summary>Text with Path of Building's keyword colours: damage types, attributes, defences, rarities.</summary>
public static class PobText
{
    private static readonly ConcurrentDictionary<string, Brush> Brushes = new();

    public static Brush BrushOf(string hex) => Brushes.GetOrAdd(hex, h =>
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h));
        b.Freeze();
        return b;
    });

    public static void Fill(TextBlock tb, string text, Brush baseBrush)
    {
        tb.Inlines.Clear();
        foreach (var seg in PobKeywords.Split(text))
            tb.Inlines.Add(new Run(seg.Text) { Foreground = seg.Color is null ? baseBrush : BrushOf(seg.Color) });
    }

    public static TextBlock Block(string text, Brush? baseBrush = null, double size = 13, FontWeight? weight = null, bool wrap = false)
    {
        var tb = new TextBlock { FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
        Fill(tb, text, baseBrush ?? (Brush)Application.Current.FindResource("TextBrush"));
        return tb;
    }
}
