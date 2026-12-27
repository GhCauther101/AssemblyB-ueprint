using Avalonia.Controls;
using Blueprint.Core;

namespace Blueprint.App;

/// <summary>Assembly -> classes -> methods and members, shown as soon as something is loaded.</summary>
internal sealed class ExplorerView : DockPanel
{
    private readonly TextBlock _summary = Ui.Text("Open a .dll, .exe, .csproj, .sln or .slnx file.");
    private readonly TreeView _tree = new();

    public ExplorerView(Action<object> select)
    {
        _summary.Margin = new Avalonia.Thickness(8);
        SetDock(_summary, Dock.Top);
        Children.Add(_summary);
        Children.Add(_tree);
        _tree.SelectionChanged += (_, _) =>
        {
            if (_tree.SelectedItem is TreeViewItem { Tag: { } tag }) select(tag);
        };
    }

    public void Show(Workspace workspace, Func<TypeModel, bool> include, string filter)
    {
        var types = workspace.Types.Where(include)
            .Where(t => filter.Length == 0 || t.FullName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || t.Methods.Any(m => m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        _summary.Text =
            $"{workspace.Assemblies.Count} assemblies · {types.Count} types · {types.Sum(t => t.Methods.Count)} methods\n"
            + string.Join("\n", workspace.Messages);

        var byAssembly = types.ToLookup(t => t.AssemblyName);
        _tree.ItemsSource = workspace.Assemblies.Select(a =>
        {
            var item = Lazy($"{a.Name}  ({byAssembly[a.Name].Count()} types)", null,
                () => byAssembly[a.Name].Select(TypeItem));
            item.IsExpanded = true;
            return item;
        }).ToList();
    }

    private static TreeViewItem TypeItem(TypeModel type) =>
        Lazy($"{type.Kind.ToString().ToLowerInvariant()}  {type.FullName}", type, () =>
        [
            Lazy($"Methods ({type.Methods.Count})", null, () => type.Methods.Select(m =>
                new TreeViewItem { Header = m.ShortSignature, Tag = m })),
            Lazy($"Members ({type.Members.Count})", null, () => type.Members.Select(m =>
                new TreeViewItem { Header = $"{m.Kind}: {m.Name}", Tag = m }))
        ]);

    private static TreeViewItem Lazy(string header, object? tag, Func<IEnumerable<TreeViewItem>> children)
    {
        var placeholder = new TreeViewItem { Header = "..." };
        var item = new TreeViewItem { Header = header, Tag = tag, ItemsSource = new[] { placeholder } };
        var loaded = false;
        void Load()
        {
            if (loaded) return;
            loaded = true;
            item.ItemsSource = children().ToList();
        }
        item.PropertyChanged += (_, e) =>
        {
            if (e.Property == TreeViewItem.IsExpandedProperty && item.IsExpanded) Load();
        };
        return item;
    }
}
