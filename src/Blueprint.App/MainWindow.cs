using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Blueprint.Core;

namespace Blueprint.App;

public sealed class MainWindow : Window
{
    private readonly TextBox _path = new() { Width = 460, PlaceholderText = "Path to .dll / .exe / .csproj / .sln / .slnx" };
    private readonly TextBox _filter = new() { Width = 220, PlaceholderText = "Filter by name" };
    private readonly CheckBox _generated = new() { Content = "Compiler-generated" };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
    private readonly TabControl _tabs = new();
    private readonly DetailView _detail = new();

    private readonly ExplorerView _explorer;
    private readonly BoardView _classes, _methods, _members, _enums;
    private readonly CallStackView _stack;
    private readonly MemoryView _memory;
    private readonly TabItem _stackTab, _memoryTab;

    private Workspace _workspace = new();
    private bool _loading;

    public MainWindow(string? startPath)
    {
        Title = "Assembly Blueprint";
        Width = 1400;
        Height = 850;

        _explorer = new ExplorerView(Select);
        _classes = new BoardView(GroupBy.Namespace, GroupBy.Kind, Select);
        _methods = new BoardView(GroupBy.DeclaringType, GroupBy.None, Select);
        _members = new BoardView(GroupBy.DeclaringType, GroupBy.Kind, Select);
        _enums = new BoardView(GroupBy.Namespace, GroupBy.None, Select);
        _stack = new CallStackView(Select);
        _memory = new MemoryView(Select);
        _stackTab = Tab("Call Stack", _stack);
        _memoryTab = Tab("Memory", _memory);

        _tabs.ItemsSource = new[]
        {
            Tab("Explorer", _explorer), Tab("Classes", _classes), Tab("Methods", _methods),
            Tab("Members", _members), Tab("Enums", _enums), _stackTab, _memoryTab
        };

        var toolbar = Ui.Row(Ui.Button("Open...", Browse), _path, Ui.Button("Load", () => Load(_path.Text)),
            _filter, _generated, _status);
        DockPanel.SetDock(toolbar, Dock.Top);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,5,400") };
        var splitter = new GridSplitter { Background = Brushes.DimGray };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(_detail, 2);
        body.Children.Add(_tabs);
        body.Children.Add(splitter);
        body.Children.Add(_detail);

        Content = new DockPanel { Children = { toolbar, body } };

        _filter.TextChanged += (_, _) => Refresh();
        _generated.IsCheckedChanged += (_, _) => Refresh();
        _stack.Reset(_workspace);
        _memory.Clear();
        _detail.Clear();

        if (startPath is not null) Opened += (_, _) => Load(startPath);
    }

    private static TabItem Tab(string header, Control content) => new() { Header = header, Content = content };

    private async void Browse()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open assembly, project or solution",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(".NET")
                {
                    Patterns = ["*.dll", "*.exe", "*.csproj", "*.fsproj", "*.vbproj", "*.sln", "*.slnx"]
                }
            ]
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) Load(path);
    }

    private async void Load(string? path)
    {
        path = path?.Trim().Trim('"');
        if (string.IsNullOrEmpty(path) || _loading) return;
        _loading = true;
        _path.Text = path;
        _status.Text = "Loading...";
        try
        {
            _workspace = await Task.Run(() => Workspace.Load(path));
            _stack.Reset(_workspace);
            _memory.Clear();
            _detail.Clear();
            Refresh();
            _status.Text = _workspace.Assemblies.Count > 0 ? "Loaded" : "Nothing loaded (see Explorer)";
            _tabs.SelectedIndex = 0;
        }
        catch (Exception e) // async void: an escaping exception would end the app.
        {
            _status.Text = $"Load failed: {e.Message}";
        }
        finally
        {
            _loading = false;
        }
    }

    private void Refresh()
    {
        var filter = _filter.Text?.Trim() ?? "";
        var all = _generated.IsChecked == true;
        bool Include(TypeModel t) => all || !t.IsCompilerGenerated;

        List<Block> Visible(IEnumerable<Block> blocks) =>
            [.. blocks.Where(b => (all || !b.IsCompilerGenerated) && b.Matches(filter))];

        _explorer.Show(_workspace, Include, filter);
        _classes.Show(Visible(_workspace.Types.Where(t => t.Kind != TypeKind.Enum).Select(Grouping.For)));
        _methods.Show(Visible(_workspace.Methods.Select(Grouping.For)));
        _members.Show(Visible(_workspace.Members.Where(m => m.Kind != MemberKind.EnumValue).Select(Grouping.For)));
        _enums.Show(Visible(_workspace.Types.Where(t => t.Kind == TypeKind.Enum).Select(Grouping.For)));
    }

    /// <summary>Selecting anything updates the detail pane, call stack and memory diagram.</summary>
    private void Select(object item)
    {
        _detail.Show(_workspace, item);
        switch (item)
        {
            case TypeModel type:
                _memory.Show(_workspace, type);
                break;
            case MethodModel method:
                _stack.Show(method);
                _memory.Show(_workspace, method);
                break;
            case MemberModel member:
                _memory.Show(_workspace, member.Owner);
                break;
        }
    }
}
