using System.Text;
using Avalonia;
using Avalonia.Controls;
using Blueprint.Core;

namespace Blueprint.App;

/// <summary>Read-only text description of the selected item, including IL for methods.</summary>
internal sealed class DetailView : UserControl
{
    private readonly TextBox _text = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        FontFamily = Ui.Mono,
        FontSize = 12,
        BorderThickness = new Thickness(0)
    };

    public DetailView() => Content = _text;

    public void Clear() => _text.Text = "Nothing selected.";

    public void Show(Workspace workspace, object item)
    {
        var s = new StringBuilder();
        switch (item)
        {
            case TypeModel t:
                s.AppendLine($"{t.Access} {t.Kind.ToString().ToLowerInvariant()} {t.FullName}");
                s.AppendLine($"assembly: {t.AssemblyName}");
                if (t.BaseType is not null) s.AppendLine($"base: {t.BaseType}");
                foreach (var i in t.Interfaces) s.AppendLine($"implements: {i}");
                s.AppendLine().AppendLine($"Members ({t.Members.Count})");
                foreach (var m in t.Members) s.AppendLine("  " + Describe(m));
                s.AppendLine().AppendLine($"Methods ({t.Methods.Count})");
                foreach (var m in t.Methods) s.AppendLine("  " + m.Signature);
                break;

            case MethodModel m:
                s.AppendLine(m.Signature);
                s.AppendLine($"declared in: {m.Owner.FullName}");
                if (m.Warning is not null) s.AppendLine(m.Warning);
                if (!m.HasSymbols) s.AppendLine("No portable PDB: local names and line numbers are unavailable.");
                s.AppendLine().AppendLine("Called by");
                foreach (var e in workspace.Calls.Callers(m))
                    s.AppendLine($"  {e.Caller.Owner.Name}.{e.Caller.Name} ({e.Kind})");
                s.AppendLine().AppendLine("Locals");
                foreach (var l in m.Locals) s.AppendLine($"  [{l.Index}] {l.Type} {l.Name}");
                s.AppendLine().AppendLine($"IL ({m.IlSize} bytes, maxstack {m.MaxStack})");
                foreach (var line in m.Il) s.AppendLine("  " + line);
                break;

            case MemberModel m:
                s.AppendLine(Describe(m));
                s.AppendLine($"declared in: {m.Owner.FullName}");
                break;
        }
        _text.Text = s.ToString();
    }

    private static string Describe(MemberModel m) =>
        m.Kind == MemberKind.EnumValue
            ? $"{m.Name} = {m.ConstantValue}"
            : $"{m.Access}{(m.IsLiteral ? " const" : m.IsStatic ? " static" : "")} {m.Type} {m.Name}" +
              $"{(m.ConstantValue is null ? "" : " = " + m.ConstantValue)}   ({m.Kind})";
}
