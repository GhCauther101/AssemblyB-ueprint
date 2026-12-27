using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Blueprint.Core;

internal sealed record Instruction(int Offset, OpCode OpCode, long Operand, double Number, int[] Targets);

/// <summary>What a metadata token used by an instruction refers to.</summary>
internal sealed record TokenInfo(string Display, string? MethodKey = null, int ParameterCount = 0,
    bool HasThis = false, bool ReturnsValue = false);

internal static class IlAnalyzer
{
    private static readonly Dictionary<ushort, OpCode> OpCodeTable = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => unchecked((ushort)o.Value));

    public static List<Instruction> Decode(BlobReader il)
    {
        var result = new List<Instruction>();
        while (il.RemainingBytes > 0)
        {
            var offset = il.Offset;
            ushort value = il.ReadByte();
            if (value == 0xFE) value = (ushort)(0xFE00 | il.ReadByte());
            var op = OpCodeTable[value];
            long operand = 0;
            double number = 0;
            int[] targets = [];
            switch (op.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineI: operand = il.ReadSByte(); break;
                case OperandType.ShortInlineVar: operand = il.ReadByte(); break;
                case OperandType.InlineVar: operand = il.ReadUInt16(); break;
                case OperandType.InlineI8: operand = il.ReadInt64(); break;
                case OperandType.ShortInlineR: number = il.ReadSingle(); break;
                case OperandType.InlineR: number = il.ReadDouble(); break;
                case OperandType.ShortInlineBrTarget:
                    var shortDelta = il.ReadSByte();
                    targets = [il.Offset + shortDelta];
                    break;
                case OperandType.InlineBrTarget:
                    var delta = il.ReadInt32();
                    targets = [il.Offset + delta];
                    break;
                case OperandType.InlineSwitch:
                    var count = il.ReadUInt32();
                    var deltas = new int[count];
                    for (var i = 0; i < count; i++) deltas[i] = il.ReadInt32();
                    var next = il.Offset;
                    targets = deltas.Select(d => next + d).ToArray();
                    break;
                default: operand = il.ReadInt32(); break;
            }
            result.Add(new Instruction(offset, op, operand, number, targets));
        }
        return result;
    }

    /// <summary>
    /// Walks the IL once, keeping a symbolic evaluation stack so each call site can show
    /// where its arguments came from. Values that depend on the path taken show as "?".
    /// </summary>
    public static void Analyze(MethodModel method, List<Instruction> code, Func<int, TokenInfo> resolve,
        IEnumerable<int> handlerOffsets, Func<int, string?> sourceAt)
    {
        var merges = code.SelectMany(i => i.Targets).Concat(handlerOffsets).ToHashSet();
        var stack = new Stack<string>();
        string Pop() => stack.Count > 0 ? stack.Pop() : "?";
        void Push(string value) => stack.Push(value.Length > 60 ? value[..57] + "..." : value);

        string Argument(long index)
        {
            if (!method.IsStatic)
            {
                if (index == 0) return "this";
                index--;
            }
            return index >= 0 && index < method.Parameters.Count ? method.Parameters[(int)index].Name : $"arg{index}";
        }
        string Local(long index) =>
            index >= 0 && index < method.Locals.Count ? method.Locals[(int)index].Name : $"V_{index}";

        foreach (var ins in code)
        {
            // Where branches join, the values on the stack are not known statically.
            if (merges.Contains(ins.Offset))
            {
                var depth = stack.Count;
                stack.Clear();
                for (var i = 0; i < depth; i++) stack.Push("?");
            }

            var name = ins.OpCode.Name!;
            var token = ins.OpCode.OperandType is OperandType.InlineMethod or OperandType.InlineField
                or OperandType.InlineType or OperandType.InlineTok or OperandType.InlineString
                or OperandType.InlineSig
                ? resolve((int)ins.Operand) : null;

            method.Il.Add($"IL_{ins.Offset:x4}: {name,-12} {OperandText(ins, token)}".TrimEnd());

            if (name is "call" or "callvirt" or "newobj" && token?.MethodKey is not null)
            {
                var args = new string[token.ParameterCount];
                for (var i = args.Length - 1; i >= 0; i--) args[i] = Pop();
                var receiver = name != "newobj" && token.HasThis ? Pop() : null;
                var all = receiver is null ? args : [receiver, .. args];
                method.Calls.Add(new CallSite(ins.Offset, token.MethodKey, token.Display, name)
                {
                    Arguments = all,
                    SourceLocation = sourceAt(ins.Offset)
                });
                var expression = $"{token.Display}({string.Join(", ", args)})";
                if (name == "newobj") Push("new " + expression);
                else if (token.ReturnsValue) Push(expression);
                continue;
            }
            if (name is "ldftn" or "ldvirtftn" && token?.MethodKey is not null)
            {
                if (name == "ldvirtftn") Pop();
                method.Calls.Add(new CallSite(ins.Offset, token.MethodKey, token.Display, "delegate")
                {
                    SourceLocation = sourceAt(ins.Offset)
                });
                Push("&" + token.Display);
                continue;
            }

            switch (name)
            {
                case "ldarg.0": case "ldarg.1": case "ldarg.2": case "ldarg.3":
                    Push(Argument(name[^1] - '0')); break;
                case "ldarg.s": case "ldarg": Push(Argument(ins.Operand)); break;
                case "ldarga.s": case "ldarga": Push("ref " + Argument(ins.Operand)); break;
                case "ldloc.0": case "ldloc.1": case "ldloc.2": case "ldloc.3":
                    Push(Local(name[^1] - '0')); break;
                case "ldloc.s": case "ldloc": Push(Local(ins.Operand)); break;
                case "ldloca.s": case "ldloca": Push("ref " + Local(ins.Operand)); break;
                case "ldc.i4.m1": Push("-1"); break;
                case "ldc.i4.0": case "ldc.i4.1": case "ldc.i4.2": case "ldc.i4.3": case "ldc.i4.4":
                case "ldc.i4.5": case "ldc.i4.6": case "ldc.i4.7": case "ldc.i4.8":
                    Push(name[^1].ToString()); break;
                case "ldc.i4": case "ldc.i4.s": case "ldc.i8": Push(ins.Operand.ToString()); break;
                case "ldc.r4": case "ldc.r8":
                    Push(ins.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
                case "ldstr": Push(token!.Display); break;
                case "ldnull": Push("null"); break;
                case "ldfld": case "ldflda": Push($"{Pop()}.{token!.Display}"); break;
                case "ldsfld": case "ldsflda": Push(token!.Display); break;
                case "dup": var top = Pop(); Push(top); Push(top); break;
                case "add": case "sub": case "mul": case "div": case "rem":
                    var right = Pop(); var left = Pop();
                    var symbol = name switch { "add" => "+", "sub" => "-", "mul" => "*", "div" => "/", _ => "%" };
                    Push($"({left} {symbol} {right})"); break;
                case "box": case "castclass": case "unbox.any": break;
                case "ret": case "throw": case "rethrow": case "leave": case "leave.s":
                case "br": case "br.s": case "endfinally":
                    stack.Clear(); break;
                default:
                    for (var i = 0; i < PopCount(ins.OpCode.StackBehaviourPop); i++) Pop();
                    for (var i = 0; i < PushCount(ins.OpCode.StackBehaviourPush); i++) Push("?");
                    break;
            }
        }
    }

    private static string OperandText(Instruction ins, TokenInfo? token)
    {
        if (token is not null) return token.Display;
        return ins.OpCode.OperandType switch
        {
            OperandType.InlineNone => "",
            OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget => $"IL_{ins.Targets[0]:x4}",
            OperandType.InlineSwitch => string.Join(", ", ins.Targets.Select(t => $"IL_{t:x4}")),
            OperandType.ShortInlineR or OperandType.InlineR =>
                ins.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => ins.Operand.ToString()
        };
    }

    private static int PopCount(StackBehaviour behaviour) => behaviour switch
    {
        StackBehaviour.Pop0 or StackBehaviour.Varpop => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or
            StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or
            StackBehaviour.Popref_popi_popref or StackBehaviour.Popref_popi_pop1 or
            StackBehaviour.Popi_popi_popi => 3,
        _ => 2
    };

    private static int PushCount(StackBehaviour behaviour) => behaviour switch
    {
        StackBehaviour.Push0 or StackBehaviour.Varpush => 0,
        StackBehaviour.Push1_push1 => 2,
        _ => 1
    };
}
