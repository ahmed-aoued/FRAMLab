using System;
using System.Collections.Generic;
using System.Linq;
using FRAMLab.Shared.MainApp.Services.Logging;
using Microsoft.Extensions.Logging;

namespace FRAMLab.Shared.MainApp.Services.Scripting
{
    /// <summary>Runtime context handed to the interpreter each cycle: access to the
    /// owning function, the FMI cycle number, and the shared global store.</summary>
    public sealed class ScriptExecutionContext
    {
        public Function Function { get; }
        public int Cycle { get; }
        public Dictionary<string, STValue> Globals { get; }
        /// <summary>All variable declarations visible to this run (function + shared globals),
        /// used to distinguish uninitialized declarations from undeclared names.</summary>
        public IReadOnlyList<Models.ScriptVariable> DeclaredVariables { get; set; } = Array.Empty<Models.ScriptVariable>();
        /// <summary>Runtime diagnostics (e.g. div-by-zero, guard trips) appended here.</summary>
        public List<ScriptDiagnostic> RuntimeIssues { get; } = new();
        /// <summary>Messages from Print/Trace, surfaced to the FMI log.</summary>
        public List<string> Trace { get; } = new();
        /// <summary>Reads API('source', 'path') live data; null when no data service is connected.</summary>
        public FmiApiReader? Api { get; set; }
        /// <summary>The Agent assigned to the owning function (if any).</summary>
        public Agent? Agent { get; set; }
        /// <summary>The Level assigned to the owning function (if any).</summary>
        public Level? Level { get; set; }

        public ScriptExecutionContext(Function function, int cycle, Dictionary<string, STValue> globals)
        {
            Function = function; Cycle = cycle; Globals = globals;
        }
    }

    /// <summary>Thrown by the interpreter to unwind execution (RETURN/EXIT/guards).</summary>
    public sealed class ScriptSignal : Exception
    {
        public string Kind { get; } // "Return" | "Exit" | "Guard"
        public ScriptSignal(string kind) { Kind = kind; }
    }

    /// <summary>Tree-walking interpreter for the ST dialect. Executes a compiled AST
    /// against Temp/Static/Global scope stores with statement + loop guards.</summary>
    public sealed class STInterpreter
    {
        private readonly ScriptExecutionContext ctx;
        private readonly Dictionary<string, STValue> tempStore = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, STValue> staticStore;
        private readonly Dictionary<string, STValue> outputs = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Values of aspect variables read/written during this cycle's run.</summary>
        private readonly Dictionary<string, STValue> aspectCache = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Declarations by name, used for array element types and uninitialized checks.</summary>
        private readonly Dictionary<string, Models.ScriptVariable> declarations = new(StringComparer.OrdinalIgnoreCase);
        private readonly ILogger? logger;

        private long statementCount = 0;
        private const long MaxStatements = 100_000;
        private const int MaxLoopIterations = 100_000;

        public STInterpreter(ScriptExecutionContext ctx, Dictionary<string, STValue> staticStore, ILogger? logger = null)
        {
            this.ctx = ctx;
            this.staticStore = staticStore;
            this.logger = logger;
        }

        /// <summary>Values written via SetOutput or to Output-category variables, read after the run.</summary>
        public IReadOnlyDictionary<string, STValue> Outputs => outputs;

        public void Run(ProgramNode program, Models.ScriptModel model)
        {
            declarations.Clear();
            foreach (var v in model.Variables)
            {
                if (!string.IsNullOrWhiteSpace(v.Name)) declarations[v.Name] = v;
            }
            foreach (var v in ctx.DeclaredVariables)
            {
                if (!string.IsNullOrWhiteSpace(v.Name)) declarations[v.Name] = v;
            }

            // init Temp variables from their initial values (or mark them uninitialized)
            foreach (var v in model.Variables)
            {
                if (v.Scope == Models.ScriptScope.Temp)
                {
                    tempStore[v.Name] = InitialValueOf(v);
                }
            }
            try
            {
                ExecuteBlock(program.Statements);
            }
            catch (ScriptSignal)
            {
                // RETURN / EXIT / guard trip -> normal termination
            }
            // collect Output-category variables into the outputs map
            foreach (var v in model.Variables)
            {
                if (v.IsOutput && TryGet(v.Name, out var val) && val.Type != STValueType.Uninitialized)
                {
                    outputs[v.Name] = val;
                }
            }
        }

