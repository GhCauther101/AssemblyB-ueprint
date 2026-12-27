using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Blueprint.Core;

namespace Blueprint.App;

/// <summary>A tab of square blocks with two-level grouping.</summary>
internal sealed class BoardView : DockPanel
{
    private const int PageSize = 200;
    private readonly ComboBox _first = Picker();
    private readonly ComboBox _then = Picker();
    private readonly TextBlock _count = Ui.Text("", opacity: 0.7);
    private readonly StackPanel _groups = new() { Spacing = 4, Margin = new Thickness(6) };
    private readonly Action<object> _select;
    private List<Block> _blocks = [];

    public BoardView(GroupBy first, GroupBy then, Action<object> select)
    {
        _select = select;
        _first.SelectedItem = first;
        _then.SelectedItem = then;
        _first.SelectionChanged += (_, _) => Render();
        _then.SelectionChanged += (_, _) => Render();
        _count.VerticalAlignment = VerticalAlignment.Center;

        var bar = Ui.Row(Label("Group by"), _first, Label("then by"), _then, _count);
        SetDock(bar, Dock.Top);
        Children.Add(bar);
        Children.Add(Ui.Scroll(_groups));
    }

    private static TextBlock Label(string text)
    {
        var label = Ui.Text(text);
        label.VerticalAlignment = VerticalAlignment.Center;
        return label;
    }

    private static ComboBox Picker() => new() { ItemsSource = Enum.GetValues<GroupBy>(), Width = 150 };

    public void Show(List<Block> blocks)
    {
        _blocks = blocks;
        Render();
    }

    private void Render()
    {
        if (_first.SelectedItem is not GroupBy first || _then.SelectedItem is not GroupBy then) return;
        _count.Text = $"{_blocks.Count} blocks";
        _groups.Children.Clear();
        var groups = Grouping.Group(_blocks, first, then);
        foreach (var group in groups) _groups.Children.Add(Section(group, groups.Count <= 6));
    }

    // Group contents are built only when opened, which keeps large assemblies responsive.
    private Expander Section(BlockGroup group, bool open)
    {
        var expander = new Expander
        {
            Header = $"{group.Name}  ({group.Count})",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        void Fill()
        {
            if (expander.Content is not null) return;
            if (group.Children.Count > 0)
            {
                var panel = new StackPanel { Spacing = 4 };
                foreach (var child in group.Children) panel.Children.Add(Section(child, group.Children.Count <= 6));
                expander.Content = panel;
            }
            else expander.Content = Blocks(group.Blocks);
        }
        expander.PropertyChanged += (_, e) =>
        {
            if (e.Property == Expander.IsExpandedProperty && expander.IsExpanded) Fill();
        };
        expander.IsExpanded = open;
        if (open) Fill();
        return expander;
    }

    private Control Blocks(List<Block> blocks)
    {
        var wrap = new WrapPanel();
        var panel = new StackPanel();
        var shown = 0;
        var more = new Button();
        void Add()
        {
            foreach (var block in blocks.Skip(shown).Take(PageSize)) wrap.Children.Add(Ui.Square(block, _select));
            shown = Math.Min(blocks.Count, shown + PageSize);
            more.Content = $"Show more ({blocks.Count - shown} left)";
            more.IsVisible = shown < blocks.Count;
        }
        more.Click += (_, _) => Add();
        panel.Children.Add(wrap);
        panel.Children.Add(more);
        Add();
        return panel;
    }
}
