using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Blueprint.Core;

namespace Blueprint.App;

/// <summary>Small helpers shared by the views.</summary>
internal static class Ui
{
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace");

    public static TextBlock Text(string text, double size = 13, bool bold = false, double opacity = 1) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
        Opacity = opacity,
        TextWrapping = TextWrapping.Wrap
    };

    public static Button Button(string text, Action click)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => click();
        return button;
    }

    public static StackPanel Row(params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(6) };
        panel.Children.AddRange(children);
        return panel;
    }

    public static ScrollViewer Scroll(Control content) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    public static Border Card(Control content, string color) => new()
    {
        Background = Brush.Parse(color),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10),
        Margin = new Thickness(4),
        Child = content
    };

    private static string Color(Block block) => block.Source switch
    {
        TypeModel { Kind: TypeKind.Interface } => "#1F5F5B",
        TypeModel { Kind: TypeKind.Struct } => "#4A3B73",
        TypeModel { Kind: TypeKind.Delegate } => "#6B4A24",
        TypeModel { Kind: TypeKind.Record } => "#2C4A7C",
        _ => block.Category switch
        {
            BlockCategory.Class => "#244E7A",
            BlockCategory.Method => "#2F5D3A",
            BlockCategory.Enum => "#7A3B46",
            _ => "#4D5258"
        }
    };

    /// <summary>The square block for one class, method, member or enum.</summary>
    public static Control Square(Block block, Action<object> select)
    {
        var body = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Trimmed(block.Title, 14, true),
                Trimmed(block.Subtitle, 11, false),
                Text(block.Detail, 11, opacity: 0.75)
            }
        };
        var button = new Button
        {
            Width = 160,
            Height = 130,
            Margin = new Thickness(4),
            Padding = new Thickness(10),
            Background = Brush.Parse(Color(block)),
            CornerRadius = new CornerRadius(6),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            Content = body
        };
        ToolTip.SetTip(button, $"{block.Title}\n{block.Subtitle}\n{block.Detail}");
        button.Click += (_, _) => select(block.Source);
        return button;
    }

    private static TextBlock Trimmed(string text, double size, bool bold)
    {
        var block = Text(text, size, bold);
        block.TextWrapping = TextWrapping.NoWrap;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        return block;
    }
}