        private STValue InitialValueOf(Models.ScriptVariable v)
        {
            if (v.IsArray && !v.HasInitialValue)
            {
                return STValue.FromArray(new STArray(v.Type, rank: v.Dimensions)); // arrays start empty and grow on write
            }
            if (!v.HasInitialValue)
            {
                return STValue.Uninitialized;
            }
            try
            {
                if (v.IsArray)
                {
                    return STValue.FromArray(ScriptArrayFactory.Create(v));
                }
                return v.Type switch
                {
                    Models.ScriptVarType.BOOL => STValue.FromBool(v.InitialValue is "TRUE" or "true" or "1"),
                    Models.ScriptVarType.INT => STValue.FromInt(long.Parse(v.InitialValue, System.Globalization.CultureInfo.InvariantCulture)),
                    Models.ScriptVarType.REAL => STValue.FromReal(double.Parse(v.InitialValue, System.Globalization.CultureInfo.InvariantCulture)),
                    Models.ScriptVarType.STRING => STValue.FromString(v.InitialValue),
                    Models.ScriptVarType.TIME => STValue.FromTime(ScriptArrayFactory.ParseTime(v.InitialValue)),
                    _ => STValue.FromReal(0),
                };
            }
            catch (Exception ex)
            {
                logger?.LogWarning(LogEvents.ScriptInitialValue, ex,
                    "Invalid initial value '{InitialValue}' for {Scope} variable '{Name}' (type {Type}); defaulting to 0.",
                    v.InitialValue, v.Scope, v.Name, v.Type);
                return STValue.FromReal(0);
            }
        }

