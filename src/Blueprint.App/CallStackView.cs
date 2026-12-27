using Avalonia;
using Avalonia.Controls;
using Blueprint.Core;

namespace Blueprint.App;

/// <summary>Reconstructs the possible call stacks into a method, or maps a pasted stack trace.</summary>
internal sealed class CallStackView : DockPanel
{
    private readonly Action<object> _select;
    private readonly TextBox _trace = new()
    {
        AcceptsReturn = true,
        Height = 90,
        PlaceholderText = "Optional: paste a .NET exception stack trace here, then press Reconstruct"
    };
    private readonly ComboBox _paths = new() { Width = 520 };
    private readonly StackPanel _frames = new() { Margin = new Thickness(6) };
    private List<List<StackFrameInfo>> _stacks = [];
    private Workspace _workspace = new();
    private MethodModel? _target;

    public CallStackView(Action<object> select)
    {
        _select = select;
        var top = new StackPanel
        {
            Margin = new Thickness(6),
            Spacing = 6,
            Children =
            {
                _trace,
                Ui.Row(Ui.Button("Reconstruct from trace", FromTrace), _paths)
            }
        };
        SetDock(top, Dock.Top);
        Children.Add(top);
        Children.Add(Ui.Scroll(_frames));
        _paths.SelectionChanged += (_, _) => RenderPath();
    }

    public void Reset(Workspace workspace)
    {
        _workspace = workspace;
        _target = null;
        _stacks = [];
        _paths.ItemsSource = null;
        _frames.Children.Clear();
        _frames.Children.Add(Ui.Text("Select a method to see how it can be reached."));
    }

    public void Show(MethodModel method)
    {
        _target = method;
        _stacks = _workspace.Calls.StacksTo(method);
        _paths.ItemsSource = _stacks.Select((s, i) =>
            $"Path {i + 1}: {s[0].Method.Owner.Name}.{s[0].Method.Name}  ({s.Count} frames)").ToList();
        _paths.SelectedIndex = 0;
        RenderPath();
    }

    private void RenderPath()
    {
        var index = _paths.SelectedIndex;
        if (_target is null || index < 0 || index >= _stacks.Count) return;
        _frames.Children.Clear();
        _frames.Children.Add(Ui.Text(
            "Static reconstruction: these paths exist in the code. Values are the expressions passed, " +
            "not runtime values. Outermost frame first.", opacity: 0.7));

        var stack = _stacks[index];
        for (var i = 0; i < stack.Count; i++)
            _frames.Children.Add(Frame(i, stack[i].Method, stack[i].Via));

        _frames.Children.Add(Ui.Text($"Calls made by {_target.Name}", 15, true));
        foreach (var call in _target.Calls)
            _frames.Children.Add(Ui.Text(
                $"IL_{call.Offset:x4}  {call.Kind}  {call.TargetDisplay}({string.Join(", ", call.Arguments)})"));
    }

    private Control Frame(int depth, MethodModel method, CallEdge? via)
    {
        var panel = new StackPanel { Spacing = 3 };
        panel.Children.Add(Ui.Text($"#{depth}  {method.Signature}", 13, true));
        if (via is not null)
            panel.Children.Add(Ui.Text(
                $"↳ {via.Kind} from {via.Caller.Name}" +
                (via.Site?.SourceLocation is { } at ? $" at {at}" : ""), 12, opacity: 0.8));

        if (via?.Site is { Arguments.Count: > 0 } site)
        {
            var names = method.Parameters.Select(p => p.Name).ToList();
            if (!method.IsStatic && site.Kind != "newobj") names.Insert(0, "this");
            foreach (var (name, value) in names.Zip(site.Arguments))
                panel.Children.Add(Mono($"   arg    {name} = {value}"));
        }
        else
        {
            foreach (var p in method.Parameters)
                panel.Children.Add(Mono($"   arg    {p.Type} {p.Name}"));
        }

        foreach (var local in method.Locals)
            panel.Children.Add(Mono($"   local  {local.Type} {local.Name}"));

        var card = Ui.Card(panel, method == _target ? "#3D5A2E" : "#2B3440");
        card.DoubleTapped += (_, _) => _select(method);
        ToolTip.SetTip(card, "Double-click for details");
        return card;
    }

    private static TextBlock Mono(string text)
    {
        var block = Ui.Text(text, 12);
        block.FontFamily = Ui.Mono;
        return block;
    }

    private void FromTrace()
    {
        var parsed = _workspace.Calls.ParseStackTrace(_trace.Text ?? "");
        _stacks = [];
        _paths.ItemsSource = null;
        _target = null;
        _frames.Children.Clear();
        if (parsed.Count == 0)
        {
            _frames.Children.Add(Ui.Text("No lines of the form 'at Namespace.Type.Method(...)' were found."));
            return;
        }

        MethodModel? previous = null;
        var depth = 0;
        foreach (var (line, method) in parsed)
        {
            if (method is null)
                _frames.Children.Add(Ui.Card(Ui.Text($"#{depth}  (not in loaded assemblies) {line}"), "#444444"));
            else
            {
                var via = previous is null ? null
                    : _workspace.Calls.Callers(method).FirstOrDefault(e => e.Caller == previous);
                _frames.Children.Add(Frame(depth, method, via));
            }
            previous = method;
            depth++;
        }
    }
}
