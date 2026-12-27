using Blueprint.Core;

// Usage: dotnet run --project tests/Blueprint.Tests            (run the checks)
//        dotnet run --project tests/Blueprint.Tests -- <path>  (summarise any dll/csproj/sln)
if (args.Length > 0)
{
    var loaded = Workspace.Load(args[0]);
    loaded.Messages.ForEach(Console.WriteLine);
    Console.WriteLine($"{loaded.Assemblies.Count} assemblies, {loaded.Types.Count} types, " +
                      $"{loaded.Methods.Count} methods, {loaded.Members.Count} members, " +
                      $"{loaded.Methods.Count(m => m.Warning is not null)} undecoded bodies");
    return 0;
}

var root = AppContext.BaseDirectory;
while (!File.Exists(Path.Combine(root, "AssemblyBlueprint.slnx"))) root = Path.GetDirectoryName(root)!;

var failures = 0;
void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
    if (!ok) failures++;
}

var ws = Workspace.Load(Path.Combine(root, "samples/SampleApp/SampleApp.csproj"));
TypeModel Type(string name) => ws.Types.Single(t => t.Name == name);
MethodModel Method(string type, string name) => Type(type).Methods.Single(m => m.Name == name);

Check("csproj resolves to built dll", ws.Assemblies.Count == 1 && ws.Assemblies[0].Path.EndsWith("SampleApp.dll"));
Check("type kinds", Type("OrderState").Kind == TypeKind.Enum && Type("Money").Kind == TypeKind.Struct
                    && Type("INotifier").Kind == TypeKind.Interface);
Check("enum values", Type("OrderState").Members.Select(m => $"{m.Name}={m.ConstantValue}")
    .SequenceEqual(["New=0", "Paid=1", "Shipped=2"]));

var place = Method("OrderService", "Place");
Check("parameter names", place.Parameters.Select(p => p.Name).SequenceEqual(["customer", "quantity"]));
Check("local names from pdb", place.Locals.Any(l => l.Name == "price"));
var pay = place.Calls.Single(c => c.TargetDisplay == "OrderService.Pay");
Check("call arguments traced", pay.Arguments.SequenceEqual(["this", "order", "price"]));
Check("source line", pay.SourceLocation?.StartsWith("Program.cs:") == true);

var stacks = ws.Calls.StacksTo(Method("ConsoleNotifier", "Notify"));
var text = stacks.Select(s => string.Join(">", s.Select(f => f.Method.Name))).ToList();
Check("stack through interface dispatch", text.Any(t => t.EndsWith("Place>Pay>Notify>Notify") && t.StartsWith("<Main>")
                                                        || t.EndsWith("Main>Place>Pay>Notify>Notify")));
Check("stack through async state machine", text.Any(t => t.Contains("ShipAsync>MoveNext>Notify")));

var trace = ws.Calls.ParseStackTrace("""
   at SampleApp.OrderService.Pay(Order order, Int32 cents) in /x/Program.cs:line 50
   at SampleApp.OrderService.Place(String customer, Int32 quantity)
   at SampleApp.OrderService.<ShipAsync>d__2.MoveNext()
   at System.Console.WriteLine(String value)
""");
Check("stack trace matching", trace.Select(f => f.Method?.Name).SequenceEqual([null, "ShipAsync", "Place", "Pay"]));

var money = ws.Layout.ForType(Type("Money")).Sections[0];
Check("sequential struct layout (24 bytes)", money.TotalBytes == 24
    && money.Segments.Single(s => s.Label == "Cents").Offset == 8);
var order = ws.Layout.ForType(Type("Order"));
var heap = order.Sections[0].Segments;
Check("object layout has header, MT, base field", heap[0].Region == Region.Header
    && heap[1].Region == Region.MethodTable && heap.Any(s => s.Label == "Entity.Id"));
Check("fields do not overlap", heap.Zip(heap.Skip(1)).All(p => p.First.Offset + p.First.Size <= p.Second.Offset));
Check("static section", order.Sections.Any(s => s.Segments.Any(x => x.Label == "Count")));
var frame = ws.Layout.ForMethod(place);
Check("method frame", frame.Sections.SelectMany(s => s.Segments).Any(s => s.Label == "this")
                      && frame.Sections.Any(s => s.Title == "Locals"));

var groups = Grouping.Group(ws.Types.Where(t => !t.IsCompilerGenerated).Select(Grouping.For),
    GroupBy.Namespace, GroupBy.Kind);
Check("two-level grouping", groups.Single(g => g.Name == "SampleApp").Children.Any(c => c.Name == "Enum"));

var sln = Workspace.Load(Path.Combine(root, "AssemblyBlueprint.slnx"));
Check("slnx loads built projects", sln.Assemblies.Any(a => a.Name == "SampleApp")
                                   && sln.Assemblies.Any(a => a.Name == "Blueprint.Core"));
Check("missing file reports message", Workspace.Load("nope.dll").Messages.Count == 1);

Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} check(s) failed.");
return failures;
