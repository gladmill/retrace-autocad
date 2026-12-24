using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Retrace.Ui;

// NO AutoCAD types in this file (tools/scene-harness hosts it in a plain window to render a picture of it): WPF and Core/ShotMarks only.

/// <summary>The "Test document" group of the Settings window: which markers are drawn on the pictures (each with its lettered bubble and its legend line), the overview page,
/// every picture of a step, and the Word / Excel files. The pictures are saved clean while recording, so all of this is applied when a document is written and can be changed later.</summary>
sealed class TestDocumentGroup
{
    public GroupBox Box { get; }
    readonly Dictionary<char, CheckBox> _markers = new();
    readonly CheckBox _overview = new() { Content = "Overview page", Margin = new Thickness(0, 8, 0, 0), ToolTip = "The document starts with a page that shows the finished drawing, what you need before step 1, what the test makes, the markers and the stages." };
    readonly CheckBox _all = new() { Content = "Show all pictures", Margin = new Thickness(0, 6, 0, 0), ToolTip = "Under the composed picture of each step, also show every picture that was taken during the step. Off: one composed picture per step." };
    public CheckBox Docx { get; }
    public CheckBox Xlsx { get; }

    public TestDocumentGroup(string markers, bool overview, bool all, CheckBox docx, CheckBox xlsx)
    {
        Docx = docx; Xlsx = xlsx;
        var panel = new StackPanel { Margin = new Thickness(6) };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 8),
            Text = "Pictures are saved clean while you record. What is drawn on them is decided when the document is written, so you can change these settings later " +
                   "and write the document again (Open test: Write documents again).",
        });
        panel.Children.Add(new TextBlock { Text = "Markers drawn on the pictures", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
        foreach (var k in Retrace.Core.Markers.All)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Bubble(k));
            row.Children.Add(new TextBlock { Text = Retrace.Core.Markers.Legend(k), VerticalAlignment = VerticalAlignment.Center });
            var box = new CheckBox { Content = row, Margin = new Thickness(18, 3, 0, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Draw this marker on the pictures. The text of the document always says it, with or without the marker on the picture." };
            _markers[k] = box;
            panel.Children.Add(box);
        }
        panel.Children.Add(_overview);
        panel.Children.Add(_all);
        docx.Margin = new Thickness(0, 6, 0, 0);
        xlsx.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(docx);
        panel.Children.Add(xlsx);
        Box = new GroupBox { Header = "Test document", Margin = new Thickness(0, 12, 0, 0), Content = panel };
        Set(markers, overview, all);
    }

    /// <summary>The coloured pill with the marker's letter, as it looks on a picture.</summary>
    static Border Bubble(char k)
    {
        var c = Retrace.Core.Markers.Color(k);
        var color = Color.FromRgb(Convert.ToByte(c.Substring(0, 2), 16), Convert.ToByte(c.Substring(2, 2), 16), Convert.ToByte(c.Substring(4, 2), 16));
        return new Border
        {
            Background = new SolidColorBrush(color), CornerRadius = new CornerRadius(10), MinWidth = 26, Height = 20, Margin = new Thickness(2, 0, 8, 0),
            Child = new TextBlock { Text = k.ToString(), Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 1) },
        };
    }

    public void Set(string markers, bool overview, bool all)
    {
        var m = Retrace.Core.Markers.Clean(markers);
        foreach (var kv in _markers) kv.Value.IsChecked = m.IndexOf(kv.Key) >= 0;
        _overview.IsChecked = overview;
        _all.IsChecked = all;
    }

    /// <summary>The ticked markers, in the legend's order.</summary>
    public string Markers => string.Concat(Retrace.Core.Markers.All.Where(k => _markers[k].IsChecked == true));
    public bool Overview => _overview.IsChecked == true;
    public bool AllPictures => _all.IsChecked == true;

    /// <summary>The group's values as plain objects, for the unsaved-changes check.</summary>
    public object?[] State() => new object?[] { Markers, _overview.IsChecked, _all.IsChecked, Docx.IsChecked, Xlsx.IsChecked };
}
