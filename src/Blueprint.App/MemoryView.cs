using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blueprint.Core;

namespace Blueprint.App;

/// <summary>Draws memory maps as stacked blocks whose height grows with size.</summary>
internal sealed class MemoryView : UserControl
{
    private readonly StackPanel _content = new() { Margin = new Thickness(8), Spacing = 4 };
    private readonly Action<object> _select;

    public MemoryView(Action<object> select)
    {
        _select = select;
        Content = Ui.Scroll(_content);
    }

    public void Clear()
    {
        _content.Children.Clear();
        _content.Children.Add(Ui.Text("Select a class or method to see its memory blueprint."));
    }

    public void Show(Workspace workspace, TypeModel type)
    {
        Draw(workspace.Layout.ForType(type));
        if (type.Methods.Count == 0) return;
        _content.Children.Add(Ui.Text("Method frames", 15, true));
        var wrap = new WrapPanel();
        foreach (var method in type.Methods)
        {
            var button = Ui.Button(method.ShortSignature, () => _select(method));
            button.Margin = new Thickness(3);
            wrap.Children.Add(button);
        }
        _content.Children.Add(wrap);
    }

    public void Show(Workspace workspace, MethodModel method)
    {
        Draw(workspace.Layout.ForMethod(method));
        _content.Children.Add(Ui.Button($"Layout of {method.Owner.Name}", () => _select(method.Owner)));
    }

    private void Draw(MemoryMap map)
    {
        _content.Children.Clear();
        _content.Children.Add(Ui.Text(map.Title, 16, true));
        _content.Children.Add(Ui.Text(map.Note, 12, opacity: 0.7));
        if (map.Sections.Count == 0)
            _content.Children.Add(Ui.Text("No storage of its own (interface or static class without fields)."));

        foreach (var section in map.Sections)
        {
            _content.Children.Add(Ui.Text($"{section.Title} · {section.TotalBytes} bytes", 14, true));
            var stack = new StackPanel { Width = 560, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var segment in section.Segments) stack.Children.Add(Cell(segment));
            _content.Children.Add(stack);
        }
    }

    private static Control Cell(Segment segment)
    {
        var offset = segment.Offset is { } o ? $"{(o < 0 ? "-" : "+")}{Math.Abs(o),-4}" : "     ";
        var type = segment.TypeName.Length > 0 ? $" : {segment.TypeName}" : "";
        var text = Ui.Text($"{offset} {segment.Label}{type}   [{segment.Size} B{(segment.Estimated ? ", approx." : "")}]",
            12);
        text.FontFamily = Ui.Mono;
        text.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            MinHeight = Math.Clamp(segment.Size * 4, 26, 120),
            Padding = new Thickness(8, 2),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Black,
            Background = Brush.Parse(segment.Region switch
            {
                Region.Header => "#6A4C93",
                Region.MethodTable => "#8A5A2B",
                Region.Field => "#245C7A",
                Region.Padding => "#3A3A3A",
                Region.Static => "#7A3B46",
                Region.Argument => "#2F5D3A",
                Region.Local => "#2C4A7C",
                Region.Control => "#6E5F1E",
                _ => "#45505A"
            }),
            Child = text
        };
    }
}