        private void Guard(AstNode node)
        {
            statementCount++;
            if (statementCount > MaxStatements)
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                    $"Execution aborted: exceeded {MaxStatements} statements (possible infinite loop).", node.Line, node.Column));
                throw new ScriptSignal("Guard");
            }
        }

        private void ExecuteBlock(IEnumerable<Statement> statements)
        {
            foreach (var stmt in statements) Execute(stmt);
        }

        private void Execute(Statement stmt)
        {
            Guard(stmt);
            switch (stmt)
            {
                case Assignment a:
                    if (a.Index is not null)
                    {
                        ExecuteIndexedAssignment(a);
                    }
                    else
                    {
                        var val = Eval(a.Value);
                        if (val.Type == STValueType.Array)
                        {
                            AssignArray(a.Target, val.AsArray()!, a);
                        }
                        else
                        {
                            Set(a.Target, val, a);
                        }
                    }
                    break;
                case IfStatement i:
                    if (Eval(i.Condition).AsBool()) ExecuteBlock(i.ThenBlock.Statements);
                    else
                    {
                        var done = false;
                        foreach (var (cond, body) in i.ElsIfBranches)
                        {
                            if (Eval(cond).AsBool()) { ExecuteBlock(body.Statements); done = true; break; }
                        }
                        if (!done && i.ElseBlock is not null) ExecuteBlock(i.ElseBlock.Statements);
                    }
                    break;
                case ForStatement f:
                    ExecuteFor(f);
                    break;
                case WhileStatement w:
                    var wIter = 0;
                    while (Eval(w.Condition).AsBool())
                    {
                        if (++wIter > MaxLoopIterations) { LoopGuard(w); break; }
                        try { ExecuteBlock(w.Body.Statements); }
                        catch (ScriptSignal s) when (s.Kind == "Exit") { break; }
                    }
                    break;
                case RepeatStatement r:
                    var rIter = 0;
                    do
                    {
                        if (++rIter > MaxLoopIterations) { LoopGuard(r); break; }
                        try { ExecuteBlock(r.Body.Statements); }
                        catch (ScriptSignal s) when (s.Kind == "Exit") { break; }
                    } while (!Eval(r.Until).AsBool());
                    break;
                case CaseStatement cs:
                    var selector = Eval(cs.Selector).AsInt();
                    var branch = cs.Branches.Find(b => b.Matches(selector));
                    if (branch is not null) ExecuteBlock(branch.Body.Statements);
                    else if (cs.ElseBlock is not null) ExecuteBlock(cs.ElseBlock.Statements);
                    break;
                case ReturnStatement:
                    throw new ScriptSignal("Return");
                case ExitStatement:
                    throw new ScriptSignal("Exit");
                case ExprStatement es:
                    Eval(es.Expr);
                    break;
            }
        }

        private void LoopGuard(Statement stmt)
        {
            ctx.RuntimeIssues.Add(ScriptDiagnostic.Warning(
                $"Loop exceeded {MaxLoopIterations} iterations and was stopped.", stmt.Line, stmt.Column));
            throw new ScriptSignal("Guard");
        }

        private void ExecuteFor(ForStatement f)
        {
            var from = Eval(f.From).AsInt();
            var to = Eval(f.To).AsInt();
            var by = f.By is not null ? Eval(f.By).AsInt() : 1;
            if (by == 0) { ctx.RuntimeIssues.Add(ScriptDiagnostic.Error("FOR BY step cannot be 0.", f.Line, f.Column)); return; }
            SetLoopVariable(f.Variable, STValue.FromInt(from));
            var iter = 0;
            if (by > 0)
            {
                for (var i = from; i <= to; i += by)
                {
                    if (++iter > MaxLoopIterations) { LoopGuard(f); break; }
                    SetLoopVariable(f.Variable, STValue.FromInt(i));
                    try { ExecuteBlock(f.Body.Statements); }
                    catch (ScriptSignal s) when (s.Kind == "Exit") { break; }
                }
            }
            else
            {
                for (var i = from; i >= to; i += by)
                {
                    if (++iter > MaxLoopIterations) { LoopGuard(f); break; }
                    SetLoopVariable(f.Variable, STValue.FromInt(i));
                    try { ExecuteBlock(f.Body.Statements); }
                    catch (ScriptSignal s) when (s.Kind == "Exit") { break; }
                }
            }
        }

        /// <summary>Assign the FOR control variable in the store that owns it (Temp, Static
        /// or Global), so a loop over a static/global counter keeps its declared lifetime.</summary>
        private void SetLoopVariable(string name, STValue value)
        {
            if (staticStore.ContainsKey(name)) { staticStore[name] = value; return; }
            if (ctx.Globals.ContainsKey(name)) { ctx.Globals[name] = value; return; }
            tempStore[name] = value;
        }

        // ---- scope resolution: Temp > Static > Global > aspect variable ----
        private bool TryGet(string name, out STValue value)
        {
            if (tempStore.TryGetValue(name, out value)) return true;
            if (staticStore.TryGetValue(name, out value)) return true;
            if (ctx.Globals.TryGetValue(name, out value)) return true;
            if (TryGetAspect(name, out value)) return true;
            value = STValue.Void;
            return false;
        }

        /// <summary>Resolve an aspect variable from the function's FMI variables (best effort).</summary>
        private bool TryGetAspect(string name, out STValue value)
        {
            if (aspectCache.TryGetValue(name, out value)) return true;

            var aspect = FindAspect(name);
            if (aspect is null)
            {
                value = STValue.Void;
                return false;
            }

            // Look for the FMI variable the coupling pipeline created for this aspect.
            // The pipeline names propagated values "{letter}{outputFn}_{key}" where the
            // key is a metadata/key identifier, so match on the *sanitized* identifier
            // ("Hazard signal" -> "Hazard_signal"), never on the raw label with spaces.
            // Only the coupling variable itself ({letter}{outputFn}_{key}) counts: aggregates such as
            // In_Key or Isum_Key also end in "_Key" and must never be read in its place.
            var identifier = aspect.Identifier;
            var variables = ctx.Function.getVariables();
            var letter = CategoryLetter(aspect.Category);
            var match = variables.FirstOrDefault(kv => kv.Key.Equals(identifier, StringComparison.OrdinalIgnoreCase)
                                                    || kv.Key.Equals($"Script_{aspect.Label}", StringComparison.OrdinalIgnoreCase));
            if (match.Key is null && letter is not null)
            {
                match = variables.FirstOrDefault(kv => IsCouplingVariable(kv.Key, letter, identifier));
            }
            if (match.Key is not null)
            {
                var raw = match.Value is { Length: > 0 } ? match.Value[0] : "";
                value = ParseValue(raw, aspect.Type);
                aspectCache[name] = value;
                return true;
            }
            // no runtime value yet -> typed zero
            value = ZeroOf(aspect.Type);
            aspectCache[name] = value;
            return true;
        }

        private static string? CategoryLetter(Models.AspectCategory category) => category switch
        {
            Models.AspectCategory.Input => "I",
            Models.AspectCategory.Precondition => "P",
            Models.AspectCategory.Resource => "R",
            Models.AspectCategory.Control => "C",
            Models.AspectCategory.Time => "T",
            _ => null,
        };

        /// <summary>True for "I3_Key" (letter, function number, underscore, key) - not for In_Key / Isum_Key.</summary>
        private static bool IsCouplingVariable(string name, string letter, string key)
        {
            if (!name.StartsWith(letter, StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith("_" + key, StringComparison.OrdinalIgnoreCase)) return false;
            var digits = name.Substring(letter.Length, name.Length - letter.Length - key.Length - 1);
            return digits.Length > 0 && digits.All(char.IsDigit);
        }

        private Models.AspectVariable? FindAspect(string name)
        {
            foreach (var av in ctx.Function.Script.AspectVariables)
            {
                if (string.Equals(av.Identifier, name, StringComparison.OrdinalIgnoreCase))
                {
                    return av;
                }
            }
            return null;
        }

        private static STValue ParseValue(string raw, Models.ScriptVarType? type)
        {
            if (type == Models.ScriptVarType.BOOL)
            {
                return STValue.FromBool(raw is "TRUE" or "true" or "1");
            }
            if (type == Models.ScriptVarType.STRING)
            {
                return STValue.FromString(raw);
            }
            if (double.TryParse(raw, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var num))
            {
                if (type == Models.ScriptVarType.INT) return STValue.FromInt((long)num);
                return STValue.FromReal(num);
            }
            return STValue.FromReal(0);
        }

        private static STValue ZeroOf(Models.ScriptVarType? type) => type switch
        {
            Models.ScriptVarType.BOOL => STValue.FromBool(false),
            Models.ScriptVarType.INT => STValue.FromInt(0),
            Models.ScriptVarType.STRING => STValue.FromString(""),
            Models.ScriptVarType.TIME => STValue.FromTime(TimeSpan.Zero),
            _ => STValue.FromReal(0),
        };

        private void Set(string name, STValue value, AstNode node)
        {
            if (TryResolveStore(name, out var store))
            {
                var declaredAsArray = declarations.TryGetValue(name, out var decl) && decl.IsArray;
                if ((declaredAsArray || store[name].Type == STValueType.Array) && value.Type != STValueType.Array)
                {
                    ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                        $"'{name}' is an array; assign an array literal or write an element with '{name}[index] := ...'.",
                        node.Line, node.Column));
                    return;
                }
                store[name] = value;
                return;
            }
            // writing an Output aspect: cache it and record it as a script output
            var aspect = FindAspect(name);
            if (aspect is not null)
            {
                if (aspect.Category != Models.AspectCategory.Output)
                {
                    ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                        $"'{name}' is a read-only {aspect.Category} variable and cannot be assigned.", node.Line, node.Column));
                    return;
                }
                aspectCache[name] = value;
                outputs[name] = value;
                return;
            }
            ctx.RuntimeIssues.Add(ScriptDiagnostic.Error($"'{name}' is not declared.", node.Line, node.Column));
        }

        private STValue Eval(Expression expr)
        {
            return expr switch
            {
                Literal l => ToValue(l),
                IdentifierExpr id => EvalIdentifier(id),
                UnaryExpr u => EvalUnary(u),
                BinaryExpr b => EvalBinary(b),
                CallExpr c => EvalCall(c),
                IndexExpr ix => EvalIndex(ix),
                ArrayLiteralExpr al => EvalArrayLiteral(al),
                _ => STValue.Void,
            };
        }

        private bool TryResolveStore(string name, out Dictionary<string, STValue> store)
        {
            if (tempStore.ContainsKey(name)) { store = tempStore; return true; }
            if (staticStore.ContainsKey(name)) { store = staticStore; return true; }
            if (ctx.Globals.ContainsKey(name)) { store = ctx.Globals; return true; }
            store = null!;
            return false;
        }

        private bool TryGetArray(string name, out STArray? array)
        {
            array = null;
            if (!TryGet(name, out var value) || value.Type != STValueType.Array) return false;
            array = value.AsArray();
            return array is not null;
        }

        private void ExecuteIndexedAssignment(Assignment a)
        {
            var index = Eval(a.Index!).AsInt();
            long? column = a.Index2 is null ? null : Eval(a.Index2).AsInt();
            if (TryGet(a.Target, out var current) && current.Type == STValueType.Uninitialized)
            {
                ReportUninitialized(a.Target, a.Line, a.Column);
                return;
            }
            if (!TryGetArray(a.Target, out var array) || array is null)
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                    $"'{a.Target}' is not an array; tick the Array checkbox for it in the variable table.", a.Line, a.Column));
                return;
            }
            if (!CheckIndexCount(a.Target, array, column is not null, a)) return;
            var value = Eval(a.Value);
            if (value.Type == STValueType.Array)
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                    $"Cannot assign an array to element '{a.Target}[...]'.", a.Line, a.Column));
                return;
            }
            var coerced = ScriptArrayFactory.Coerce(value, array.ElementType);
            if (column is long col)
            {
                if (!array.Set(index, col, coerced)) // grows rows and columns as needed
                {
                    ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                        $"Cell [{index}, {col}] is outside '{a.Target}': indexes start at 0 and a table holds at most {STArray.MaxLength} cells.",
                        a.Index!.Line, a.Index.Column));
                }
                return;
            }
            if (!STArray.IsValidIndex(index))
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                    $"Index {index} is outside '{a.Target}': indexes run from 0 to {STArray.MaxLength - 1}.",
                    a.Index!.Line, a.Index.Column));
                return;
            }
            array.Set(index, coerced); // grows the array if needed
        }

        /// <summary>A list takes one index (a[i]), a table two (m[row, col]).</summary>
        private bool CheckIndexCount(string name, STArray array, bool twoIndexes, AstNode node)
        {
            if (array.Rank == 2 && !twoIndexes)
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error($"'{name}' is a 2-D array; write {name}[row, column].", node.Line, node.Column));
                return false;
            }
            if (array.Rank == 1 && twoIndexes)
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error($"'{name}' is a 1-D array; write {name}[index].", node.Line, node.Column));
                return false;
            }
            return true;
        }

        private void AssignArray(string name, STArray source, AstNode node)
        {
            if (!TryResolveStore(name, out var store))
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error($"'{name}' is not declared.", node.Line, node.Column));
                return;
            }

            declarations.TryGetValue(name, out var decl);
            if (decl is { IsArray: false })
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                    $"'{name}' is not an array and cannot be assigned an array value.", node.Line, node.Column));
                return;
            }

            // Whole-array assignment replaces the contents, whatever the size.
            var current = store[name];
            if (current.Type != STValueType.Array && current.Type != STValueType.Uninitialized)
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                    $"'{name}' is not an array and cannot be assigned an array value.", node.Line, node.Column));
                return;
            }
            var existing = current.AsArray();
            var rank = decl?.Dimensions ?? existing?.Rank ?? source.Rank;
            if (source.Rank != rank && source.Length > 0)
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(rank == 2
                    ? $"'{name}' is a 2-D array; assign a table such as [[1, 2], [3, 4]]."
                    : $"'{name}' is a 1-D array; assign a list such as [1, 2, 3].", node.Line, node.Column));
                return;
            }
            var elementType = decl?.Type ?? existing?.ElementType ?? source.ElementType;
            store[name] = STValue.FromArray(rank == 2
                ? STArray.FromRows(elementType, source.Items.Select(r => r.AsArray()!.Items.Select(i => ScriptArrayFactory.Coerce(i, elementType))))
                : new STArray(elementType, source.Items.Select(i => ScriptArrayFactory.Coerce(i, elementType))));
        }

        private STValue ToValue(Literal l) => l.LiteralType switch
        {
            "BOOL" => STValue.FromBool((bool)l.Value!),
            "INT" => STValue.FromInt((long)l.Value!),
            "REAL" => STValue.FromReal((double)l.Value!),
            "STRING" => STValue.FromString((string)l.Value!),
            "TIME" => STValue.FromTime((TimeSpan)l.Value!),
            _ => STValue.Void,
        };

        private STValue EvalIdentifier(IdentifierExpr id)
        {
            // Built-in read-only cycle counter, usable as `Cycle` or `Cycle()`.
            if (string.Equals(id.Name, "Cycle", StringComparison.OrdinalIgnoreCase))
            {
                return STValue.FromInt(ctx.Cycle);
            }
            if (TryGet(id.Name, out var v))
            {
                if (v.Type == STValueType.Uninitialized)
                {
                    ReportUninitialized(id.Name, id.Line, id.Column);
                    return STValue.Void;
                }
                return v;
            }
            // Non-shadowing built-in function metadata (Agent / Level)
            switch (id.Name.ToUpperInvariant())
            {
                case "AGENT": return STValue.FromString(ctx.Agent?.Name ?? "");
                case "AGENTTYPE": return STValue.FromString(ctx.Agent?.AgentType ?? "");
                case "LEVEL": return STValue.FromString(ctx.Level?.Name ?? "");
                case "LEVELHIERARCHY": return STValue.FromInt(ctx.Level is not null ? ctx.Level.Hierarchy : -1);
            }
            ctx.RuntimeIssues.Add(ScriptDiagnostic.Error($"'{id.Name}' is not declared.", id.Line, id.Column));
            return STValue.Void;
        }

        private void ReportUninitialized(string name, int line, int column)
        {
            var isArray = declarations.TryGetValue(name, out var decl) && decl.IsArray;
            var message = isArray
                ? $"Array '{name}' is not initialized. Assign an array literal (e.g. {name} := [0, 0, 0]) before using it."
                : $"Variable '{name}' is not initialized. Assign a value before using it, or provide an initial value in the IDE.";
            ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(message, line, column));
        }

        private STValue EvalUnary(UnaryExpr u)
        {
            var operand = Eval(u.Operand);
            return u.Op switch
            {
                "NOT" => STValue.FromBool(!operand.AsBool()),
                "-" => operand.Type == STValueType.Int ? STValue.FromInt(-operand.AsInt()) : STValue.FromReal(-operand.AsReal()),
                _ => operand,
            };
        }

        private STValue EvalBinary(BinaryExpr b)
        {
            // short-circuit logical ops
            if (b.Op == "AND")
            {
                var l = Eval(b.Left);
                if (!l.AsBool()) return STValue.FromBool(false);
                return STValue.FromBool(Eval(b.Right).AsBool());
            }
            if (b.Op == "OR")
            {
                var l = Eval(b.Left);
                if (l.AsBool()) return STValue.FromBool(true);
                return STValue.FromBool(Eval(b.Right).AsBool());
            }

            var left = Eval(b.Left);
            var right = Eval(b.Right);

            switch (b.Op)
            {
                case "XOR": return STValue.FromBool(left.AsBool() != right.AsBool());
                case "+":
                    if (left.Type == STValueType.String || right.Type == STValueType.String)
                        return STValue.FromString(left.AsString() + right.AsString());
                    return Numeric(left, right, (x, y) => x + y, (x, y) => x + y);
                case "-": return Numeric(left, right, (x, y) => x - y, (x, y) => x - y);
                case "*": return Numeric(left, right, (x, y) => x * y, (x, y) => x * y);
                case "/":
                    if (right.AsReal() == 0)
                    {
                        ctx.RuntimeIssues.Add(ScriptDiagnostic.Error("Division by zero.", b.Line, b.Column));
                        return STValue.FromReal(0);
                    }
                    return STValue.FromReal(left.AsReal() / right.AsReal());
                case "MOD":
                    if (right.AsInt() == 0)
                    {
                        ctx.RuntimeIssues.Add(ScriptDiagnostic.Error("MOD by zero.", b.Line, b.Column));
                        return STValue.FromInt(0);
                    }
                    return STValue.FromInt(left.AsInt() % right.AsInt());
                case "=": return STValue.FromBool(EqualsFor(left, right));
                case "<>": return STValue.FromBool(!EqualsFor(left, right));
                case "<": return STValue.FromBool(Compare(left, right) < 0);
                case "<=": return STValue.FromBool(Compare(left, right) <= 0);
                case ">": return STValue.FromBool(Compare(left, right) > 0);
                case ">=": return STValue.FromBool(Compare(left, right) >= 0);
                default: return STValue.Void;
            }
        }

        private STValue Numeric(STValue l, STValue r, Func<long, long, long> intOp, Func<double, double, double> realOp)
        {
            if (l.Type == STValueType.Int && r.Type == STValueType.Int)
                return STValue.FromInt(intOp(l.AsInt(), r.AsInt()));
            return STValue.FromReal(realOp(l.AsReal(), r.AsReal()));
        }

        private bool EqualsFor(STValue l, STValue r)
        {
            if (l.Type == STValueType.String || r.Type == STValueType.String)
                return l.AsString() == r.AsString();
            if (l.IsNumeric && r.IsNumeric)
            {
                if (l.Type == STValueType.Int && r.Type == STValueType.Int) return l.AsInt() == r.AsInt();
                return l.AsReal() == r.AsReal();
            }
            if (l.Type == STValueType.Bool && r.Type == STValueType.Bool) return l.AsBool() == r.AsBool();
            if (l.Type == STValueType.Time && r.Type == STValueType.Time) return l.AsTime() == r.AsTime();
            return false;
        }

        private int Compare(STValue l, STValue r)
        {
            if (l.Type == STValueType.String || r.Type == STValueType.String)
                return string.CompareOrdinal(l.AsString(), r.AsString());
            if (l.Type == STValueType.Time && r.Type == STValueType.Time)
                return l.AsTime().CompareTo(r.AsTime());
            return l.AsReal().CompareTo(r.AsReal());
        }

        private STValue EvalIndex(IndexExpr ix)
        {
            var target = Eval(ix.Target);
            var name = (ix.Target as IdentifierExpr)?.Name ?? "array";
            if (target.Type == STValueType.Uninitialized)
            {
                ReportUninitialized(name, ix.Line, ix.Column);
                return STValue.Void;
            }
            if (target.Type != STValueType.Array || target.AsArray() is not { } array)
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                    "This expression is not an array and cannot be indexed.", ix.Line, ix.Column));
                return STValue.Void;
            }
            if (!CheckIndexCount(name, array, ix.Index2 is not null, ix)) return ScriptArrayFactory.ZeroOf(array.ElementType);
            var index = Eval(ix.Index).AsInt();
            if (ix.Index2 is not null)
            {
                var col = Eval(ix.Index2).AsInt();
                if (!array.Has(index, col))
                {
                    ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                        $"'{name}[{index}, {col}]' has not been written yet ({array.Describe()}).", ix.Index.Line, ix.Index.Column));
                    return ScriptArrayFactory.ZeroOf(array.ElementType);
                }
                return array.Get(index, col);
            }
            if (!array.Has(index))
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                    $"'{name}[{index}]' has not been written yet ({array.Describe()}).", ix.Index.Line, ix.Index.Column));
                return ScriptArrayFactory.ZeroOf(array.ElementType);
            }
            return array.Get(index);
        }

        /// <summary>[1, 2, 3] is a list; [[1, 2], [3, 4]] is a table (rows padded to the widest).</summary>
        private STValue EvalArrayLiteral(ArrayLiteralExpr literal)
        {
            var values = literal.Elements.Select(Eval).ToArray();
            var arrays = values.Count(v => v.Type == STValueType.Array);
            if (arrays == 0)
            {
                return STValue.FromArray(new STArray(ScriptArrayFactory.InferElementType(values), values));
            }
            if (arrays != values.Length || values.Any(v => v.AsArray()!.Rank != 1))
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error(
                    "A table literal must contain only rows, e.g. [[1, 2], [3, 4]]; deeper nesting is not supported.", literal.Line, literal.Column));
                return STValue.Void;
            }
            var rows = values.Select(v => v.AsArray()!.Items).ToList();
            var elementType = ScriptArrayFactory.InferElementType(rows.SelectMany(r => r).ToList());
            return STValue.FromArray(STArray.FromRows(elementType, rows));
        }

        private STValue EvalCall(CallExpr c)
        {
            var name = c.FunctionName;
            // host interface (names are case-insensitive, like the rest of ST)
            switch (name.ToUpperInvariant())
            {
                case "CYCLE": return STValue.FromInt(ctx.Cycle);
                case "ISACTIVE": return STValue.FromBool(ctx.Function.isActive());
                case "GETAGENT": return STValue.FromString(ctx.Agent?.Name ?? "");
                case "GETAGENTTYPE": return STValue.FromString(ctx.Agent?.AgentType ?? "");
                case "GETAGENTID": return STValue.FromString(ctx.Agent?.IDNr ?? ctx.Function.AgentId ?? "");
                case "GETLEVEL": return STValue.FromString(ctx.Level?.Name ?? "");
                case "GETLEVELHIERARCHY": return STValue.FromInt(ctx.Level is not null ? ctx.Level.Hierarchy : -1);
                case "GETLEVELID": return STValue.FromString(ctx.Level?.IDNr ?? ctx.Function.LevelId ?? "");
                case "GETINPUT": return HostGet("I", c);
                case "GETPRECONDITION": return HostGet("P", c);
                case "GETRESOURCE": return HostGet("R", c);
                case "GETCONTROL": return HostGet("C", c);
                case "GETTIME": return HostGet("T", c);
                case "SETOUTPUT": return HostSetOutput(c);
                case "API": return HostApi(c);
                case "PRINT": case "TRACE":
                    // Variadic: users log a label plus values, e.g. Print('hits=', n).
                    // Concatenate the arguments in order (IEC CONCAT semantics).
                    var msg = string.Concat(c.Arguments.Select(a => Eval(a).AsString()));
                    ctx.Trace.Add($"[fn {ctx.Function.IDNr} cycle {ctx.Cycle}] {msg}");
                    return STValue.Void;
            }
            // numeric built-ins
            var args = c.Arguments.Select(Eval).ToList();
            double Arg(int i) => i < args.Count ? args[i].AsReal() : 0;
            return name.ToUpperInvariant() switch
            {
                "ABS" => STValue.FromReal(Math.Abs(Arg(0))),
                "SQRT" => STValue.FromReal(Math.Sqrt(Arg(0))),
                "SIN" => STValue.FromReal(Math.Sin(Arg(0))),
                "COS" => STValue.FromReal(Math.Cos(Arg(0))),
                "TAN" => STValue.FromReal(Math.Tan(Arg(0))),
                "LN" => STValue.FromReal(Math.Log(Arg(0))),
                "EXP" => STValue.FromReal(Math.Exp(Arg(0))),
                "MIN" => STValue.FromReal(args.Count == 0 ? 0 : args.Min(a => a.AsReal())),
                "MAX" => STValue.FromReal(args.Count == 0 ? 0 : args.Max(a => a.AsReal())),
                "LIMIT" => STValue.FromReal(Math.Min(Math.Max(Arg(1), Arg(0)), Arg(2))), // LIMIT(mn, x, mx)
                "ROUND" => STValue.FromInt((long)Math.Round(Arg(0))),
                "TRUNC" => STValue.FromInt((long)Math.Truncate(Arg(0))),
                _ => UnknownFunction(c),
            };
        }

        private STValue UnknownFunction(CallExpr c)
        {
            ctx.RuntimeIssues.Add(ScriptDiagnostic.Error($"Unknown function '{c.FunctionName}'.", c.Line, c.Column));
            return STValue.Void;
        }

        private STValue HostGet(string aspectLetter, CallExpr c)
        {
            var key = c.Arguments.Count > 0 ? Eval(c.Arguments[0]).AsString() : "";
            // Accept either the raw key ("Hazard_signal") or the human aspect label
            // ("Hazard signal"); FRAM labels usually contain spaces and are sanitized to
            // identifiers, so normalize before matching.
            var identifier = Models.AspectVariable.SanitizeIdentifier(key);
            // FMI variables are named like "{Type}{outputFn}_{Key}" on the target function
            var vars = ctx.Function.getVariables();
            foreach (var kv in vars)
            {
                if (IsCouplingVariable(kv.Key, aspectLetter, key) || IsCouplingVariable(kv.Key, aspectLetter, identifier))
                {
                    var raw = kv.Value is { Length: > 0 } ? kv.Value[0] : "";
                    if (double.TryParse(raw, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var num))
                    {
                        return STValue.FromReal(num);
                    }
                    return STValue.FromString(raw);
                }
            }
            return STValue.FromReal(0);
        }

        /// <summary>API('source', 'path'): a live data value (number or text). A missing value is a runtime error.</summary>
        private STValue HostApi(CallExpr c)
        {
            var source = c.Arguments.Count > 0 ? Eval(c.Arguments[0]).AsString() : "";
            var path = c.Arguments.Count > 1 ? Eval(c.Arguments[1]).AsString() : "";
            if (ctx.Api is null)
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error("API() needs a data source; none is connected here.", c.Line, c.Column));
                return STValue.FromReal(0);
            }
            if (!ctx.Api(source, path, out var value, out var error))
            {
                ctx.RuntimeIssues.Add(ScriptDiagnostic.Error($"API('{source}', '{path}') has no value: {error}", c.Line, c.Column));
                return STValue.FromReal(0);
            }
            return double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
                ? STValue.FromReal(number)
                : STValue.FromString(value);
        }

        private STValue HostSetOutput(CallExpr c)
        {
            var key = c.Arguments.Count > 0 ? Eval(c.Arguments[0]).AsString() : "";
            var value = c.Arguments.Count > 1 ? Eval(c.Arguments[1]) : STValue.Void;
            outputs[key] = value;
            return STValue.Void;
        }
    }
}
