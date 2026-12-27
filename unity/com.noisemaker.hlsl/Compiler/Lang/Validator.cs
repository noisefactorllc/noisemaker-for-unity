// Validator.cs — semantic analysis: AST -> flattened plans (reference/02).
//
// Ports the core of shaders/src/lang/validator.js. Implemented scope:
//   - MULTIPLE chain statements / plans in one program (each with its own .write(oN));
//     a global tempIndex spans all plans (reference/02 H1).
//   - read(oN) starter chains + mid-chain .write(oN) passthrough (_read/_write builtins).
//   - let-bindings: `let x = <expr>` substitution (numbers, enums, surface refs, partial
//     calls) via ProcessVars/Substitute/ResolveCall (reference/02 §2.8-§3).
//   - Multi-input effects (mixer): surface-typed args that are a surface ref (e.g.
//     blendMode(tex: o1)) or an inline chain/read() wiring a second input (§6.1). The
//     ENCLOSING statement's writeName is threaded into nested surface-arg subchains so
//     `prev` resolves to the parent write target (§5.3).
//   - Tier-1 effects, literal + enum + array + color/vec args, palette.
// Staged (NotImplementedException + TODO(scope)), FAIL LOUDLY (never silently wrong):
//   subchain, if/elif, loop-control (break/continue/return), Func, state-value args.
// Implemented: read3d/write3d/3D lane (graph-verified), agents/points, recursive
// oscillator/MIDI/audio automation, loopBegin/End.
//
// PARITY-CRITICAL behaviors replicated:
//  - GLOBAL monotonic tempIndex across all plans; exact `tempIndex++` ORDER defines
//    every temp/from integer (reference/02 H1). Effect step temp is allocated AFTER
//    arg resolution (which may recurse into processChain for inline surface subchains),
//    matching the reference (validator.js: idx = tempIndex++ after the spec.args loop).
//  - Op-name resolution is FIRST-MATCH over [explicit-resolved, ...searchOrder]
//    (reference/02 §5.2 H8).
//  - clamp uses double comparisons; S002 is a warning; out-of-range silently clamped
//    (reference/02 §2.1, H13).
//  - member resolution falls back to 0 (reference/02 §6.6 H14).
//  - args keyed by def.name (DSL name), NOT uniform (reference/02 H9).
//  - errors are collected, not thrown, except missing-search (reference/02 §1.2 H11).
//
// Pure C#, no UnityEngine.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;
using Noisemaker.Hlsl.Compiler.Graph;

namespace Noisemaker.Hlsl.Compiler
{
    public sealed class Validator
    {
        private static readonly HashSet<string> StateSurfaces =
            new HashSet<string> { "time", "frame", "mouse", "resolution", "seed", "a" };
        private static readonly HashSet<string> StateValues = new HashSet<string>
        {
            "time","frame","mouse","resolution","seed","a","u1","u2","u3","u4",
            "s1","s2","b1","b2","a1","a2","deltaTime"
        };
        private static readonly HashSet<string> AllowedStringParams =
            new HashSet<string>
            {
                "text.text", "text.font", "text.justify", "text.style",
                "midi.name", "midi.id", "audio.name", "audio.id"
            };
        private static readonly HashSet<string> SurfacePassthroughCalls =
            new HashSet<string> { "read" };

        private readonly EffectRegistry _reg;
        private readonly List<Diagnostic> _diagnostics = new List<Diagnostic>();
        private readonly Dictionary<string, Node> _symbols = new Dictionary<string, Node>();
        private readonly HashSet<string> _reportedAutomationCycles = new HashSet<string>();
        // Identifier nodes that already received their S003 for a read before the let
        // (upstream validator.js readsBeforeLet WeakSet). pushDiag suppresses any other
        // diagnostic raised on those nodes.
        private readonly HashSet<Node> _readsBeforeLet = new HashSet<Node>();
        // Choice identifiers recorded before let substitution or read-before-let checks
        // (upstream validator.js literals WeakSet / markChoices).
        private readonly HashSet<Node> _literals = new HashSet<Node>();
        // Names of the lets that come after the statement currently being compiled
        // (upstream validator.js pendingLets).
        private HashSet<string> _pendingLets = new HashSet<string>();
        private int _nextVar;
        private List<string> _searchOrder;
        private int _tempIndex;
        private const int MaxAutomationDepth = 8;
        private static readonly Regex ElementIdRe = new Regex(@"^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.Compiled);
        private static readonly Regex Legacy1xShadersRe = new Regex(@"^1(?:\.(?:0|[1-9][0-9]*)){0,2}$", RegexOptions.Compiled);
        private bool _isLegacy1x;
        private sealed class ElementIdRecord { public string Id; public Node At; }
        private readonly Dictionary<StepArgs, ElementIdRecord> _elementIdRecords = new Dictionary<StepArgs, ElementIdRecord>();
        private readonly HashSet<int> _letIdUses = new HashSet<int>();
        private int _letIdOrigins;
        private int _letCallOrigins;
        private readonly HashSet<int> _activeLetCalls = new HashSet<int>();
        // The program directive or the closest seeded element enclosing a surface value.
        private double? _scopeSeed;
        // Occurrence names: the elements of each effect name, counted in source order
        // across the program (validator.js occurrenceCounts / nextOccurrence).
        private readonly Dictionary<string, int> _occurrenceCounts = new Dictionary<string, int>();
        // Key names in the program body: the authored ids written anywhere in it, the
        // ids already claimed, and the other key names given so far (namingBody).
        private HashSet<string> _authoredKeyIds = new HashSet<string>();
        private readonly HashSet<string> _claimedKeyIds = new HashSet<string>();
        private readonly HashSet<string> _givenKeyNames = new HashSet<string>();
        // Let element marks (validator.js declareVar): each let's key, counted once,
        // and the names it gives its elements.
        private readonly Dictionary<string, int> _letDeclarations = new Dictionary<string, int>();
        private readonly Dictionary<string, HashSet<string>> _letNames = new Dictionary<string, HashSet<string>>();
        // The keys of the effect values enclosing the element being compiled: an
        // element passed as a surface argument draws under its value's key.
        private readonly List<string> _valueKeys = new List<string>();
        private string _currentElementKey;
        private string _currentElementKeyHere;

        private Validator(EffectRegistry reg) { _reg = reg; }

        public static ValidateResult Validate(ProgramNode ast, EffectRegistry reg)
        {
            return new Validator(reg).Run(ast);
        }

        private ValidateResult Run(ProgramNode ast)
        {
            string render = ast.Render != null ? ast.Render.Name : null;
            string shadersValue = ast.Shaders != null ? ast.Shaders.Value : null;
            _isLegacy1x = !string.IsNullOrEmpty(shadersValue) && Legacy1xShadersRe.IsMatch(shadersValue);
            _searchOrder = ast.Namespace != null ? ast.Namespace.SearchOrder : null;
            if (_searchOrder == null || _searchOrder.Count == 0)
                throw new Exception("Missing required 'search' directive. Every program must start with 'search <namespace>, ...' to specify namespace search order.");

            _scopeSeed = ast.Seed?.Value;
            _authoredKeyIds = CollectAuthoredIds(ast.Plans, ast.Vars);

            // Statements compile in order (upstream validator.js plan loop). Each one
            // sees the lets written before it, and the latest assignment of a name
            // wins. Lets that come after the last statement are still declared, so
            // their own checks run.
            var topLevelVars = ast.Vars != null ? ast.Vars : new List<VarAssignNode>();
            var planStmts = ast.Plans != null ? ast.Plans : new List<Node>();

            var plans = new List<Plan>();
            ProgramCameraSpec camera = null;
            for (int index = 0; index < planStmts.Count; index++)
            {
                DeclareVarsBefore(topLevelVars, index);
                if (planStmts[index] is ChainStatementNode statement && Parser.IsProgramCameraStatement(statement))
                {
                    var call = (CallNode)statement.Chain[0];
                    if (camera != null)
                    {
                        PushDiag("S001", call, "A program has one camera: this camera() is a second declaration");
                        continue;
                    }
                    ReportReadsBeforeLet(call);
                    camera = DslCompiler.CompileProgramCameraCall(call, node => Substitute(Clone(node)),
                        node => CompileAutomationDescriptor(node));
                    continue;
                }
                Plan p = CompileStmt(planStmts[index]);
                if (p != null) plans.Add(p);
            }
            DeclareVarsBefore(topLevelVars, int.MaxValue);
            SettleElementIds(plans);

            return new ValidateResult
            {
                Plans = plans,
                Diagnostics = _diagnostics,
                Render = render,
                SearchNamespaces = new List<string>(_searchOrder),
                Shaders = shadersValue,
                Camera = camera,
                ProgramSeed = ast.Seed?.Value
            };
        }

        private void MarkLetIds(Node node)
        {
            if (node == null) return;
            switch (node)
            {
                case CallNode c:
                    if (c.Kwargs != null && c.Kwargs.TryGet("_id", out Node cid) && cid is StringNode csn && !csn.LetIdOrigin.HasValue)
                        csn.LetIdOrigin = ++_letIdOrigins;
                    foreach (Node a in c.Args) MarkLetIds(a);
                    if (c.Kwargs != null) foreach (string k in c.Kwargs.Keys) MarkLetIds(c.Kwargs.Get(k));
                    break;
                case ReadNode r:
                    if (r.ElementId is StringNode rsn && !rsn.LetIdOrigin.HasValue) rsn.LetIdOrigin = ++_letIdOrigins;
                    MarkLetIds(r.Surface);
                    break;
                case Read3DNode r3:
                    if (r3.ElementId is StringNode r3sn && !r3sn.LetIdOrigin.HasValue) r3sn.LetIdOrigin = ++_letIdOrigins;
                    MarkLetIds(r3.Tex3d); MarkLetIds(r3.Geo);
                    break;
                case WriteNode w:
                    if (w.ElementId is StringNode wsn && !wsn.LetIdOrigin.HasValue) wsn.LetIdOrigin = ++_letIdOrigins;
                    MarkLetIds(w.Surface);
                    break;
                case Write3DNode w3:
                    if (w3.ElementId is StringNode w3sn && !w3sn.LetIdOrigin.HasValue) w3sn.LetIdOrigin = ++_letIdOrigins;
                    MarkLetIds(w3.Tex3d); MarkLetIds(w3.Geo);
                    break;
                case ChainNode ch:
                    foreach (Node e in ch.Chain) MarkLetIds(e);
                    break;
            }
        }

        private void MarkHeldByLet(Node node)
        {
            if (node == null) return;
            switch (node)
            {
                case CallNode c:
                    c.HeldByLet = true;
                    foreach (Node a in c.Args) MarkHeldByLet(a);
                    if (c.Kwargs != null) foreach (string k in c.Kwargs.Keys) MarkHeldByLet(c.Kwargs.Get(k));
                    break;
                case ChainNode ch:
                    foreach (Node e in ch.Chain) MarkHeldByLet(e);
                    break;
                case ReadNode r:
                    MarkHeldByLet(r.Surface);
                    break;
                case Read3DNode r3:
                    MarkHeldByLet(r3.Tex3d); MarkHeldByLet(r3.Geo);
                    break;
                case WriteNode w:
                    MarkHeldByLet(w.Surface);
                    break;
                case Write3DNode w3:
                    MarkHeldByLet(w3.Tex3d); MarkHeldByLet(w3.Geo);
                    break;
                case SubchainNode sub:
                    foreach (Node e in sub.Body) MarkHeldByLet(e);
                    break;
            }
        }

        // Whether a value is written in a let (validator.js writtenInLet).
        private static bool WrittenInLet(Node value)
        {
            Node head = value is ChainNode ch && ch.Chain.Count > 0 ? ch.Chain[0] : value;
            return head is CallNode call && (call.HeldByLet || call.LetKey != null || call.LetCounted);
        }

        private void RecordElementId(Node idNode, Node element, StepArgs args)
        {
            if (idNode == null) return;
            Node at = idNode.LocLine.HasValue ? idNode : element;
            if (!(idNode is StringNode sn) || sn.VarRef != null || string.IsNullOrEmpty(sn.Value) || !ElementIdRe.IsMatch(sn.Value))
            {
                PushDiag("S001", at, "_id: takes a string literal of letters, digits and '_' that starts with a letter");
                return;
            }
            string idVal = sn.Value;
            args.Set("_id", ArgValue.OfString(idVal));
            if (sn.LetIdOrigin.HasValue)
            {
                if (!_letIdUses.Add(sn.LetIdOrigin.Value))
                {
                    PushDiag("S011", at, "_id: \"" + idVal + "\" is in a 'let' value used more than once, so its uses would share one id");
                    return;
                }
            }
            _elementIdRecords[args] = new ElementIdRecord { Id = idVal, At = at };
        }

        private void RejectValueId(Node node)
        {
            Node idNode = null;
            if (node is ReadNode rn) idNode = rn.ElementId;
            else if (node is Read3DNode r3) idNode = r3.ElementId;
            if (idNode != null)
            {
                Node at = idNode.LocLine.HasValue ? idNode : node;
                PushDiag("S001", at, "_id: names a chain element, and a 'read()' or 'read3d()' passed as a value is not one");
            }
        }

        private void SettleElementIds(List<Plan> plans)
        {
            var byId = new Dictionary<string, List<(Step step, ElementIdRecord rec)>>();
            foreach (Plan plan in plans)
            {
                if (plan?.Chain == null) continue;
                foreach (Step step in plan.Chain)
                {
                    if (step?.Args != null && _elementIdRecords.TryGetValue(step.Args, out ElementIdRecord rec))
                    {
                        if (!byId.TryGetValue(rec.Id, out var list))
                        {
                            list = new List<(Step, ElementIdRecord)>();
                            byId[rec.Id] = list;
                        }
                        list.Add((step, rec));
                    }
                }
            }
            foreach (var kv in byId)
            {
                kv.Value.Sort((a, b) => a.step.Temp.CompareTo(b.step.Temp));
                for (int i = 1; i < kv.Value.Count; i++)
                {
                    kv.Value[i].step.IdDuplicate = true;
                    PushDiag("S010", kv.Value[i].rec.At,
                        "Duplicate _id: \"" + kv.Key + "\": another element, compiled before this one, keeps it");
                }
            }
        }

        // --- element key naming (validator.js namingBody / keyNameFor) --------

        // The authored `_id:` string literals written anywhere in the program body.
        private HashSet<string> CollectAuthoredIds(List<Node> plans, List<VarAssignNode> vars)
        {
            var ids = new HashSet<string>();
            if (plans != null) foreach (Node plan in plans) CollectAuthoredIds(plan, ids);
            if (vars != null) foreach (VarAssignNode v in vars) CollectAuthoredIds(v != null ? v.Expr : null, ids);
            return ids;
        }

        private void CollectAuthoredIds(Node node, HashSet<string> ids)
        {
            if (node == null) return;
            switch (node)
            {
                case ChainStatementNode cs:
                    foreach (Node n in cs.Chain) CollectAuthoredIds(n, ids);
                    break;
                case ChainNode ch:
                    foreach (Node n in ch.Chain) CollectAuthoredIds(n, ids);
                    break;
                case CallNode c:
                    if (c.Kwargs != null && c.Kwargs.Has("_id")) AddAuthoredId(c.Kwargs.Get("_id"), ids);
                    foreach (Node a in c.Args) CollectAuthoredIds(a, ids);
                    if (c.Kwargs != null) foreach (string k in c.Kwargs.Keys) CollectAuthoredIds(c.Kwargs.Get(k), ids);
                    break;
                case ReadNode rd:
                    AddAuthoredId(rd.ElementId, ids);
                    CollectAuthoredIds(rd.Surface, ids);
                    break;
                case Read3DNode r3:
                    AddAuthoredId(r3.ElementId, ids);
                    CollectAuthoredIds(r3.Tex3d, ids);
                    CollectAuthoredIds(r3.Geo, ids);
                    break;
                case WriteNode wn:
                    AddAuthoredId(wn.ElementId, ids);
                    CollectAuthoredIds(wn.Surface, ids);
                    break;
                case Write3DNode w3:
                    AddAuthoredId(w3.ElementId, ids);
                    CollectAuthoredIds(w3.Tex3d, ids);
                    CollectAuthoredIds(w3.Geo, ids);
                    break;
                case SubchainNode sub:
                    foreach (Node n in sub.Body) CollectAuthoredIds(n, ids);
                    break;
                case VarAssignNode va:
                    CollectAuthoredIds(va.Expr, ids);
                    break;
            }
        }

        private static void AddAuthoredId(Node idNode, HashSet<string> ids)
        {
            if (idNode is StringNode sn && !string.IsNullOrEmpty(sn.Value) && ElementIdRe.IsMatch(sn.Value))
                ids.Add(sn.Value);
        }

        private string NextOccurrence(string effectName)
        {
            int n = (_occurrenceCounts.TryGetValue(effectName, out int prior) ? prior : 0) + 1;
            _occurrenceCounts[effectName] = n;
            return effectName + "_" + n.ToString(CultureInfo.InvariantCulture);
        }

        // Join key segments with '/', leaving out empty ones (draws.js joinKey).
        private static string JoinKey(params string[] segments)
        {
            var parts = new List<string>();
            foreach (string segment in segments)
                if (!string.IsNullOrEmpty(segment)) parts.Add(segment);
            return string.Join("/", parts);
        }

        // A let's key segment: `let:<name>`, and `#<k>` from its second declaration
        // in one scope (validator.js letKeyOf).
        private string LetKeyOf(string name)
        {
            string scopeKey = "|" + name + "|effect";
            int k = (_letDeclarations.TryGetValue(scopeKey, out int prior) ? prior : 0) + 1;
            _letDeclarations[scopeKey] = k;
            return k == 1 ? "let:" + name : "let:" + name + "#" + k.ToString(CultureInfo.InvariantCulture);
        }

        // The calls of a let's chain, or the call itself.
        private static IEnumerable<CallNode> ChainCalls(Node node)
        {
            if (node is ChainNode chain)
            {
                foreach (Node entry in chain.Chain)
                    if (entry is CallNode c && c.Name != null) yield return c;
            }
            else if (node is CallNode call && call.Name != null)
            {
                yield return call;
            }
        }

        private string OccurrenceOf(CallNode call, string opName = null)
        {
            if (string.IsNullOrEmpty(opName)) FindSpec(call, out opName);
            string first = !string.IsNullOrEmpty(opName) ? SeededDraw.DrawKeyEffectName(opName) : null;
            if (!string.IsNullOrEmpty(first) && first != opName)
            {
                int dot = first.LastIndexOf('.');
                return dot >= 0 ? first.Substring(dot + 1) : first;
            }
            return call.Name;
        }

        private readonly struct BoundArg
        {
            public readonly ParamDef Def;
            public readonly Node RawNode;
            public readonly bool HasSplat;
            public readonly double Splat;

            public BoundArg(ParamDef def, Node rawNode, bool hasSplat = false, double splat = 0.0)
            {
                Def = def;
                RawNode = rawNode;
                HasSplat = hasSplat;
                Splat = splat;
            }
        }

        // Bind a call's arguments to its op's parameters (validator.js bindArguments):
        // dense positional cursor against unfilled parameter slots for written-mixed calls,
        // or slot-indexed binding when there are no keywords or when keywords and positionals
        // met through a `let` merge.
        private List<BoundArg> BindArguments(CallNode call, List<ParamDef> specArgs, OrderedKwargs kw, out int consumed)
        {
            List<Node> positionals = call.Args ?? new List<Node>();
            int posCursor = 0;
            bool byIndex = (kw == null || kw.Count == 0) || call.PositionalsByIndex;
            int colorSplatLimit = call.PositionalsByIndex ? call.ColorSplatLimit : int.MaxValue;
            Dictionary<string, double> splatValues = null;
            Node splatSource = null;
            var bound = new List<BoundArg>(specArgs.Count);
            for (int i = 0; i < specArgs.Count; i++)
            {
                ParamDef def = specArgs[i];
                if (byIndex) posCursor = i;
                bool fromKeyword = kw != null && kw.Has(def.Name) && kw.Get(def.Name) != null;

                // Positional hex color splats across r/g/b even when a keyword overrides r.
                if (posCursor < colorSplatLimit && posCursor < positionals.Count
                    && def.Type != "color" && def.Name == "r"
                    && i + 2 < specArgs.Count && specArgs[i + 1].Name == "g" && specArgs[i + 2].Name == "b")
                {
                    Node source = positionals[posCursor];
                    Node positional = Substitute(source);
                    if (positional is ColorNode cnode && cnode.Value != null && cnode.Value.Length >= 3)
                    {
                        splatSource = source;
                        posCursor++;
                        splatValues = new Dictionary<string, double>
                        {
                            { def.Name, cnode.Value[0] },
                            { specArgs[i + 1].Name, cnode.Value[1] },
                            { specArgs[i + 2].Name, cnode.Value[2] }
                        };
                    }
                }

                if (!fromKeyword && splatValues != null && splatValues.TryGetValue(def.Name, out double splatVal))
                {
                    bound.Add(new BoundArg(def, splatSource, true, splatVal));
                    continue;
                }

                Node rawNode = null;
                if (fromKeyword)
                {
                    rawNode = kw.Get(def.Name);
                }
                else if (posCursor < positionals.Count)
                {
                    rawNode = positionals[posCursor];
                    posCursor++;
                }
                bound.Add(new BoundArg(def, rawNode));
            }
            consumed = byIndex ? specArgs.Count : posCursor;
            return bound;
        }

        // The effect values a call passes to its surface parameters (validator.js
        // effectValuesOf/isEffectValue): chains or calls that are not surface refs.
        private IEnumerable<Node> EffectValuesOf(CallNode call)
        {
            string opName;
            OpSpec spec = FindSpec(call, out opName);
            if (spec == null) yield break;
            OrderedKwargs kw = call.Kwargs;
            if (kw != null && spec.ParamAliases.Count > 0)
            {
                var migrated = new OrderedKwargs();
                foreach (string k in kw.Keys) migrated.Set(k, kw.Get(k));
                foreach (var alias in spec.ParamAliases)
                {
                    if (!migrated.Has(alias.Key)) continue;
                    if (!migrated.Has(alias.Value)) migrated.Set(alias.Value, migrated.Get(alias.Key));
                    migrated.Remove(alias.Key);
                }
                kw = migrated;
            }
            int consumed;
            foreach (BoundArg binding in BindArguments(call, spec.Args, kw, out consumed))
            {
                if (binding.Def.Type != "surface" || binding.HasSplat) continue;
                Node node = binding.RawNode;
                if (node == null) continue;
                Node head = node is ChainNode ch && ch.Chain.Count > 0 ? ch.Chain[0] : node;
                if (!(head is CallNode hc) || hc.Name == null) continue;
                if (CallToSurface(node) != null) continue;
                yield return node;
            }
        }

        private OpSpec FindSpec(CallNode call, out string opName)
        {
            List<string> searchOrder = call.Namespace != null && call.Namespace.SearchOrder != null
                ? call.Namespace.SearchOrder : _searchOrder;
            var candidates = new List<string>();
            if (call.Namespace != null && call.Namespace.Resolved != null)
                candidates.Add(call.Namespace.Resolved + "." + call.Name);
            if (searchOrder != null) foreach (string ns in searchOrder) candidates.Add(ns + "." + call.Name);
            foreach (string cand in candidates)
            {
                OpSpec spec = _reg.GetOp(cand);
                if (spec != null) { opName = cand; return spec; }
            }
            opName = null;
            return null;
        }

        // Count and mark the elements written in a let, once, at its declaration
        // (validator.js markLetElements / markLetValue).
        private void MarkLetElements(Node expr, string name)
        {
            string letKey = LetKeyOf(name);
            var own = new List<CallNode>();
            foreach (CallNode c in ChainCalls(expr))
            {
                if (c.LetKey == null)
                {
                    c.LetKey = letKey;
                    c.LetScope = "";
                    c.LetOccurrence = NextOccurrence(OccurrenceOf(c));
                    own.Add(c);
                }
                else if (c.LetCallName != null)
                {
                    c.LetKey = letKey;
                    c.LetScope = "";
                    c.LetName = null;
                    own.Add(c);
                }
                foreach (Node value in EffectValuesOf(c)) MarkLetValue(value);
            }
            NameLetElements(own, letKey);
        }

        private void MarkLetValue(Node node)
        {
            foreach (CallNode c in ChainCalls(node))
            {
                if (!c.LetCounted && c.LetKey == null)
                {
                    c.LetCounted = true;
                    NextOccurrence(OccurrenceOf(c));
                }
                foreach (Node value in EffectValuesOf(c)) MarkLetValue(value);
            }
        }

        private void NameLetElements(List<CallNode> own, string letKey)
        {
            var names = new HashSet<string>();
            foreach (CallNode c in own)
            {
                if (c.Kwargs != null && c.Kwargs.Has("_id") &&
                    c.Kwargs.Get("_id") is StringNode id && !string.IsNullOrEmpty(id.Value) &&
                    ElementIdRe.IsMatch(id.Value) && !names.Contains(id.Value))
                {
                    c.LetName = id.Value;
                    names.Add(id.Value);
                }
            }
            foreach (CallNode c in own)
            {
                if (c.LetName != null) continue;
                string name = c.LetOccurrence;
                while (names.Contains(name)) name += "'";
                if (name != c.LetOccurrence)
                    PushDiag("S014", c, "'" + c.LetOccurrence + "' is another element's _id: in this let, so this element draws as '" + name + "'");
                c.LetName = name;
                names.Add(name);
            }
            _letNames[letKey] = names;
        }

        // The key name of a let's element: the name the let gave it, or an `_id:`
        // written where the let is called if no earlier element claimed it
        // (validator.js letKeyName).
        private string LetKeyName(CallNode call, Node idNode)
        {
            string own = call.LetName;
            if (idNode is StringNode sn && !string.IsNullOrEmpty(sn.Value) &&
                ElementIdRe.IsMatch(sn.Value) && !sn.LetIdOrigin.HasValue &&
                !_claimedKeyIds.Contains(sn.Value))
            {
                _claimedKeyIds.Add(sn.Value);
                HashSet<string> names;
                string name = sn.Value;
                if (call.LetKey != null && _letNames.TryGetValue(call.LetKey, out names))
                    while (names.Contains(name)) name += "'";
                return name;
            }
            return own;
        }

        // An element's key name: its `_id:` if this is the first element of the body
        // to claim it, otherwise its occurrence name, with `'` added while that name
        // is an authored id or already given (validator.js keyNameFor).
        private string KeyNameFor(string occurrence, Node idNode, Node at)
        {
            if (idNode is StringNode sn && !string.IsNullOrEmpty(sn.Value) &&
                ElementIdRe.IsMatch(sn.Value) && !_claimedKeyIds.Contains(sn.Value))
            {
                _claimedKeyIds.Add(sn.Value);
                return sn.Value;
            }
            string name = occurrence;
            while (_authoredKeyIds.Contains(name) || _givenKeyNames.Contains(name)) name += "'";
            _givenKeyNames.Add(name);
            if (name != occurrence)
                PushDiag("S014", at, "'" + occurrence + "' is another element's _id:, so this element draws as '" + name + "'");
            return name;
        }

        // --- diagnostics ----------------------------------------------------

        private void PushDiag(string code, Node node, string message = null)
        {
            if (node != null && _readsBeforeLet.Contains(node)) return;
            if (message == null) message = DiagnosticTable.DefaultMessage(code);
            string identName = ExtractIdentifierName(node);
            string enriched = message;
            if (identName != null && !message.Contains(identName) && !message.Contains("'"))
                enriched = message + ": '" + identName + "'";
            var diag = new Diagnostic
            {
                Code = code,
                Stage = DiagnosticTable.Stage(code),
                Message = enriched,
                Severity = DiagnosticTable.Severity(code),
                Identifier = identName
            };
            if (node != null && node.LocLine.HasValue)
            {
                int line = node.LocLine.Value;
                int? col = node.LocColumn.HasValue ? node.LocColumn : node.LocCol;
                diag.Line = line;
                diag.Column = col;
                if (col.HasValue)
                {
                    diag.Location = new DiagnosticLocation { Line = line, Column = col.Value };
                }
            }
            _diagnostics.Add(diag);
        }

        private static string ExtractIdentifierName(Node node)
        {
            if (node == null) return null;
            switch (node)
            {
                case IdentNode i: return i.Name;
                case MemberNode m: return string.Join(".", m.Path);
                case CallNode c: return c.Name;
                case NumberNode n when n.Value != 0: return FormatAutomationNumber(n.Value);
                case BooleanNode b when b.Value: return "true";
                case StringNode text when !string.IsNullOrEmpty(text.Value): return text.Value;
                case FuncNode f when f.Src != null:
                    return "{" + f.Src.Substring(0, Math.Min(30, f.Src.Length)) + (f.Src.Length > 30 ? "..." : "") + "}";
            }
            return "[" + node.Kind + "]";
        }

        // --- vars / symbols (reference/02 §3) -------------------------------

        // Substitution can put a copy of a call inside another copy of it.
        // Give each stored occurrence its own identity before any uses clone it.
        private void NumberLetCalls(Node node)
        {
            if (node is CallNode call) call.LetCallOrigin = ++_letCallOrigins;
            foreach (Node child in ChildNodes(node)) NumberLetCalls(child);
        }

        private void ProcessVar(VarAssignNode v)
        {
            Node cloned = Clone(v.Expr);
            MarkLetIds(cloned);
            MarkHeldByLet(cloned);
            Node expr = Substitute(cloned, new List<string> { v.Name });
            if (expr == null || (expr is IdentNode idn && (idn.Name == "null" || idn.Name == "undefined")))
            {
                PushDiag("S004", v);
                return;
            }
            if (expr is IdentNode ie && !_symbols.ContainsKey(ie.Name) && !StateValues.Contains(ie.Name)
                && _reg.GetOp(ie.Name) == null && !CanResolveOpName(ie.Name))
            {
                PushDiag("S003", ie);
                return;
            }
            // An effect chain or call held by a let counts its elements once, here,
            // and every use draws under the let's key (validator.js declareVar).
            if ((expr is ChainNode || expr is CallNode) &&
                !(expr is CallNode vecCall && (vecCall.Name == "vec2" || vecCall.Name == "vec3" || vecCall.Name == "vec4")) &&
                !Parser.IsRandomCall(expr))
            {
                NumberLetCalls(expr);
                MarkLetElements(expr, v.Name);
            }

            if (expr is ChainNode cn && cn.Chain.Count == 1)
            {
                _symbols[v.Name] = cn.Chain[0];
            }
            else if (expr is MemberNode mn)
            {
                double? resolved = ResolveEnumNumber(mn.Path);
                if (resolved.HasValue) _symbols[v.Name] = new NumberNode { Value = resolved.Value };
                else _symbols[v.Name] = expr;
            }
            else
            {
                _symbols[v.Name] = expr;
            }
        }

        // Top-level lets are declared in statement order (upstream declareVarsBefore).
        // `pendingLets` holds the names of the lets that come after the current plan.
        private void DeclareVarsBefore(List<VarAssignNode> topLevelVars, int planIndex)
        {
            while (_nextVar < topLevelVars.Count && topLevelVars[_nextVar].PlanIndex <= planIndex)
            {
                ProcessVar(topLevelVars[_nextVar++]);
            }
            _pendingLets = new HashSet<string>();
            for (int i = _nextVar; i < topLevelVars.Count; i++) _pendingLets.Add(topLevelVars[i].Name);
        }

        // A statement that reads a variable before any let assigns it gets S003
        // "Variable used before assignment" at the identifier, with its source
        // location. Other diagnostics for that identifier node are not added
        // (upstream reportReadsBeforeLet + the readsBeforeLet set in pushDiag).
        private void ReportReadsBeforeLet(Node node)
        {
            if (_pendingLets.Count == 0 || node == null) return;
            if (_literals.Contains(node)) return;
            if (node is CallNode || node is OscillatorNode || node is MidiNode || node is AudioNode)
                MarkChoices(node);
            if (node is IdentNode ident)
            {
                if (_pendingLets.Contains(ident.Name) && !_symbols.ContainsKey(ident.Name)
                    && _readsBeforeLet.Add(ident))
                {
                    // Upstream pushes S003 on a fresh {type:'Ident', name, loc} built
                    // from the private position, so only this diagnostic carries a
                    // location and the public AST is untouched.
                    var located = new IdentNode { Name = ident.Name, LocLine = ident.SourceLine, LocCol = ident.SourceCol };
                    PushDiag("S003", located);
                }
                return;
            }
            if (node is OscillatorNode osc)
            {
                if (!IsStdEnumChoice(osc.OscType, "oscKind")) ReportReadsBeforeLet(osc.OscType);
                ReportReadsBeforeLet(osc.Min);
                ReportReadsBeforeLet(osc.Max);
                ReportReadsBeforeLet(osc.Speed);
                ReportReadsBeforeLet(osc.Offset);
                ReportReadsBeforeLet(osc.Seed);
                return;
            }
            if (node is MidiNode midi)
            {
                ReportReadsBeforeLet(midi.Channel);
                if (!IsStdEnumChoice(midi.Mode, "midiMode")) ReportReadsBeforeLet(midi.Mode);
                ReportReadsBeforeLet(midi.Min);
                ReportReadsBeforeLet(midi.Max);
                ReportReadsBeforeLet(midi.Sensitivity);
                ReportReadsBeforeLet(midi.Name);
                ReportReadsBeforeLet(midi.Id);
                ReportReadsBeforeLet(midi.Cc);
                ReportReadsBeforeLet(midi.Nrpn);
                if (!IsStdEnumChoice(midi.Zone, "midiZone")) ReportReadsBeforeLet(midi.Zone);
                ReportReadsBeforeLet(midi.Members);
                return;
            }
            if (node is AudioNode audio)
            {
                if (!IsStdEnumChoice(audio.Band, "audioBand")) ReportReadsBeforeLet(audio.Band);
                ReportReadsBeforeLet(audio.Min);
                ReportReadsBeforeLet(audio.Max);
                ReportReadsBeforeLet(audio.Channel);
                ReportReadsBeforeLet(audio.Name);
                ReportReadsBeforeLet(audio.Id);
                return;
            }
            foreach (Node child in ChildNodes(node)) ReportReadsBeforeLet(child);
        }

        // Upstream reportReadsBeforeLet walks Object.values(node) generically; walk
        // public Node-valued properties, node lists and ordered kwargs the same way.
        private static IEnumerable<Node> ChildNodes(Node node)
        {
            foreach (System.Reflection.PropertyInfo prop in node.GetType().GetProperties())
            {
                if (prop.Name == "Kind") continue;
                object value;
                try { value = prop.GetValue(node); } catch { continue; }
                if (value is Node child) yield return child;
                else if (value is IEnumerable<Node> list)
                {
                    foreach (Node item in list)
                        if (item != null) yield return item;
                }
                else if (value is OrderedKwargs kwargs)
                {
                    foreach (string key in kwargs.Keys)
                    {
                        Node kv = kwargs.Get(key);
                        if (kv != null) yield return kv;
                    }
                }
            }
        }

        // --- enum resolution (reference/02 §2.5) ----------------------------

        // Returns the numeric value of an enum path from the enum registries alone,
        // independent of same-named program let bindings (enumPaths.js parameterChoices).
        private static double? ResolveEnumRegistryNumber(IReadOnlyList<string> path)
        {
            if (path == null || path.Count == 0) return null;
            EnumNode node;
            if (!Enums.TryGetHead(path[0], out node)) return null;
            for (int i = 1; i < path.Count; i++)
            {
                if (node == null || node.HasValue) return null;
                if (!node.Children.TryGet(path[i], out node)) return null;
            }
            return (node != null && node.HasValue) ? (double?)node.Value : null;
        }

        // Returns the numeric value of a path, or null if not a number. Precedence:
        // symbols > project enums > std enums (reference/02 §2.5 H3).
        private double? ResolveEnumNumber(IReadOnlyList<string> path)
        {
            if (path == null || path.Count == 0) return null;
            string head = path[0];
            // symbols
            if (_symbols.TryGetValue(head, out Node sym))
            {
                if (path.Count == 1)
                {
                    if (sym is NumberNode nn) return nn.Value;
                    if (sym is BooleanNode bn) return bn.Value ? 1 : 0;
                    return null;
                }
                return null; // symbol subtrees are not enum trees in this scope
            }
            return ResolveEnumRegistryNumber(path);
        }

        private static double? ResolveParameterChoiceNumber(ParamDef def, string name)
        {
            if (def == null || string.IsNullOrEmpty(name) || name.EndsWith(":", StringComparison.Ordinal))
                return null;
            List<string> prefix = EnumPaths.NormalizeMemberPath(def.Enum ?? def.EnumPath);
            if (prefix != null)
            {
                var path = new List<string>(prefix.Count + 1);
                path.AddRange(prefix);
                path.Add(name);
                double? regVal = ResolveEnumRegistryNumber(path);
                if (regVal.HasValue) return regVal;
            }
            if (def.Choices != null && def.Choices.TryGetValue(name, out double cv))
                return cv;
            return null;
        }

        private static double? ResolveStdEnumNumber(string enumName, string memberName)
        {
            if (string.IsNullOrEmpty(enumName) || string.IsNullOrEmpty(memberName)) return null;
            if (!Enums.Std.TryGet(enumName, out EnumNode head) || head == null || head.HasValue) return null;
            if (!head.Children.TryGet(memberName, out EnumNode leaf) || leaf == null || !leaf.HasValue) return null;
            return leaf.Value;
        }

        private static bool StdEnumHasValue(string enumName, double value)
        {
            if (string.IsNullOrEmpty(enumName)) return false;
            if (!Enums.Std.TryGet(enumName, out EnumNode head) || head == null || head.HasValue) return false;
            foreach (string key in head.Children.Keys)
            {
                if (head.Children.TryGet(key, out EnumNode leaf) && leaf != null && leaf.HasValue && leaf.Value == value)
                    return true;
            }
            return false;
        }

        private static bool IsStdEnumChoice(Node node, string enumName)
        {
            return node is IdentNode ident && ResolveStdEnumNumber(enumName, ident.Name).HasValue;
        }

        private static bool IsOwnChoice(ParamDef def, string name)
        {
            if (def == null || string.IsNullOrEmpty(name)) return false;
            if (ResolveParameterChoiceNumber(def, name).HasValue) return true;
            return def.StringChoices != null && def.StringChoices.ContainsKey(name);
        }

        private OpSpec FindCallOpSpec(CallNode call)
        {
            if (call == null || string.IsNullOrEmpty(call.Name)) return null;
            if (call.Namespace != null && !string.IsNullOrEmpty(call.Namespace.Resolved))
            {
                OpSpec resolved = _reg.GetOp(call.Namespace.Resolved + "." + call.Name);
                if (resolved != null) return resolved;
            }
            List<string> order = call.Namespace != null && call.Namespace.SearchOrder != null
                ? call.Namespace.SearchOrder
                : _searchOrder;
            if (order != null)
            {
                foreach (string ns in order)
                {
                    OpSpec s = _reg.GetOp(ns + "." + call.Name);
                    if (s != null) return s;
                }
            }
            return null;
        }

        private static ParamDef FindParamDef(List<ParamDef> args, string name)
        {
            if (args == null || string.IsNullOrEmpty(name)) return null;
            for (int i = 0; i < args.Count; i++)
                if (args[i].Name == name) return args[i];
            return null;
        }

        private void MarkChoiceArg(Node value, ParamDef def)
        {
            if (value == null || def == null) return;
            if (def.Choices == null && def.StringChoices == null &&
                string.IsNullOrEmpty(def.Enum) && string.IsNullOrEmpty(def.EnumPath)) return;
            if (value is IdentNode ident && IsOwnChoice(def, ident.Name))
            {
                _literals.Add(ident);
            }
            else if (value is CallNode pick && pick.Name == "pick" && pick.Args != null)
            {
                foreach (Node arg in pick.Args) MarkChoiceArg(arg, def);
            }
        }

        // Record choice identifiers before any let lookup can turn them into a variable
        // (upstream validator.js markChoices + enumPaths.js enumArguments).
        private void MarkChoices(Node node)
        {
            if (node == null) return;
            if (node is OscillatorNode osc)
            {
                if (IsStdEnumChoice(osc.OscType, "oscKind")) _literals.Add(osc.OscType);
                return;
            }
            if (node is MidiNode midi)
            {
                if (IsStdEnumChoice(midi.Mode, "midiMode")) _literals.Add(midi.Mode);
                if (IsStdEnumChoice(midi.Zone, "midiZone")) _literals.Add(midi.Zone);
                return;
            }
            if (node is AudioNode audio)
            {
                if (IsStdEnumChoice(audio.Band, "audioBand")) _literals.Add(audio.Band);
                return;
            }
            if (!(node is CallNode call)) return;
            OpSpec spec = FindCallOpSpec(call);
            if (spec == null || spec.Args == null || spec.Args.Count == 0) return;

            var filled = new HashSet<string>();
            if (call.Kwargs != null)
            {
                foreach (string key in call.Kwargs.Keys)
                {
                    string paramName = spec.ParamAliases.TryGetValue(key, out string aliased) ? aliased : key;
                    filled.Add(paramName);
                    MarkChoiceArg(call.Kwargs.Get(key), FindParamDef(spec.Args, paramName));
                }
            }
            if (call.Args != null && call.Args.Count > 0)
            {
                int index = 0;
                for (int i = 0; i < spec.Args.Count && index < call.Args.Count; i++)
                {
                    ParamDef def = spec.Args[i];
                    if (filled.Contains(def.Name) && !call.PositionalsByIndex) continue;
                    MarkChoiceArg(call.Args[index++], def);
                }
            }
        }

        private bool CanResolveOpName(string name)
        {
            foreach (string ns in _searchOrder)
                if (_reg.GetOp(ns + "." + name) != null) return true;
            return false;
        }

        // --- clone / substitute (reference/02 §2.6 / §2.10) -----------------

        // JSON deep-clone analog (reference/02 §2.6). Only the node shapes that flow
        // through substitution in the first-cut scope are cloned structurally.
        private Node Clone(Node node)
        {
            Node copy;
            switch (node)
            {
                case null: return null;
                case NumberNode n: copy = new NumberNode { Value = n.Value, VarRef = n.VarRef }; break;
                case StringNode s: copy = new StringNode { Value = s.Value, VarRef = s.VarRef, LetIdOrigin = s.LetIdOrigin }; break;
                case BooleanNode b: copy = new BooleanNode { Value = b.Value }; break;
                case ColorNode c: copy = new ColorNode { Value = (double[])c.Value.Clone() }; break;
                case IdentNode i: copy = new IdentNode { Name = i.Name, VarRef = i.VarRef }; break;
                case MemberNode m: copy = new MemberNode { Path = new List<string>(m.Path), VarRef = m.VarRef }; break;
                case OutputRefNode o: copy = new OutputRefNode { Name = o.Name }; break;
                case SurfaceRefNode sr: copy = new SurfaceRefNode(sr.Kind) { Name = sr.Name }; break;
                case ArrayLiteralNode a:
                {
                    var els = new List<Node>();
                    foreach (Node e in a.Elements) els.Add(Clone(e));
                    copy = new ArrayLiteralNode { Elements = els };
                    break;
                }
                case FuncNode f: copy = new FuncNode { Src = f.Src }; break;
                case ReadNode r: copy = new ReadNode { Surface = Clone(r.Surface), Skip = r.Skip, ElementId = Clone(r.ElementId) }; break;
                case Read3DNode r3: copy = new Read3DNode { Tex3d = Clone(r3.Tex3d), Geo = Clone(r3.Geo), Skip = r3.Skip, ElementId = Clone(r3.ElementId) }; break;
                case CallNode call: copy = CloneCall(call); break;
                case ChainNode chain:
                {
                    var c = new ChainNode();
                    foreach (Node e in chain.Chain) c.Chain.Add(Clone(e));
                    copy = c;
                    break;
                }
                case OscillatorNode osc:
                    copy = new OscillatorNode
                    {
                        OscType = Clone(osc.OscType), Min = Clone(osc.Min), Max = Clone(osc.Max),
                        Speed = Clone(osc.Speed), Offset = Clone(osc.Offset), Seed = Clone(osc.Seed),
                        VarRef = osc.VarRef
                    };
                    break;
                case MidiNode mi:
                    copy = new MidiNode
                    {
                        Channel = Clone(mi.Channel), Mode = Clone(mi.Mode), Min = Clone(mi.Min),
                        Max = Clone(mi.Max), Sensitivity = Clone(mi.Sensitivity),
                        Name = Clone(mi.Name), Id = Clone(mi.Id),
                        Cc = Clone(mi.Cc), Nrpn = Clone(mi.Nrpn), Zone = Clone(mi.Zone), Members = Clone(mi.Members),
                        VarRef = mi.VarRef
                    };
                    break;
                case AudioNode au:
                    copy = new AudioNode
                    {
                        Band = Clone(au.Band), Min = Clone(au.Min), Max = Clone(au.Max),
                        Channel = Clone(au.Channel), Name = Clone(au.Name), Id = Clone(au.Id),
                        VarRef = au.VarRef
                    };
                    break;
                default: copy = node; break;
            }
            copy.LocLine = node.LocLine;
            copy.LocCol = node.LocCol;
            copy.LocColumn = node.LocColumn;
            // Upstream's processChain shallow-copies the call and substitute() hands
            // unknown identifiers through unchanged, so the readsBeforeLet set (keyed
            // by node identity) still suppresses follow-up diagnostics on the
            // processed copy. Our Clone is deep, so propagate the marker.
            if (node != null && _readsBeforeLet.Contains(node)) _readsBeforeLet.Add(copy);
            if (node != null && _literals.Contains(node)) _literals.Add(copy);
            return copy;
        }

        private CallNode CloneCall(CallNode call)
        {
            var c = new CallNode
            {
                Name = call.Name,
                Namespace = call.Namespace,
                HeldByLet = call.HeldByLet,
                PositionalsByIndex = call.PositionalsByIndex,
                ColorSplatLimit = call.ColorSplatLimit
            };
            foreach (Node a in call.Args) c.Args.Add(Clone(a));
            if (call.Kwargs != null)
            {
                c.Kwargs = new OrderedKwargs();
                foreach (string k in call.Kwargs.Keys) c.Kwargs.Set(k, Clone(call.Kwargs.Get(k)));
            }
            CopyLetMarks(call, c);
            return c;
        }

        private static bool IsWrittenMixed(CallNode call)
        {
            if (call == null || call.PositionalsByIndex) return false;
            return call.Args != null && call.Args.Count > 0 && call.Kwargs != null && call.Kwargs.Count > 0;
        }

        // The marks survive clone/substitute, so every use of a let carries them
        // (validator.js LET_MARKS / copyLetMarks).
        private static void CopyLetMarks(CallNode from, CallNode to)
        {
            if (from == null || to == null) return;
            to.LetCallOrigin = from.LetCallOrigin;
            if (from.LetKey != null) to.LetKey = from.LetKey;
            if (from.LetScope != null) to.LetScope = from.LetScope;
            if (from.LetOccurrence != null) to.LetOccurrence = from.LetOccurrence;
            if (from.LetName != null) to.LetName = from.LetName;
            if (from.LetCounted) to.LetCounted = true;
        }

        // recursive variable inlining (reference/02 §2.10).
        private Node Substitute(Node node, List<string> resolving = null)
        {
            if (node == null) return null;
            if (_literals.Contains(node)) return node;
            if (node is CallNode || node is OscillatorNode || node is MidiNode || node is AudioNode)
                MarkChoices(node);
            if (resolving == null) resolving = new List<string>();
            if (node is IdentNode cycleIdent && resolving.Contains(cycleIdent.Name))
            {
                int cycleStart = resolving.IndexOf(cycleIdent.Name);
                var cycle = resolving.GetRange(cycleStart, resolving.Count - cycleStart);
                cycle.Add(cycleIdent.Name);
                string cycleKey = string.Join(" -> ", cycle);
                if (_reportedAutomationCycles.Add(cycleKey))
                    PushDiag("S001", cycleIdent, "Automation cycle detected: " + cycleKey);
                return new NumberNode
                {
                    Value = 0,
                    LocLine = cycleIdent.LocLine,
                    LocCol = cycleIdent.LocCol,
                    LocColumn = cycleIdent.LocColumn
                };
            }
            if (node is IdentNode id && _symbols.ContainsKey(id.Name))
            {
                var nested = new List<string>(resolving) { id.Name };
                Node result = Substitute(Clone(_symbols[id.Name]), nested);
                if (result != null) SetVarRef(result, id.Name);
                return result;
            }
            if (node is OscillatorNode osc)
            {
                if (!IsStdEnumChoice(osc.OscType, "oscKind"))
                    osc.OscType = Substitute(osc.OscType, resolving);
                osc.Min = Substitute(osc.Min, resolving);
                osc.Max = Substitute(osc.Max, resolving);
                osc.Speed = Substitute(osc.Speed, resolving);
                osc.Offset = Substitute(osc.Offset, resolving);
                osc.Seed = Substitute(osc.Seed, resolving);
                return osc;
            }
            if (node is MidiNode midi)
            {
                midi.Channel = Substitute(midi.Channel, resolving);
                if (!IsStdEnumChoice(midi.Mode, "midiMode"))
                    midi.Mode = Substitute(midi.Mode, resolving);
                midi.Min = Substitute(midi.Min, resolving);
                midi.Max = Substitute(midi.Max, resolving);
                midi.Sensitivity = Substitute(midi.Sensitivity, resolving);
                midi.Name = Substitute(midi.Name, resolving);
                midi.Id = Substitute(midi.Id, resolving);
                midi.Cc = Substitute(midi.Cc, resolving);
                midi.Nrpn = Substitute(midi.Nrpn, resolving);
                if (!IsStdEnumChoice(midi.Zone, "midiZone"))
                    midi.Zone = Substitute(midi.Zone, resolving);
                midi.Members = Substitute(midi.Members, resolving);

                return midi;
            }
            if (node is AudioNode audio)
            {
                if (!IsStdEnumChoice(audio.Band, "audioBand"))
                    audio.Band = Substitute(audio.Band, resolving);
                audio.Min = Substitute(audio.Min, resolving);
                audio.Max = Substitute(audio.Max, resolving);
                audio.Channel = Substitute(audio.Channel, resolving);
                audio.Name = Substitute(audio.Name, resolving);
                audio.Id = Substitute(audio.Id, resolving);
                return audio;
            }
            if (node is ChainNode chain)
            {
                var c = new ChainNode();
                foreach (Node e in chain.Chain)
                {
                    if (e is CallNode call)
                    {
                        MarkChoices(call);
                        var mapped = new CallNode
                        {
                            Name = call.Name,
                            Namespace = call.Namespace,
                            PositionalsByIndex = call.PositionalsByIndex,
                            ColorSplatLimit = call.ColorSplatLimit,
                            LocLine = call.LocLine,
                            LocCol = call.LocCol,
                            LocColumn = call.LocColumn
                        };
                        foreach (Node a in call.Args) mapped.Args.Add(Substitute(a, resolving));
                        if (call.Kwargs != null)
                        {
                            mapped.Kwargs = new OrderedKwargs();
                            foreach (string k in call.Kwargs.Keys) mapped.Kwargs.Set(k, Substitute(call.Kwargs.Get(k), resolving));
                        }
                        CopyLetMarks(call, mapped);
                        if (resolving.Count > 0 || call.HeldByLet) mapped.HeldByLet = true;
                        c.Chain.Add(ResolveCall(mapped));
                    }
                    else c.Chain.Add(Substitute(e, resolving));
                }
                return c;
            }
            if (node is CallNode cn)
            {
                var mapped = new CallNode
                {
                    Name = cn.Name,
                    Namespace = cn.Namespace,
                    PositionalsByIndex = cn.PositionalsByIndex,
                    ColorSplatLimit = cn.ColorSplatLimit,
                    LocLine = cn.LocLine,
                    LocCol = cn.LocCol,
                    LocColumn = cn.LocColumn
                };
                foreach (Node a in cn.Args) mapped.Args.Add(Substitute(a, resolving));
                if (cn.Kwargs != null)
                {
                    mapped.Kwargs = new OrderedKwargs();
                    foreach (string k in cn.Kwargs.Keys) mapped.Kwargs.Set(k, Substitute(cn.Kwargs.Get(k), resolving));
                }
                CopyLetMarks(cn, mapped);
                if (resolving.Count > 0 || cn.HeldByLet) mapped.HeldByLet = true;
                return ResolveCall(mapped);
            }
            return node;
        }

        private static void SetVarRef(Node n, string name)
        {
            switch (n)
            {
                case NumberNode x: x.VarRef = name; break;
                case StringNode x: x.VarRef = name; break;
                case IdentNode x: x.VarRef = name; break;
                case MemberNode x: x.VarRef = name; break;
                case OscillatorNode x: x.VarRef = name; break;
                case MidiNode x: x.VarRef = name; break;
                case AudioNode x: x.VarRef = name; break;
            }
        }

        // variable substitution & partial application (reference/02 §2.8).
        private Node ResolveCall(CallNode call)
        {
            if (_symbols.TryGetValue(call.Name, out Node val))
            {
                if (val is IdentNode vi)
                {
                    var renamed = new CallNode
                    {
                        Name = vi.Name,
                        Args = call.Args,
                        Kwargs = call.Kwargs,
                        Namespace = call.Namespace,
                        HeldByLet = call.HeldByLet,
                        PositionalsByIndex = call.PositionalsByIndex,
                        ColorSplatLimit = call.ColorSplatLimit,
                        LocLine = call.LocLine,
                        LocCol = call.LocCol,
                        LocColumn = call.LocColumn
                    };
                    CopyLetMarks(call, renamed);
                    return renamed;
                }
                if (val is CallNode vc)
                {
                    var mergedArgs = new List<Node>(vc.Args ?? new List<Node>());
                    if (call.Args != null) mergedArgs.AddRange(call.Args); // APPEND (H5)
                    OrderedKwargs mergedKw = null;
                    if (vc.Kwargs != null)
                    {
                        mergedKw = new OrderedKwargs();
                        foreach (string k in vc.Kwargs.Keys) mergedKw.Set(k, vc.Kwargs.Get(k));
                    }
                    if (call.Kwargs != null)
                    {
                        if (mergedKw == null) mergedKw = new OrderedKwargs();
                        foreach (string k in call.Kwargs.Keys) mergedKw.Set(k, call.Kwargs.Get(k)); // call-site wins
                    }
                    var merged = new CallNode
                    {
                        Name = vc.Name,
                        Args = mergedArgs,
                        Kwargs = mergedKw,
                        HeldByLet = true,
                        LocLine = call.LocLine ?? vc.LocLine,
                        LocCol = call.LocCol ?? vc.LocCol,
                        LocColumn = call.LocColumn ?? vc.LocColumn
                    };
                    if (mergedKw != null && mergedKw.Count > 0 && mergedArgs.Count > 0
                        && !IsWrittenMixed(vc) && !IsWrittenMixed(call))
                    {
                        bool hasBoundKeyword = false;
                        if (vc.Kwargs != null)
                            foreach (string k in vc.Kwargs.Keys)
                                if (k != "_skip" && k != "_id" && k != "_seed" && k != "_drawOp")
                                {
                                    hasBoundKeyword = true;
                                    break;
                                }
                        merged.PositionalsByIndex = true;
                        merged.ColorSplatLimit = hasBoundKeyword
                            ? (vc.PositionalsByIndex ? vc.ColorSplatLimit : (vc.Args?.Count ?? 0))
                            : mergedArgs.Count;
                    }
                    merged.Namespace = call.Namespace ?? vc.Namespace;
                    CopyLetMarks(vc, merged);
                    merged.LetCallOrigin = call.LetCallOrigin;
                    merged.LetCallName = call.Name;
                    return merged;
                }
            }
            return call;
        }

        // --- starter helpers (reference/02 §2.9) ----------------------------

        private static CallNode FirstChainCall(Node node)
        {
            if (node is CallNode c) return c;
            if (node is ChainNode ch && ch.Chain.Count > 0 && ch.Chain[0] is CallNode hc) return hc;
            return null;
        }

        private bool IsStarterChain(Node node)
        {
            if (!(node is ChainNode)) return false;
            (CallNode call, int index)? info = GetStarterInfo(node);
            return info.HasValue && info.Value.index == 0;
        }

        private (CallNode call, int index)? GetStarterInfo(Node node)
        {
            if (node is CallNode c)
            {
                string name = c.Name;
                if (c.Namespace != null && c.Namespace.Resolved != null) name = c.Namespace.Resolved + "." + c.Name;
                return _reg.IsStarterOp(name) ? ((CallNode, int)?)(c, 0) : null;
            }
            if (node is ChainNode ch)
            {
                for (int i = 0; i < ch.Chain.Count; i++)
                {
                    if (ch.Chain[i] is CallNode entry)
                    {
                        string name = entry.Name;
                        if (entry.Namespace != null && entry.Namespace.Resolved != null) name = entry.Namespace.Resolved + "." + entry.Name;
                        if (_reg.IsStarterOp(name)) return (entry, i);
                    }
                }
            }
            return null;
        }

        // --- statement compilation (reference/02 §4) ------------------------

        private Plan CompileStmt(Node stmt)
        {
            switch (stmt)
            {
                case IfStmtNode _:
                    // TODO(scope): if/elif/else -> Branch with evalCondition + compileBlock.
                    throw new NotImplementedException("if/elif/else branches are not implemented in the first-cut DSL frontend (reference/02 §4.1).");
                case BreakNode _:
                case ContinueNode _:
                case ReturnNode _:
                    // TODO(scope): loop control statements.
                    throw new NotImplementedException("break/continue/return are not implemented in the first-cut DSL frontend (reference/02 §4).");
                case ChainStatementNode cs:
                    return CompileChainStatement(cs);
                default:
                    return null;
            }
        }

        private Plan CompileChainStatement(ChainStatementNode stmt)
        {
            var chain = new List<Step>();
            foreach (Node chainCall in stmt.Chain) ReportReadsBeforeLet(chainCall);
            var chainNode = new ChainNode { Chain = stmt.Chain };
            bool hasWrite = stmt.Write != null || stmt.Write3d != null;

            if (!hasWrite && IsStarterChain(chainNode))
                PushDiag("S006", stmt.Chain.Count > 0 ? stmt.Chain[0] : stmt);
            if (!hasWrite)
            {
                PushDiag("S001", stmt.Chain.Count > 0 ? stmt.Chain[0] : stmt, "Chain must have explicit write() or write3d() target");
                return null;
            }
            // write3dTarget (reference/02 §4.2; validator.js lines 439-442). When a chain
            // TERMINATES with write3d(vol, geo), the statement-level write3d target is recorded
            // for the plan. The terminal Write3DNode ALSO remains in stmt.Chain and is flattened
            // by ProcessChain into a chainable `_write3d` step (which emits the vol/geo blits);
            // plan.write stays null so the expander's final-chain blit (§4.11) is skipped.
            SurfaceRef write3dTex3d = null, write3dGeo = null;
            if (stmt.Write3d != null)
            {
                write3dTex3d = new SurfaceRef { Kind = "vol", Name = SurfaceName(stmt.Write3d.Tex3d) };
                write3dGeo = new SurfaceRef { Kind = "geo", Name = SurfaceName(stmt.Write3d.Geo) };
            }

            string writeName = (stmt.Write is OutputRefNode orf) ? orf.Name
                : (stmt.Write is SurfaceRefNode srf ? srf.Name : null);

            int? finalIndex = ProcessChain(chain, stmt.Chain, null, false, writeName);

            WriteTarget writeSurf = null;
            if (stmt.Write is OutputRefNode oo) writeSurf = new WriteTarget { Kind = "output", Name = oo.Name };
            else if (stmt.Write is SurfaceRefNode ss) writeSurf = new WriteTarget { Kind = "output", Name = ss.Name };

            return new Plan { Chain = chain, Write = writeSurf, Final = finalIndex, Write3dTex3d = write3dTex3d, Write3dGeo = write3dGeo };
        }

        // --- chain flattening (reference/02 §5) -----------------------------

        private int? ProcessChain(List<Step> chain, List<Node> calls, int? input,
                                  bool allowStarterless, string writeName)
        {
            int? current = input;
            foreach (Node original in calls)
            {
                // Built-in pipeline nodes (reference/02 §5.1).
                if (original is ReadNode rd)
                {
                    if (current != null)
                    {
                        PushDiag("S001", rd, "read() is a starter node and cannot be chained inline. Use standalone read() to start a new chain.");
                        continue;
                    }
                    SurfaceRef surface = ToSurface(rd.Surface);
                    if (surface == null) { PushDiag("S001", rd, "read() requires a valid surface reference"); continue; }
                    int rdIdx = _tempIndex++;
                    var rdArgs = new StepArgs();
                    rdArgs.Set("tex", ArgValue.OfSurface(surface));
                    if (rd.Skip) rdArgs.Set("_skip", ArgValue.Of(true));
                    if (rd.ElementId != null) RecordElementId(Substitute(rd.ElementId), rd, rdArgs);
                    var rdStep = new Step { Op = "_read", Args = rdArgs, From = null, Temp = rdIdx, Builtin = true, LeadingComments = original.LeadingComments };
                    chain.Add(rdStep);
                    current = rdIdx;
                    continue;
                }
                // read3d two-arg starter (reference/02 §5.1; validator.js lines 481-525).
                // Two-arg form `read3d(vol0, geo0)` is a STARTER node emitting a `_read3d`
                // builtin step with {tex3d,geo} surface args. Single-arg `read3d(vol0)` is a
                // param value (handled in ResolveVolumeArg), never reaches the chain here.
                if (original is Read3DNode r3 && r3.Geo != null)
                {
                    if (current != null)
                    {
                        PushDiag("S001", r3, "read3d() is a starter node and cannot be chained inline. Use standalone read3d() to start a new chain.");
                        continue;
                    }
                    SurfaceRef tex3d = Make3dRef(r3.Tex3d, "vol", NodeKind.VolRef);
                    SurfaceRef geo = Make3dRef(r3.Geo, "geo", NodeKind.GeoRef);
                    if (tex3d == null || geo == null)
                    {
                        PushDiag("S001", r3, "read3d() as starter requires tex3d and geo references");
                        continue;
                    }
                    int rd3Idx = _tempIndex++;
                    var rd3Args = new StepArgs();
                    rd3Args.Set("tex3d", ArgValue.OfSurface(tex3d));
                    rd3Args.Set("geo", ArgValue.OfSurface(geo));
                    if (r3.Skip) rd3Args.Set("_skip", ArgValue.Of(true));
                    if (r3.ElementId != null) RecordElementId(Substitute(r3.ElementId), r3, rd3Args);
                    var rd3Step = new Step { Op = "_read3d", Args = rd3Args, From = null, Temp = rd3Idx, Builtin = true, LeadingComments = original.LeadingComments };
                    chain.Add(rd3Step);
                    current = rd3Idx;
                    continue;
                }
                if (original is WriteNode wn)
                {
                    SurfaceRef surface = ToSurface(wn.Surface);
                    if (surface == null) { PushDiag("S001", wn, "write() requires a valid surface reference"); continue; }
                    if (current == null) { PushDiag("S005", wn, "write() requires an input - cannot be first in chain"); continue; }
                    int wrIdx = _tempIndex++;
                    var wrArgs = new StepArgs();
                    wrArgs.Set("tex", ArgValue.OfSurface(surface));
                    if (wn.ElementId != null) RecordElementId(Substitute(wn.ElementId), wn, wrArgs);
                    var wrStep = new Step { Op = "_write", Args = wrArgs, From = current, Temp = wrIdx, Builtin = true, LeadingComments = original.LeadingComments };
                    chain.Add(wrStep);
                    current = wrIdx;
                    continue;
                }
                // write3d chain node (reference/02 §5.1; validator.js lines 552-586). Emits a
                // chainable `_write3d` builtin step: blits the live 3D + geo lanes to the named
                // vol/geo surfaces while passing all lanes through.
                if (original is Write3DNode w3)
                {
                    SurfaceRef tex3d = Make3dRef(w3.Tex3d, "vol", NodeKind.VolRef);
                    SurfaceRef geo = Make3dRef(w3.Geo, "geo", NodeKind.GeoRef);
                    if (tex3d == null || geo == null)
                    {
                        PushDiag("S001", w3, "write3d() requires tex3d and geo references");
                        continue;
                    }
                    if (current == null)
                    {
                        PushDiag("S005", w3, "write3d() requires an input - cannot be first in chain");
                        continue;
                    }
                    int wr3Idx = _tempIndex++;
                    var wr3Args = new StepArgs();
                    wr3Args.Set("tex3d", ArgValue.OfSurface(tex3d));
                    wr3Args.Set("geo", ArgValue.OfSurface(geo));
                    if (w3.ElementId != null) RecordElementId(Substitute(w3.ElementId), w3, wr3Args);
                    var wr3Step = new Step { Op = "_write3d", Args = wr3Args, From = current, Temp = wr3Idx, Builtin = true, LeadingComments = original.LeadingComments };
                    chain.Add(wr3Step);
                    current = wr3Idx;
                    continue;
                }
                // Subchain / DSL LOOP bracket (reference/02 §5.1; validator.js
                // 'Subchain' branch lines 588-630). Emits _subchain_begin / _subchain_end
                // passthrough markers around the recursively-flattened body. tempIndex
                // parity: begin gets idx, body steps follow, end gets the next idx — the
                // SAME ordering as the reference (begin temp, recurse, end temp).
                if (original is SubchainNode sub)
                {
                    if (sub.SubchainArgumentDiagnostics != null && sub.SubchainArgumentDiagnostics.Count > 0)
                    {
                        foreach (var report in sub.SubchainArgumentDiagnostics)
                        {
                            var d = new Diagnostic
                            {
                                Code = report.Code,
                                Message = report.Message,
                                Severity = report.Severity,
                                Stage = report.Stage,
                                NodeId = sub.Id,
                                Location = report.Location,
                                Span = report.Span,
                                Line = report.Line,
                                Column = report.Column
                            };
                            _diagnostics.Add(d);
                        }
                    }

                    if (current == null)
                    {
                        PushDiag("S005", original, "subchain() requires an input - cannot be first in chain");
                        continue;
                    }
                    int iters = sub.Iterations ?? 1;

                    int beginIdx = _tempIndex++;
                    var beginArgs = new StepArgs();
                    if (sub.Name != null) beginArgs.Set("name", ArgValue.OfString(sub.Name));
                    if (sub.Id != null) beginArgs.Set("id", ArgValue.OfString(sub.Id));
                    // DSL LOOPS: iterations metadata lives ONLY on the begin marker; the
                    // expander reads it to tag the bracketed passes with a loop group.
                    if (iters > 1) beginArgs.Set("iterations", ArgValue.Of((double)iters));
                    var beginStep = new Step
                    {
                        Op = "_subchain_begin", Args = beginArgs, From = current,
                        Temp = beginIdx, Builtin = true, LeadingComments = original.LeadingComments
                    };
                    chain.Add(beginStep);
                    current = beginIdx;

                    // Recurse into the body, reusing all arg-resolution / validation logic.
                    current = ProcessChain(chain, sub.Body, current, false, writeName);

                    int endIdx = _tempIndex++;
                    var endArgs = new StepArgs();
                    if (sub.Name != null) endArgs.Set("name", ArgValue.OfString(sub.Name));
                    if (sub.Id != null) endArgs.Set("id", ArgValue.OfString(sub.Id));
                    if (iters > 1) endArgs.Set("iterations", ArgValue.Of((double)iters));
                    var endStep = new Step
                    {
                        Op = "_subchain_end", Args = endArgs, From = current,
                        Temp = endIdx, Builtin = true
                    };
                    chain.Add(endStep);
                    current = endIdx;
                    continue;
                }

                // Effect call (reference/02 §5.2).
                Node resolvedNode = ResolveCall((CallNode)Clone(original));
                CallNode call = (CallNode)resolvedNode;

                List<string> searchOrder = call.Namespace != null && call.Namespace.SearchOrder != null
                    ? call.Namespace.SearchOrder : _searchOrder;
                string opName = null;
                OpSpec spec = null;
                var candidates = new List<string>();
                if (call.Namespace != null && call.Namespace.Resolved != null)
                    candidates.Add(call.Namespace.Resolved + "." + call.Name);
                foreach (string ns in searchOrder) candidates.Add(ns + "." + call.Name);
                foreach (string cand in candidates)
                {
                    OpSpec s = _reg.GetOp(cand);
                    if (s != null) { opName = cand; spec = s; break; }
                }
                if (spec == null) { PushDiag("S001", original, "Unknown effect: '" + call.Name + "'"); continue; }

                string aliasWarning = _reg.CheckEffectAlias(opName);
                if (aliasWarning != null) PushDiag("S008", original, aliasWarning);

                if (opName == "prev")
                {
                    int idxp = _tempIndex++;
                    var argsp = new StepArgs();
                    argsp.Set("tex", ArgValue.OfSurface(new SurfaceRef { Kind = "output", Name = writeName }));
                    var stepp = new Step { Op = opName, Args = argsp, From = current, Temp = idxp, LeadingComments = original.LeadingComments };
                    chain.Add(stepp);
                    current = idxp;
                    continue;
                }

                // Element identity for seeded draws (validator.js occurrenceOf /
                // nextOccurrence / keyNameFor / letKeyName): an element written in a
                // let draws under the let's key with the name the let gave it; an
                // element passed as a surface value draws under that value's key.
                string keyOp = SeededDraw.DrawKeyEffectName(opName);
                Node elementIdNode = call.Kwargs != null && call.Kwargs.Has("_id") ? call.Kwargs.Get("_id") : null;
                bool heldByLet = (original is CallNode origCall && origCall.HeldByLet)
                    || call.HeldByLet || call.LetKey != null || call.LetCounted;
                string occurrence = heldByLet
                    ? (call.LetOccurrence ?? OccurrenceOf(call, opName))
                    : NextOccurrence(OccurrenceOf(call, opName));
                string keyName = !heldByLet
                    ? KeyNameFor(occurrence, elementIdNode, original)
                    : call.LetKey != null ? LetKeyName(call, elementIdNode) : occurrence;

                double? elementSeed = null;
                if (call.Kwargs != null && call.Kwargs.TryGet("_seed", out Node ownSeed))
                {
                    if (ContainsSeedRandom(ownSeed))
                        PushDiag("S013", original, "A random call cannot set _seed: it must be a literal");
                    else if (ownSeed is NumberNode literal && literal.Value >= 0 && literal.Value <= uint.MaxValue
                             && literal.Value == Math.Truncate(literal.Value))
                    {
                        elementSeed = literal.Value;
                    }
                    else
                        PushDiag("S012", ownSeed?.LocLine != null ? ownSeed : original,
                            "_seed must be a whole number from 0 to 4294967295");
                }

                bool restartsKeys = elementSeed.HasValue;
                string elementKey = restartsKeys
                    ? keyOp
                    : call.LetKey != null
                        ? JoinKey(call.LetScope, call.LetKey, keyOp + "@" + keyName)
                        : _valueKeys.Count > 0
                            ? JoinKey(_valueKeys[_valueKeys.Count - 1], "e:" + keyOp)
                            : keyOp + "@" + keyName;
                // The element's key without restarting at `_seed:`, for a surface
                // value written where a let is called (validator.js elementKeyHere).
                string elementKeyHere = call.LetKey == null
                    ? elementKey
                    : JoinKey(call.LetKey, keyOp + "@" + keyName);

                bool isStarter = _reg.IsStarterOp(opName);
                bool starterlessRoot = current == null;
                bool allowPassthroughRoot = allowStarterless && SurfacePassthroughCalls.Contains(opName);
                if (starterlessRoot && !isStarter && !allowPassthroughRoot) { PushDiag("S005", original); continue; }
                bool starterHasInput = isStarter && current != null;
                if (starterHasInput && _isLegacy1x) PushDiag("S005", original);
                int? fromInput = (starterHasInput && _isLegacy1x) ? null : current;
                List<string> authoredInputs = (starterHasInput && !_isLegacy1x) ? new List<string>() : null;

                // Hook check (reference/02 §5.6) — staged. If a hook would be registered
                // for this bare name, we must port it; we currently have no hook registry,
                // so this is a no-op (no hooks in Tier-1). Agent effects are out of scope.

                var args = new StepArgs();
                // writeName is captured by the JS processChain closure, so nested
                // surface-arg subchains (mixer inputs) still see the ENCLOSING
                // statement's write target — critical for `prev` inside a mixer input
                // (reference/02 §5.3 / §6.1). Thread it through explicitly.
                ResolveArgs(chain, spec, call, opName, original, args, writeName, authoredInputs,
                    elementKey, elementKeyHere, elementSeed);

                int idx = _tempIndex++;
                var step = new Step
                {
                    Op = opName,
                    Args = args,
                    From = fromInput,
                    Temp = idx,
                    LeadingComments = original.LeadingComments
                };
                if (starterHasInput && !_isLegacy1x)
                {
                    step.InlineStarter = true;
                    if (authoredInputs != null && authoredInputs.Count > 0)
                        step.AuthoredInputs = authoredInputs;
                }
                if (call.Kwargs != null)
                {
                    HashSet<string> explicitSurfs = null;
                    if (call.Kwargs.Has("heightTex")) { explicitSurfs = explicitSurfs ?? new HashSet<string>(); explicitSurfs.Add("heightTex"); }
                    if (call.Kwargs.Has("diffuseTex")) { explicitSurfs = explicitSurfs ?? new HashSet<string>(); explicitSurfs.Add("diffuseTex"); }
                    if (explicitSurfs != null) step.ExplicitSurfaceArgs = explicitSurfs;
                }
                chain.Add(step);
                current = idx;
            }
            return current;
        }

        private static bool ContainsSeedRandom(Node node)
        {
            if (Parser.IsRandomCall(node)) return true;
            if (!(node is ArrayLiteralNode || node is OscillatorNode || node is MidiNode || node is AudioNode ||
                  node is CallNode c && (c.Name == "vec2" || c.Name == "vec3" || c.Name == "vec4"))) return false;
            foreach (var child in ChildNodes(node))
                if (ContainsSeedRandom(child)) return true;
            return false;
        }

        // --- argument resolution (reference/02 §6) --------------------------

        private void ResolveArgs(List<Step> chain, OpSpec spec, CallNode call, string opName, Node original, StepArgs args, string writeName, List<string> authoredInputs = null,
            string elementKey = null, string elementKeyHere = null, double? elementSeed = null)
        {
            // A let may be called at several nested sites with different overrides.
            // Only re-entering the same stored call on the active path is a cycle.
            if (call.LetCallOrigin is int origin && !_activeLetCalls.Add(origin))
            {
                PushDiag("S001", original, "Recursive let expansion in " + call.Name + "()");
                return;
            }
            OrderedKwargs kw = call.Kwargs;
            var seen = new HashSet<string>();
            List<ParamDef> specArgs = spec.Args;
            string savedElementKey = _currentElementKey;
            string savedElementKeyHere = _currentElementKeyHere;
            double? savedSeed = _scopeSeed;
            _currentElementKey = elementKey;
            _currentElementKeyHere = elementKeyHere ?? elementKey;
            _scopeSeed = elementSeed ?? savedSeed;
            try
            {

            // Resolve deprecated param aliases in-place with new-name-wins (canvas.js parity).
            if (kw != null && spec.ParamAliases.Count > 0)
            {
                foreach (var alias in spec.ParamAliases)
                {
                    string oldName = alias.Key;
                    if (!kw.Has(oldName)) continue;
                    string newName = alias.Value;
                    // If the new name is NOT already present, migrate the value.
                    if (!kw.Has(newName)) kw.Set(newName, kw.Get(oldName));
                    // Always remove the old key.
                    kw.Remove(oldName);
                    // Always produce a warning.
                    PushDiag("S007", call, $"param '{oldName}' is deprecated, use '{newName}' instead. Aliases will be removed on 2028-06-01.");
                }
            }

            MarkChoices(call);
            int consumed;
            List<BoundArg> bindings = BindArguments(call, specArgs, kw, out consumed);
            for (int i = 0; i < bindings.Count; i++)
            {
                BoundArg binding = bindings[i];
                ParamDef def = binding.Def;
                string argKey = def.Name;
                if (binding.HasSplat)
                {
                    args.Set(argKey, ArgValue.Of(binding.Splat));
                    continue;
                }
                Node rawNode = binding.RawNode;
                if (authoredInputs != null && rawNode != null &&
                    (def.Type == "surface" || def.Type == "volume" || def.Type == "geometry"))
                {
                    authoredInputs.Add(def.Name);
                }
                Node node = Substitute(rawNode);
                if (kw != null && kw.Has(def.Name)) seen.Add(def.Name);

                // ArrayLiteral (reference/02 §6 array-literal branch).
                if (node is ArrayLiteralNode al)
                {
                    var value = new List<double>();
                    foreach (Node el in al.Elements)
                    {
                        if (el is NumberNode en) value.Add(en.Value);
                        else { PushDiag("S002", el, "Array element must be a number for '" + def.Name + "' in " + call.Name + "()"); value.Add(0); }
                    }
                    args.Set(argKey, ArgValue.OfArray(value));
                    continue;
                }

                // vec3/vec4 constructors on a color parameter (EffectRegistry
                // rewrites vec4 globals to `color`). Color constructors preserve
                // the supplied components independently of the parameter's
                // default length (validator.js). Any other form, including kwargs
                // or wrong component count, takes ResolveColorArg below.
                if (node is CallNode vecCall
                    && (vecCall.Kwargs == null || vecCall.Kwargs.Count == 0)
                    && def.Type == "color"
                    && ((vecCall.Name == "vec3" && vecCall.Args.Count == 3)
                        || (vecCall.Name == "vec4" && vecCall.Args.Count == 4)))
                {
                    bool hasNonFinite = false;
                    var components = new List<double>();
                    foreach (Node arg in vecCall.Args)
                    {
                        if (arg is NumberNode num)
                        {
                            if (double.IsNaN(num.Value) || double.IsInfinity(num.Value))
                            {
                                PushDiag("S002", arg, "Argument out of range for '" + def.Name + "' in " + call.Name + "() (got " + FormatNonFinite(num.Value) + ", requires a finite number)");
                                hasNonFinite = true;
                                components.Add(0);
                            }
                            else
                            {
                                components.Add(num.Value);
                            }
                        }
                        else
                        {
                            PushDiag("S002", arg, "Argument out of range for '" + def.Name + "' in " + call.Name + "()");
                            components.Add(0);
                        }
                    }
                    args.Set(argKey, hasNonFinite ? DefaultArg(def) : ArgValue.OfArray(components));
                    continue;
                }

                switch (def.Type)
                {
                    case "surface": ResolveSurfaceArg(chain, def, node, call, opName, args, argKey, writeName); break;
                    case "color": ResolveColorArg(def, node, call, args, argKey); break;
                    case "vec2": ResolveVec2Arg(def, node, call, args, argKey); break;
                    case "vec3": ResolveVecArg(def, node, call, args, argKey, 3); break;
                    case "vec4": ResolveVecArg(def, node, call, args, argKey, 4); break;
                    case "boolean": ResolveBooleanArg(def, node, call, args, argKey); break;
                    case "member": ResolveMemberArg(def, node, call, args, argKey); break;
                    case "volume": ResolveVolumeArg(def, node, call, args, argKey, "vol", "vol"); break;
                    case "geometry": ResolveVolumeArg(def, node, call, args, argKey, "geo", "geo"); break;
                    case "string": ResolveStringArg(def, node, opName, original, call, args, argKey); break;
                    default: ResolveNumericArg(def, node, call, args, argKey); break;
                }
            }

            if (kw != null && kw.Has("_seed"))
            {
                if (elementSeed.HasValue) args.Set("_seed", ArgValue.Of(elementSeed.Value));
                seen.Add("_seed");
            }

            // Effect seeds the program did not set inherit a draw from the current scope.
            if (_scopeSeed.HasValue && elementKey != null)
            {
                for (int i = 0; i < bindings.Count; i++)
                {
                    BoundArg binding = bindings[i];
                    ParamDef def = binding.Def;
                    if (def.Name != "seed" && !def.InheritsSeed) continue;
                    if (!def.HasMin || !def.HasMax) continue;
                    if (double.IsNaN(def.Min) || double.IsInfinity(def.Min) ||
                        double.IsNaN(def.Max) || double.IsInfinity(def.Max)) continue;
                    if (binding.RawNode != null || binding.HasSplat) continue; // an authored value wins
                    string key = JoinKey(elementKey, SeededDraw.DrawKeyParamName(opName, def.Name), "inherit");
                    uint draw = SeededDraw.DrawU32((uint)_scopeSeed.Value, key);
                    args.Set(def.Name, ArgValue.Of(SeededDraw.RandIntFrom(draw, def.Min, def.Max)));
                }
            }

            // _id meta-arg (2.x element identity)
            if (kw != null && kw.Has("_id"))
            {
                RecordElementId(Substitute(kw.Get("_id")), call, args);
                seen.Add("_id");
            }
            // _skip meta-arg (reference/02 §6.14).
            if (kw != null && kw.Has("_skip"))
            {
                Node skipNode = kw.Get("_skip");
                args.Set("_skip", ArgValue.Of(skipNode is BooleanNode sb && sb.Value));
                seen.Add("_skip");
            }
            // unknown-kwarg sweep (reference/02 §6.14).
            if (kw != null)
                foreach (string key in kw.Keys)
                    if (!seen.Contains(key))
                        PushDiag("S001", kw.Get(key), "Unknown argument '" + key + "' for " + call.Name + "()");

            // Excess positional arguments bind to no parameter (validator.js S009).
            if (consumed < call.Args.Count)
            {
                Node extra = call.Args[consumed] ?? original;
                PushDiag("S009", extra, "Too many positional arguments for " + call.Name + "(): '" + call.Name + "' takes " + specArgs.Count);
            }
            }
            finally
            {
                if (call.LetCallOrigin.HasValue) _activeLetCalls.Remove(call.LetCallOrigin.Value);
                _scopeSeed = savedSeed;
                _currentElementKey = savedElementKey;
                _currentElementKeyHere = savedElementKeyHere;
            }
        }

        // 6.1 surface
        private void ResolveSurfaceArg(List<Step> chain, ParamDef def, Node node, CallNode call, string opName, StepArgs args, string argKey, string writeName)
        {
            if (node is ReadNode || node is Read3DNode) RejectValueId(node);
            if (node is StringNode)
            {
                PushDiag("S001", node, "String literal not allowed for surface parameter '" + def.Name + "'");
                SurfaceRef d = def.Default != null && def.Default.Kind == JsonKind.String
                    ? ToSurface(new IdentNode { Name = def.Default.AsString }) : null;
                args.Set(argKey, d != null ? ArgValue.OfSurface(d) : null);
                return;
            }
            SurfaceRef surf = null;
            bool invalidStarterChain = false;
            (CallNode call, int index)? starter = node != null ? GetStarterInfo(node) : null;

            if (node is ReadNode rn && rn.Surface != null) surf = ToSurface(rn.Surface);
            SurfaceRef inline = surf ?? CallToSurface(node);
            if (inline != null) surf = inline;
            else if (node is ChainNode chn)
            {
                string baseKey = WrittenInLet(node) ? _currentElementKey : _currentElementKeyHere;
                _valueKeys.Add(JoinKey(baseKey, SeededDraw.DrawKeyParamName(opName, def.Name)));
                try
                {
                    int? idx = ProcessChain(chain, chn.Chain, null, true, writeName);
                    if (idx.HasValue) surf = new SurfaceRef { Kind = "temp", Index = idx.Value, HasIndex = true };
                }
                finally { _valueKeys.RemoveAt(_valueKeys.Count - 1); }
            }
            else if (node is CallNode cnode)
            {
                string baseKey = WrittenInLet(node) ? _currentElementKey : _currentElementKeyHere;
                _valueKeys.Add(JoinKey(baseKey, SeededDraw.DrawKeyParamName(opName, def.Name)));
                try
                {
                    int? idx = ProcessChain(chain, new List<Node> { cnode }, null, true, writeName);
                    if (idx.HasValue) surf = new SurfaceRef { Kind = "temp", Index = idx.Value, HasIndex = true };
                }
                finally { _valueKeys.RemoveAt(_valueKeys.Count - 1); }
            }
            else if (starter.HasValue) { PushDiag("S005", starter.Value.call); invalidStarterChain = true; }
            else surf = ToSurface(node);

            if (surf == null)
            {
                if (invalidStarterChain) { args.Set(argKey, null); return; }
                bool hasDefault = def.Default != null && def.Default.Kind == JsonKind.String;
                if (!hasDefault)
                {
                    if (node == null) PushDiag("S001", call, "Missing required surface argument '" + def.Name + "' for " + call.Name + "()");
                    else if (node is IdentNode iv && !_symbols.ContainsKey(iv.Name)) PushDiag("S003", node, "Undefined variable '" + iv.Name + "' for '" + def.Name + "' in " + call.Name + "()");
                    else PushDiag("S001", node, "Invalid surface reference for '" + def.Name + "' in " + call.Name + "()");
                }
                else
                {
                    surf = ToSurface(new IdentNode { Name = def.Default.AsString })
                        ?? new SurfaceRef { Kind = "pipeline", Name = def.Default.AsString };
                }
            }
            args.Set(argKey, surf != null ? ArgValue.OfSurface(surf) : null);
        }

        // 6.2 color (hex strings kept as-is; literal default arrays preserved)
        private void ResolveColorArg(ParamDef def, Node node, CallNode call, StepArgs args, string argKey)
        {
            if (node is StringNode)
            {
                PushDiag("S001", node, "String literal not allowed for color parameter '" + def.Name + "'");
                args.Set(argKey, DefaultArg(def));
                return;
            }
            if (node is ColorNode cn)
            {
                args.Set(argKey, ArgValue.OfArray(new List<double>(cn.Value)));
                return;
            }
            if (node != null && !(node is IdentNode))
                PushDiag("S002", node, "Argument out of range for '" + def.Name + "' in " + call.Name + "()");
            args.Set(argKey, DefaultArg(def));
        }

        private static string FormatNonFinite(double value)
        {
            if (double.IsNaN(value)) return "NaN";
            return double.IsPositiveInfinity(value) ? "Infinity" : "-Infinity";
        }

        // 6.2b vec2 (validator.js def.type === 'vec2')
        private void ResolveVec2Arg(ParamDef def, Node node, CallNode call, StepArgs args, string argKey)
        {
            if (node is StringNode)
            {
                PushDiag("S001", node, "String literal not allowed for vec2 parameter '" + def.Name + "'");
                args.Set(argKey, DefaultArg(def, new double[] { 0, 0 }));
                return;
            }
            if (node is CallNode vc && vc.Name == "vec2"
                && (vc.Kwargs == null || vc.Kwargs.Count == 0)
                && vc.Args.Count == 2)
            {
                bool hasNonFinite = false;
                var value = new List<double>();
                foreach (Node a in vc.Args)
                {
                    if (a is NumberNode an)
                    {
                        if (double.IsNaN(an.Value) || double.IsInfinity(an.Value))
                        {
                            PushDiag("S002", a, "Argument out of range for '" + def.Name + "' in " + call.Name + "() (got " + FormatNonFinite(an.Value) + ", requires a finite number)");
                            hasNonFinite = true;
                            value.Add(0);
                        }
                        else value.Add(an.Value);
                    }
                    else
                    {
                        PushDiag("S002", a, "Argument out of range for '" + def.Name + "' in " + call.Name + "()");
                        value.Add(0);
                    }
                }
                args.Set(argKey, hasNonFinite ? DefaultArg(def, new double[] { 0, 0 }) : ArgValue.OfArray(value));
                return;
            }
            if (node is IdentNode idn && !StateValues.Contains(idn.Name))
                PushDiag("S003", node);
            else if (node != null)
                PushDiag("S002", node, "Argument out of range for '" + def.Name + "' in " + call.Name + "()");
            args.Set(argKey, DefaultArg(def, new double[] { 0, 0 }));
        }

        // 6.3 / 6.4 vec3 / vec4
        private void ResolveVecArg(ParamDef def, Node node, CallNode call, StepArgs args, string argKey, int n)
        {
            string vecName = n == 3 ? "vec3" : "vec4";
            double[] fallback = n == 3 ? new double[] { 0, 0, 0 } : new double[] { 0, 0, 0, 1 };
            if (node is StringNode)
            {
                PushDiag("S001", node, "String literal not allowed for " + vecName + " parameter '" + def.Name + "'");
                args.Set(argKey, DefaultArg(def, fallback));
                return;
            }
            if (node is CallNode vc && vc.Name == vecName && vc.Args.Count == n)
            {
                bool hasNonFinite = false;
                var value = new List<double>();
                foreach (Node a in vc.Args)
                {
                    if (a is NumberNode an)
                    {
                        if (double.IsNaN(an.Value) || double.IsInfinity(an.Value))
                        {
                            PushDiag("S002", a, "Argument out of range for '" + def.Name + "' in " + call.Name + "() (got " + FormatNonFinite(an.Value) + ", requires a finite number)");
                            hasNonFinite = true;
                            value.Add(0);
                        }
                        else value.Add(an.Value);
                    }
                    else
                    {
                        PushDiag("S002", a, "Argument out of range for '" + def.Name + "' in " + call.Name + "()");
                        value.Add(0);
                    }
                }
                args.Set(argKey, hasNonFinite ? DefaultArg(def, fallback) : ArgValue.OfArray(value));
                return;
            }
            if (node is ColorNode cn)
            {
                var v = new List<double>();
                for (int k = 0; k < n; k++) v.Add(cn.Value[k]);
                args.Set(argKey, ArgValue.OfArray(v));
                return;
            }
            if (node != null && !(node is IdentNode))
                PushDiag("S002", node, "Argument out of range for '" + def.Name + "' in " + call.Name + "()");
            args.Set(argKey, DefaultArg(def, fallback));
        }

        // 6.5 boolean (literal forms; Func / state-value staged)
        private void ResolveBooleanArg(ParamDef def, Node node, CallNode call, StepArgs args, string argKey)
        {
            if (node is StringNode)
            {
                PushDiag("S001", node, "String literal not allowed for boolean parameter '" + def.Name + "'");
                args.Set(argKey, ArgValue.Of(DefaultBool(def)));
                return;
            }
            if (node is BooleanNode bn) { args.Set(argKey, ArgValue.Of(bn.Value)); return; }
            if (node is NumberNode nn) { args.Set(argKey, ArgValue.Of(nn.Value != 0)); return; }
            if (node is FuncNode)
                throw new NotImplementedException("Func boolean params ((state)=>...) are not implemented in the first-cut DSL frontend (reference/02 §6.5; cannot eval JS in C#).");
            if (node is IdentNode idn && StateValues.Contains(idn.Name))
                throw new NotImplementedException("state-value boolean params are not implemented in the first-cut DSL frontend (reference/02 §6.5).");
            if (node is IdentNode i2 && !StateValues.Contains(i2.Name)) PushDiag("S003", node);
            else if (node != null && !(node is IdentNode)) PushDiag("S002", node, "Argument out of range for '" + def.Name + "' in " + call.Name + "()");
            args.Set(argKey, ArgValue.Of(DefaultBool(def)));
        }

        // 6.6 member (enum-typed) -> NUMBER; falls back to 0 (H14)
        private void ResolveMemberArg(ParamDef def, Node node, CallNode call, StepArgs args, string argKey)
        {
            if (node is StringNode)
            {
                PushDiag("S001", node, "String literal not allowed for member/enum parameter '" + def.Name + "'");
                args.Set(argKey, DefaultArg(def));
                return;
            }
            List<string> prefix = EnumPaths.NormalizeMemberPath(def.EnumPath ?? def.Enum);
            List<string> path = null;
            if (node is MemberNode mn) path = EnumPaths.NormalizeMemberPath(mn.Path);
            else if (node is NumberNode nn) { args.Set(argKey, ArgValue.Of(nn.Value)); return; }
            else if (node is BooleanNode bn) { args.Set(argKey, ArgValue.Of(bn.Value ? 1 : 0)); return; }
            else if (node is IdentNode iv && StateValues.Contains(iv.Name) && !IsOwnChoice(def, iv.Name))
                throw new NotImplementedException("state-value member params are not implemented in the first-cut DSL frontend (reference/02 §6.6).");
            else if (node is IdentNode id2)
            {
                double? ownChoice = ResolveParameterChoiceNumber(def, id2.Name);
                if (ownChoice.HasValue)
                {
                    args.Set(argKey, ArgValue.Of(ownChoice.Value));
                    return;
                }
                path = new List<string> { id2.Name };
            }

            if (path == null) path = EnumPaths.NormalizeMemberPath(DefaultString(def));

            double? resolved = path != null ? (ResolveEnumRegistryNumber(path) ?? ResolveEnumNumber(path)) : null;
            if (!resolved.HasValue)
            {
                path = EnumPaths.ApplyEnumPrefix(path ?? new List<string>(), prefix);
                if (prefix != null && path != null && !EnumPaths.PathStartsWith(path, prefix))
                {
                    PushDiag("S001", node ?? call, "Invalid enum value for '" + def.Name + "': expected path starting with '" + string.Join(".", prefix) + "'");
                    path = new List<string>(prefix);
                }
                resolved = path != null ? (ResolveEnumRegistryNumber(path) ?? ResolveEnumNumber(path)) : null;
            }
            if (!resolved.HasValue)
            {
                List<string> fb = EnumPaths.NormalizeMemberPath(DefaultString(def));
                double? fbv = fb != null ? (ResolveEnumRegistryNumber(fb) ?? ResolveEnumNumber(fb)) : null;
                resolved = fbv.HasValue ? fbv.Value : 0;
            }
            args.Set(argKey, ArgValue.Of(resolved.Value));
        }

        // 6.7 / 6.8 volume / geometry
        private void ResolveVolumeArg(ParamDef def, Node node, CallNode call, StepArgs args, string argKey, string kind, string pat)
        {
            if (node is StringNode)
            {
                PushDiag("S001", node, "String literal not allowed for " + kind + " parameter '" + def.Name + "'");
                args.Set(argKey, def.Default != null && def.Default.Kind == JsonKind.String
                    ? ArgValue.OfSurface(new SurfaceRef { Kind = kind, Name = def.Default.AsString }) : null);
                return;
            }
            SurfaceRef value = null;
            if (node is ReadNode || node is Read3DNode) RejectValueId(node);
            NodeKind refKind = kind == "vol" ? NodeKind.VolRef : NodeKind.GeoRef;
            if (node is Read3DNode r3 && r3.Tex3d != null && r3.Geo == null)
            {
                string nm = SurfaceName(r3.Tex3d);
                if (nm != null && MatchesPattern(nm, pat)) value = new SurfaceRef { Kind = kind, Name = nm };
                else { PushDiag("S001", node, "Invalid " + kind + " reference in read3d() for '" + def.Name + "'"); value = DefaultSurface(def, kind); }
            }
            else if (node is SurfaceRefNode sr && sr.Kind == refKind) value = new SurfaceRef { Kind = kind, Name = sr.Name };
            else if (node is IdentNode id)
            {
                if (id.Name == "none") value = new SurfaceRef { Kind = kind, Name = "none" };
                else if (MatchesPattern(id.Name, pat)) value = new SurfaceRef { Kind = kind, Name = id.Name };
                else { PushDiag("S001", node, "Invalid " + kind + " reference '" + id.Name + "' for '" + def.Name + "'"); value = DefaultSurface(def, kind); }
            }
            else if (node == null && def.Default != null && def.Default.Kind == JsonKind.String)
                value = new SurfaceRef { Kind = kind, Name = def.Default.AsString };
            args.Set(argKey, value != null ? ArgValue.OfSurface(value) : null);
        }

        // 6.9 string (STRICT allowlist)
        private void ResolveStringArg(ParamDef def, Node node, string opName, Node original, CallNode call, StepArgs args, string argKey)
        {
            string funcName = opName.Contains(".") ? opName.Substring(opName.LastIndexOf('.') + 1) : opName;
            string allowlistKey = funcName + "." + def.Name;
            if (!AllowedStringParams.Contains(allowlistKey))
            {
                PushDiag("S001", node ?? original, "String parameter '" + def.Name + "' on effect '" + funcName + "' is NOT in the allowed string params list. String params are strictly controlled - use enums or choices instead.");
                args.Set(argKey, DefaultArg(def));
                return;
            }
            if (node is StringNode sn) { args.Set(argKey, ArgValue.OfString(sn.Value)); return; }
            bool hasChoices = def.StringChoices != null || def.Choices != null;
            if (hasChoices && (node is IdentNode || node is MemberNode))
            {
                string choiceName = null;
                string rawName;
                if (node is IdentNode idn)
                {
                    choiceName = idn.Name;
                    rawName = idn.Name;
                }
                else
                {
                    var mn = (MemberNode)node;
                    rawName = mn.Path != null ? string.Join(".", mn.Path) : "";
                    List<string> prefix = EnumPaths.NormalizeMemberPath(def.Enum ?? def.EnumPath);
                    if (prefix != null && mn.Path != null && mn.Path.Count == prefix.Count + 1 &&
                        EnumPaths.PathStartsWith(mn.Path, prefix))
                    {
                        string tail = mn.Path[mn.Path.Count - 1];
                        if (IsBareChoiceName(tail)) choiceName = tail;
                    }
                }

                if (choiceName != null && def.StringChoices != null &&
                    def.StringChoices.TryGetValue(choiceName, out string sv))
                {
                    args.Set(argKey, ArgValue.OfString(sv));
                }
                else
                {
                    string validNames = FormatStringChoiceNames(def.StringChoices);
                    string msg = !string.IsNullOrEmpty(validNames)
                        ? "Unknown value '" + rawName + "' for '" + def.Name + "'. Valid values: " + validNames
                        : "Invalid choice '" + rawName + "' for string parameter '" + def.Name + "'";
                    PushDiag("S001", node, msg);
                    args.Set(argKey, DefaultArg(def));
                }
                return;
            }
            if (node != null) { PushDiag("S001", node, "String parameter '" + def.Name + "' requires a quoted string literal, got " + node.Kind); args.Set(argKey, DefaultArg(def)); return; }
            args.Set(argKey, DefaultArg(def));
        }

        private static bool IsBareChoiceName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            char c0 = name[0];
            if (!((c0 >= 'a' && c0 <= 'z') || (c0 >= 'A' && c0 <= 'Z') || c0 == '_')) return false;
            for (int i = 1; i < name.Length; i++)
            {
                char c = name[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_'))
                    return false;
            }
            try
            {
                List<Token> toks = Lexer.Lex(name);
                return toks.Count > 0 && toks[0].Type == TokenType.IDENT && toks[0].Lexeme == name;
            }
            catch (DslSyntaxError)
            {
                return false;
            }
        }

        private static string FormatStringChoiceNames(OrderedMap<string, string> choices)
        {
            if (choices == null || choices.Count == 0) return null;
            var names = new List<string>(choices.Count);
            foreach (var kv in choices)
                if (kv.Value != null && IsBareChoiceName(kv.Key)) names.Add(kv.Key);
            return names.Count > 0 ? string.Join(", ", names) : null;
        }

        private ArgValue CoerceDiscreteIntArg(double raw, ParamDef def, Node node, CallNode call)
        {
            double? minV = def.HasMin ? (double?)def.Min : null;
            double? maxV = def.HasMax ? (double?)def.Max : null;
            var res = DiscreteInt.Coerce(raw, minV, maxV);
            if (!res.Ok)
            {
                string rawStr = double.IsNaN(raw) ? "NaN" : (double.IsPositiveInfinity(raw) ? "Infinity" : (double.IsNegativeInfinity(raw) ? "-Infinity" : raw.ToString(CultureInfo.InvariantCulture)));
                string detail = res.Reason == "non_finite"
                    ? "Integer parameter '" + def.Name + "' in " + call.Name + "() requires a finite number (got " + rawStr + ")"
                    : "Integer parameter '" + def.Name + "' in " + call.Name + "() must round to an exact integer within |value| < " + DiscreteInt.ExactIntLimit + " (got " + rawStr + ")";
                PushDiag("S016", node, detail);
                return DefaultArg(def);
            }
            if (res.Clamped)
            {
                PushDiag("S002", node, "Argument out of range for '" + def.Name + "' in " + call.Name + "() (got " +
                    res.Rounded.ToString(CultureInfo.InvariantCulture) + ", clamped to " +
                    res.Value.ToString(CultureInfo.InvariantCulture) + ")");
            }
            return ArgValue.Of(res.Value);
        }

        // 6.10 numeric (float/int/unknown). Automation descriptors are compiled
        // recursively into graph data; Func and state-value args remain staged.
        private void ResolveNumericArg(ParamDef def, Node node, CallNode call, StepArgs args, string argKey)
        {
            if (node is StringNode)
            {
                PushDiag("S001", node, "String literal not allowed for numeric parameter '" + def.Name + "' - strings are only valid for type: \"string\" parameters");
                args.Set(argKey, DefaultArg(def));
                return;
            }
            if (node is NumberNode || node is BooleanNode)
            {
                double value = node is BooleanNode b ? (b.Value ? 1 : 0) : ((NumberNode)node).Value;
                if (def.Type == "int")
                {
                    args.Set(argKey, CoerceDiscreteIntArg(value, def, node, call));
                    return;
                }
                double clamped = Clamp(value, def);
                if (clamped != value)
                    PushDiag("S002", node, "Argument out of range for '" + def.Name + "' in " + call.Name + "() (got " + value + ", clamped to " + clamped + ")");
                // _varRef wrapper (H16) preserved as a plain number in this first cut.
                args.Set(argKey, ArgValue.Of(clamped));
                return;
            }
            if (node is FuncNode)
                throw new NotImplementedException("Func numeric params ((state)=>...) are not implemented in the first-cut DSL frontend (reference/02 §6.10; cannot eval JS in C#).");
            if (node is OscillatorNode || node is MidiNode || node is AudioNode)
            {
                args.Set(argKey, ArgValue.OfWrapped(CompileAutomationDescriptor(node)));
                return;
            }
            if (node is MemberNode mn)
            {
                double? cur = ResolveEnumNumber(mn.Path);
                if (cur.HasValue)
                {
                    if (def.Type == "int")
                    {
                        args.Set(argKey, CoerceDiscreteIntArg(cur.Value, def, node, call));
                        return;
                    }
                    double v = Clamp(cur.Value, def);
                    if (v != cur.Value) PushDiag("S002", node, "Argument out of range for '" + def.Name + "' in " + call.Name + "() (got " + cur.Value + ", clamped to " + v + ")");
                    args.Set(argKey, ArgValue.Of(v));
                }
                else { PushDiag("S001", node, "Cannot resolve enum value for '" + def.Name + "': '" + string.Join(".", mn.Path) + "'"); args.Set(argKey, DefaultArg(def)); }
                return;
            }
            if (node is IdentNode idn && StateValues.Contains(idn.Name) && !IsOwnChoice(def, idn.Name))
                throw new NotImplementedException("state-value numeric params (time/frame/...) are not implemented in the first-cut DSL frontend (reference/02 §6.10).");
            if (node is IdentNode ie && (def.Enum != null || def.EnumPath != null || def.Choices != null))
            {
                double? resolved = ResolveParameterChoiceNumber(def, ie.Name);
                if (resolved.HasValue) args.Set(argKey, def.Type == "int" ? CoerceDiscreteIntArg(resolved.Value, def, node, call) : ArgValue.Of(Clamp(resolved.Value, def)));
                else { PushDiag("S003", node); args.Set(argKey, DefaultArg(def)); }
                return;
            }
            // else: defaultFrom or default
            if (node is IdentNode i2 && !StateValues.Contains(i2.Name)) PushDiag("S003", node);
            else if (node != null && !(node is IdentNode)) PushDiag("S002", node, "Argument out of range for '" + def.Name + "' in " + call.Name + "()");
            if (def.DefaultFrom != null && args.TryGet(def.DefaultFrom, out ArgValue refVal))
                args.Set(argKey, refVal);
            else
                args.Set(argKey, DefaultArg(def));
        }

        // 6.11-6.13 automation descriptors. Numeric descriptor fields may themselves
        // contain oscillator/MIDI/audio sources, up to eight nested field edges.
        private JsonValue CompileAutomationDescriptor(Node node, int depth = 0)
        {
            if (depth > MaxAutomationDepth)
            {
                PushDiag("S001", node,
                    "Automation nesting exceeds the maximum depth of " + MaxAutomationDepth);
                return JsonValue.Of(0.0);
            }

            if (node is OscillatorNode osc)
            {
                var map = new OrderedMap<string, JsonValue>();
                map.Add("type", JsonValue.Of("Oscillator"));
                map.Add("oscType", JsonValue.Of(ResolveAutomationEnum(
                    osc.OscType, "oscKind", 0, 0, 6, "osc", "type")));
                map.Add("min", ResolveAutomationNumber(
                    osc.Min, "osc", "min", 0, true, true, true, depth));
                map.Add("max", ResolveAutomationNumber(
                    osc.Max, "osc", "max", 1, true, true, true, depth));
                map.Add("speed", ResolveAutomationNumber(
                    osc.Speed, "osc", "speed", 1, true, true, false, depth));
                map.Add("offset", ResolveAutomationNumber(
                    osc.Offset, "osc", "offset", 0, true, true, false, depth));
                map.Add("seed", ResolveAutomationNumber(
                    osc.Seed, "osc", "seed", 1, true, true, false, depth));
                map.Add("_ast", NodeToJson(osc));
                if (!string.IsNullOrEmpty(osc.VarRef)) map.Add("_varRef", JsonValue.Of(osc.VarRef));
                return JsonValue.Of(map);
            }

            if (node is MidiNode midi)
            {
                double mode = ResolveAutomationEnum(midi.Mode, "midiMode", 4, 0, 10, "midi", "mode");
                bool hasZone = midi.Zone != null;
                double? zone = hasZone ? ResolveAutomationEnumNullable(midi.Zone, "midiZone", 0, 1, "midi", "zone") : null;
                bool validSelection = !hasZone || zone.HasValue;
                JsonValue members = null;
                if (midi.Members != null)
                {
                    members = ResolveAutomationNumber(midi.Members, "midi", "members", null, false, false, false, depth,
                        () => validSelection = false, false, true, 1, 15);
                    if (!hasZone) validSelection = false;
                }
                if (hasZone && midi.Channel != null) validSelection = false;
                bool validChannel = true;
                JsonValue channel = hasZone ? null : ResolveAutomationNumber(midi.Channel, "midi", "channel", 1,
                    false, false, false, depth, () => validChannel = false, false, true, 1, 16);
                bool validCc = true;
                JsonValue cc = null;
                if (midi.Cc != null || mode == 5 || mode == 6)
                    cc = ResolveAutomationNumber(midi.Cc, "midi", "cc", 1, false, false, false, depth,
                        () => validCc = false, false, true, 0, mode == 6 ? 31 : 127);
                JsonValue nrpn = null;
                if (midi.Nrpn != null || mode == 7)
                {
                    if (midi.Nrpn == null)
                    {
                        PushDiag("S002", midi, "midi() nrpn mode requires a parameter number");
                        validSelection = false;
                    }
                    nrpn = ResolveAutomationNumber(midi.Nrpn, "midi", "nrpn", null, false, false, false, depth,
                        () => validSelection = false, false, true, 0, 16382);
                }
                var map = new OrderedMap<string, JsonValue>();
                map.Add("type", JsonValue.Of("Midi"));
                if (channel != null) map.Add("channel", channel);
                map.Add("mode", JsonValue.Of(mode));
                if (cc != null) map.Add("cc", cc);
                if (nrpn != null) map.Add("nrpn", nrpn);
                if (zone.HasValue) map.Add("zone", JsonValue.Of(zone.Value));
                if (members != null) map.Add("members", members);
                if (!validSelection || !validChannel || !validCc) map.Add("_invalid", JsonValue.Of(true));
                map.Add("min", ResolveAutomationNumber(
                    midi.Min, "midi", "min", 0, true, true, true, depth));
                map.Add("max", ResolveAutomationNumber(
                    midi.Max, "midi", "max", 1, true, true, true, depth));
                map.Add("sensitivity", ResolveAutomationNumber(
                    midi.Sensitivity, "midi", "sensitivity", 1, true, true, false, depth));
                AddOptionalString(map, "name", ResolveAutomationString(midi.Name, "midi", "name"));
                AddOptionalString(map, "id", ResolveAutomationString(midi.Id, "midi", "id"));
                map.Add("_ast", NodeToJson(midi));
                if (!string.IsNullOrEmpty(midi.VarRef)) map.Add("_varRef", JsonValue.Of(midi.VarRef));
                return JsonValue.Of(map);
            }

            if (node is AudioNode audio)
            {
                double? band = ResolveAutomationEnumNullable(
                    audio.Band, "audioBand", 0, 4, "audio", "band");
                bool validMin = true;
                bool validMax = true;
                JsonValue min = ResolveAutomationNumber(
                    audio.Min, "audio", "min", 0, false, true, true, depth,
                    () => validMin = false, false);
                JsonValue max = ResolveAutomationNumber(
                    audio.Max, "audio", "max", 1, false, true, true, depth,
                    () => validMax = false, false);

                bool validChannel = true;
                double? channel = null;
                if (audio.Channel != null)
                {
                    if (audio.Channel is NumberNode channelNumber &&
                        channelNumber.Value == Math.Floor(channelNumber.Value) &&
                        channelNumber.Value >= 1 && channelNumber.Value <= 32)
                        channel = channelNumber.Value;
                    else
                    {
                        validChannel = false;
                        if (audio.Channel is StringNode)
                            PushDiag("S001", audio.Channel,
                                "String literal not allowed for audio() channel");
                        else
                            PushDiag("S002", audio.Channel,
                                "audio() channel must be a positive integer from 1 to 32 (got " +
                                AutomationNodeDisplay(audio.Channel) + ")");
                    }
                }

                string name = ResolveAutomationString(audio.Name, "audio", "name");
                string id = ResolveAutomationString(audio.Id, "audio", "id");
                bool validName = audio.Name == null || name != null;
                bool validId = audio.Id == null || id != null;

                var map = new OrderedMap<string, JsonValue>();
                map.Add("type", JsonValue.Of("Audio"));
                if (band.HasValue) map.Add("band", JsonValue.Of(band.Value));
                map.Add("min", min);
                map.Add("max", max);
                if (channel.HasValue) map.Add("channel", JsonValue.Of(channel.Value));
                AddOptionalString(map, "name", name);
                AddOptionalString(map, "id", id);
                map.Add("_invalid", JsonValue.Of(!band.HasValue || !validMin || !validMax ||
                    !validName || !validId || !validChannel));
                map.Add("_ast", NodeToJson(audio));
                if (!string.IsNullOrEmpty(audio.VarRef)) map.Add("_varRef", JsonValue.Of(audio.VarRef));
                return JsonValue.Of(map);
            }

            return JsonValue.Of(0.0);
        }

        private double ResolveAutomationEnum(Node node, string enumName, double fallback,
            int min, int max, string descriptorName, string fieldName)
        {
            double? resolved = ResolveAutomationEnumNullable(
                node, enumName, min, max, descriptorName, fieldName);
            return resolved ?? fallback;
        }

        private double? ResolveAutomationEnumNullable(Node node, string enumName,
            int min, int max, string descriptorName, string fieldName)
        {
            double? resolved = null;
            if (node is NumberNode number) resolved = number.Value;
            else if (node is MemberNode member)
            {
                if (member.Path != null && member.Path.Count == 2)
                {
                    if (member.Path[0] == enumName)
                        resolved = ResolveStdEnumNumber(enumName, member.Path[1]);
                    else if (ResolveStdEnumNumber(member.Path[0], member.Path[1]) is double stdVal &&
                        StdEnumHasValue(enumName, stdVal))
                        resolved = stdVal;
                }
                if (!resolved.HasValue) resolved = ResolveEnumNumber(member.Path);
            }
            else if (node is IdentNode ident)
                resolved = ResolveStdEnumNumber(enumName, ident.Name);

            if (resolved.HasValue && resolved.Value >= min && resolved.Value <= max &&
                resolved.Value == Math.Floor(resolved.Value))
                return resolved.Value;

            if (node is StringNode)
                PushDiag("S001", node,
                    "String literal not allowed for " + descriptorName + "() " + fieldName);
            else
                PushDiag("S002", node,
                    descriptorName == "audio" && fieldName == "band"
                        ? "audio() band must resolve to an integer from 0 to 4 (got " +
                            (resolved.HasValue ? resolved.Value.ToString() : "") + ")"
                        : descriptorName + "() " + fieldName +
                            " must resolve to a supported enum value");
            return null;
        }

        private JsonValue ResolveAutomationNumber(Node node, string descriptorName,
            string fieldName, double? fallback, bool allowBoolean, bool allowAutomation,
            bool clamp01, int depth, Action onInvalid = null, bool allowMember = true,
            bool integer = false, double? minimum = null, double? maximum = null)
        {
            if (node == null) return (fallback.HasValue ? JsonValue.Of(fallback.Value) : null);
            if (node is OscillatorNode || node is MidiNode || node is AudioNode)
            {
                if (allowAutomation)
                {
                    JsonValue compiled = CompileAutomationDescriptor(node, depth + 1);
                    JsonValue invalid = compiled.Get("_invalid");
                    if (invalid != null && invalid.Kind == JsonKind.Bool && invalid.AsBool)
                        onInvalid?.Invoke();
                    return compiled;
                }
                return RejectAutomationNumber(node, descriptorName, fieldName, fallback,
                    onInvalid, allowAutomation);
            }

            double? value = null;
            if (node is NumberNode number) value = number.Value;
            else if (allowBoolean && node is BooleanNode boolean) value = boolean.Value ? 1 : 0;
            else if (allowMember && node is MemberNode member) value = ResolveEnumNumber(member.Path);
            else
                return RejectAutomationNumber(node, descriptorName, fieldName, fallback,
                    onInvalid, allowAutomation);

            if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
            {
                onInvalid?.Invoke();
                PushDiag("S002", node, descriptorName + "() " + fieldName +
                    " must resolve to a finite number");
                return (fallback.HasValue ? JsonValue.Of(fallback.Value) : null);
            }
            string message = null;
            if (integer && value.Value != Math.Floor(value.Value))
                message = descriptorName + "() " + fieldName + " must be an integer";
            else if (minimum.HasValue && value.Value < minimum.Value)
                message = descriptorName + "() " + fieldName + " must be at least " + FormatAutomationNumber(minimum.Value) + " (got " + FormatAutomationNumber(value.Value) + ")";
            else if (maximum.HasValue && value.Value > maximum.Value)
                message = descriptorName + "() " + fieldName + " must be at most " + FormatAutomationNumber(maximum.Value) + " (got " + FormatAutomationNumber(value.Value) + ")";
            if (message != null)
            {
                onInvalid?.Invoke();
                PushDiag("S002", node, message);
                return fallback.HasValue ? JsonValue.Of(fallback.Value) : null;
            }
            return JsonValue.Of(clamp01 ? Clamp01(value.Value) : value.Value);
        }

        private JsonValue RejectAutomationNumber(Node node, string descriptorName,
            string fieldName, double? fallback, Action onInvalid, bool allowAutomation)
        {
            onInvalid?.Invoke();
            if (node is StringNode)
                PushDiag("S001", node,
                    "String literal not allowed for " + descriptorName + "() " + fieldName);
            else if (node is IdentNode ident)
                PushDiag("S003", node, "Undefined automation source '" + ident.Name +
                    "' for " + descriptorName + "() " + fieldName);
            else
                PushDiag("S002", node, descriptorName + "() " + fieldName +
                    " must be a number" + (allowAutomation ? " or automation source" : ""));
            return (fallback.HasValue ? JsonValue.Of(fallback.Value) : null);
        }

        private string ResolveAutomationString(Node node, string descriptorName,
            string fieldName)
        {
            if (node == null) return null;
            string allowlistKey = descriptorName + "." + fieldName;
            if (!AllowedStringParams.Contains(allowlistKey))
            {
                PushDiag("S001", node, "String parameter '" + allowlistKey +
                    "' is not allowlisted");
                return null;
            }
            if (!(node is StringNode text))
            {
                PushDiag("S001", node, descriptorName + "() " + fieldName +
                    " requires a quoted string");
                return null;
            }
            if (text.Value.Length == 0)
            {
                PushDiag("S001", node, descriptorName + "() " + fieldName +
                    " must not be empty");
                return null;
            }
            return DecodeJsonStringLiteralContent(text.Value);
        }

        private static string DecodeJsonStringLiteralContent(string raw)
        {
            try
            {
                JsonValue parsed = JsonValue.Parse("\"" + raw + "\"");
                return parsed.AsString;
            }
            catch (FormatException)
            {
                var decoded = new StringBuilder();
                for (int i = 0; i < raw.Length; i++)
                {
                    if (raw[i] != '\\' || i + 1 >= raw.Length)
                    {
                        decoded.Append(raw[i]);
                        continue;
                    }
                    char next = raw[++i];
                    switch (next)
                    {
                        case '\'': decoded.Append('\''); break;
                        case '"': decoded.Append('"'); break;
                        case '\\': decoded.Append('\\'); break;
                        case 'n': decoded.Append('\n'); break;
                        case 'r': decoded.Append('\r'); break;
                        case 't': decoded.Append('\t'); break;
                        case 'b': decoded.Append('\b'); break;
                        case 'f': decoded.Append('\f'); break;
                        case 'v': decoded.Append('\v'); break;
                        case '0': decoded.Append('\0'); break;
                        default: decoded.Append('\\').Append(next); break;
                    }
                }
                return decoded.ToString();
            }
        }

        private static void AddOptionalString(OrderedMap<string, JsonValue> map,
            string key, string value)
        {
            if (value != null) map.Add(key, JsonValue.Of(value));
        }

        private static string FormatAutomationNumber(double value)
        {
            if (value == 0) return "0";
            string text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();
            int exponentIndex = text.IndexOf('e');
            if (exponentIndex < 0) return text;
            int exponent = int.Parse(text.Substring(exponentIndex + 1), System.Globalization.CultureInfo.InvariantCulture);
            double magnitude = Math.Abs(value);
            if (magnitude >= 0.000001 && magnitude < 1e21)
            {
                string mantissa = text.Substring(0, exponentIndex), sign = "";
                if (mantissa.StartsWith("-")) { sign = "-"; mantissa = mantissa.Substring(1); }
                int point = mantissa.IndexOf('.');
                if (point < 0) point = mantissa.Length;
                string digits = mantissa.Replace(".", "");
                int position = point + exponent;
                if (position <= 0) return sign + "0." + new string('0', -position) + digits;
                if (position >= digits.Length) return sign + digits + new string('0', position - digits.Length);
                return sign + digits.Insert(position, ".");
            }
            return text.Substring(0, exponentIndex) + "e" + (exponent >= 0 ? "+" : "")
                + exponent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string AutomationNodeDisplay(Node node)
        {
            if (node is NumberNode number) return FormatAutomationNumber(number.Value);
            if (node is BooleanNode boolean) return boolean.Value ? "true" : "false";
            if (node is IdentNode ident) return ident.Name;
            return node != null ? node.Kind.ToString() : "undefined";
        }

        private static JsonValue NodeToJson(Node node)
        {
            if (node == null) return JsonValue.Null;
            var map = new OrderedMap<string, JsonValue>();
            if (node is NumberNode number)
            {
                map.Add("type", JsonValue.Of("Number"));
                map.Add("value", JsonValue.Of(number.Value));
                AddNodeMetadata(map, node, number.VarRef);
            }
            else if (node is BooleanNode boolean)
            {
                map.Add("type", JsonValue.Of("Boolean"));
                map.Add("value", JsonValue.Of(boolean.Value));
                AddNodeMetadata(map, node, null);
            }
            else if (node is StringNode text)
            {
                map.Add("type", JsonValue.Of("String"));
                map.Add("value", JsonValue.Of(text.Value));
                AddNodeMetadata(map, node, null);
            }
            else if (node is IdentNode ident)
            {
                map.Add("type", JsonValue.Of("Ident"));
                map.Add("name", JsonValue.Of(ident.Name));
                AddNodeMetadata(map, node, ident.VarRef);
            }
            else if (node is MemberNode member)
            {
                map.Add("type", JsonValue.Of("Member"));
                var path = new List<JsonValue>();
                foreach (string item in member.Path) path.Add(JsonValue.Of(item));
                map.Add("path", JsonValue.Of(path));
                AddNodeMetadata(map, node, member.VarRef);
            }
            else if (node is OscillatorNode osc)
            {
                map.Add("type", JsonValue.Of("Oscillator"));
                map.Add("oscType", NodeToJson(osc.OscType));
                map.Add("min", NodeToJson(osc.Min));
                map.Add("max", NodeToJson(osc.Max));
                map.Add("speed", NodeToJson(osc.Speed));
                map.Add("offset", NodeToJson(osc.Offset));
                map.Add("seed", NodeToJson(osc.Seed));
                AddNodeMetadata(map, node, osc.VarRef);
            }
            else if (node is MidiNode midi)
            {
                map.Add("type", JsonValue.Of("Midi"));
                if (midi.Channel != null) map.Add("channel", NodeToJson(midi.Channel));
                map.Add("mode", NodeToJson(midi.Mode));
                map.Add("min", NodeToJson(midi.Min));
                map.Add("max", NodeToJson(midi.Max));
                map.Add("sensitivity", NodeToJson(midi.Sensitivity));
                if (midi.Name != null) map.Add("name", NodeToJson(midi.Name));
                if (midi.Id != null) map.Add("id", NodeToJson(midi.Id));
                if (midi.Cc != null) map.Add("cc", NodeToJson(midi.Cc));
                if (midi.Nrpn != null) map.Add("nrpn", NodeToJson(midi.Nrpn));
                if (midi.Zone != null) map.Add("zone", NodeToJson(midi.Zone));
                if (midi.Members != null) map.Add("members", NodeToJson(midi.Members));

                AddNodeMetadata(map, node, midi.VarRef);
            }
            else if (node is AudioNode audio)
            {
                map.Add("type", JsonValue.Of("Audio"));
                map.Add("band", NodeToJson(audio.Band));
                map.Add("min", NodeToJson(audio.Min));
                map.Add("max", NodeToJson(audio.Max));
                if (audio.Channel != null) map.Add("channel", NodeToJson(audio.Channel));
                if (audio.Name != null) map.Add("name", NodeToJson(audio.Name));
                if (audio.Id != null) map.Add("id", NodeToJson(audio.Id));
                AddNodeMetadata(map, node, audio.VarRef);
            }
            return JsonValue.Of(map);
        }

        private static void AddNodeMetadata(OrderedMap<string, JsonValue> map,
            Node node, string varRef)
        {
            if (node.LocLine.HasValue)
            {
                var loc = new OrderedMap<string, JsonValue>();
                loc.Add("line", JsonValue.Of(node.LocLine.Value));
                loc.Add("col", JsonValue.Of((node.LocColumn ?? node.LocCol) ?? 0));
                map.Add("loc", JsonValue.Of(loc));
            }
            if (!string.IsNullOrEmpty(varRef)) map.Add("_varRef", JsonValue.Of(varRef));
        }

        private static double Clamp01(double x)
        {
            return Math.Max(0, Math.Min(1, x));
        }

        // --- helpers --------------------------------------------------------

        private static double Clamp(double value, ParamDef def)
        {
            if (def.HasMin && value < def.Min) return def.Min;
            if (def.HasMax && value > def.Max) return def.Max;
            return value;
        }

        // Convert a JSON default to an ArgValue (number/array/string/bool/null).
        private static ArgValue DefaultArg(ParamDef def, double[] fallbackArray = null)
        {
            JsonValue d = def.Default;
            if (d == null || d.Kind == JsonKind.Null)
                return fallbackArray != null ? ArgValue.OfArray(new List<double>(fallbackArray)) : null;
            switch (d.Kind)
            {
                case JsonKind.Number: return ArgValue.Of(d.AsNumber);
                case JsonKind.Bool: return ArgValue.Of(d.AsBool);
                case JsonKind.String: return ArgValue.OfString(d.AsString);
                case JsonKind.Array:
                {
                    var nums = new List<double>();
                    foreach (JsonValue e in d.AsArray) nums.Add(e.Kind == JsonKind.Number ? e.AsNumber : 0);
                    return ArgValue.OfArray(nums);
                }
                default: return null;
            }
        }

        private static bool DefaultBool(ParamDef def)
        {
            JsonValue d = def.Default;
            if (d == null) return false;
            if (d.Kind == JsonKind.Bool) return d.AsBool;
            if (d.Kind == JsonKind.Number) return d.AsNumber != 0;
            return false;
        }

        private static string DefaultString(ParamDef def)
        {
            JsonValue d = def.Default;
            return (d != null && d.Kind == JsonKind.String) ? d.AsString : null;
        }

        private static SurfaceRef DefaultSurface(ParamDef def, string kind)
        {
            return def.Default != null && def.Default.Kind == JsonKind.String
                ? new SurfaceRef { Kind = kind, Name = def.Default.AsString } : null;
        }

        // reference/02 §2.3 toSurface.
        private static SurfaceRef ToSurface(Node arg)
        {
            switch (arg)
            {
                case null: return null;
                case OutputRefNode o: return new SurfaceRef { Kind = "output", Name = o.Name };
                case SurfaceRefNode s when s.Kind == NodeKind.SourceRef: return new SurfaceRef { Kind = "source", Name = s.Name };
                case SurfaceRefNode s when s.Kind == NodeKind.XyzRef: return new SurfaceRef { Kind = "xyz", Name = s.Name };
                case SurfaceRefNode s when s.Kind == NodeKind.VelRef: return new SurfaceRef { Kind = "vel", Name = s.Name };
                case SurfaceRefNode s when s.Kind == NodeKind.RgbaRef: return new SurfaceRef { Kind = "rgba", Name = s.Name };
                case SurfaceRefNode s when s.Kind == NodeKind.MeshRef: return new SurfaceRef { Kind = "mesh", Name = s.Name };
                case IdentNode i when i.Name == "none": return new SurfaceRef { Kind = "output", Name = "none" };
                case IdentNode i when StateSurfaces.Contains(i.Name): return new SurfaceRef { Kind = "state", Name = i.Name };
                default: return null;
            }
        }

        // reference/02 §2.4 callToSurface.
        private static SurfaceRef CallToSurface(Node node)
        {
            if (node is ChainNode ch && ch.Chain.Count == 1) return CallToSurface(ch.Chain[0]);
            if (!(node is CallNode call) || !SurfacePassthroughCalls.Contains(call.Name)) return null;
            Node target = call.Args.Count > 0 ? call.Args[0] : null;
            if (target == null && call.Kwargs != null) target = call.Kwargs.Get("tex");
            return target != null ? ToSurface(target) : null;
        }

        private static string SurfaceName(Node n)
        {
            if (n is SurfaceRefNode sr) return sr.Name;
            if (n is OutputRefNode o) return o.Name;
            if (n is IdentNode i) return i.Name;
            return null;
        }

        // Build a {kind,name} surface ref for a read3d/write3d tex3d-or-geo operand
        // (reference/02 §5.1; validator.js: tex3d kind = VolRef?'vol':'tex3d', geo kind always
        // 'geo'). `refKind` is VolRef for the tex3d slot, GeoRef for the geo slot. Returns null
        // when the operand has no name (mirrors the `?.name ? {...} : null` guard).
        private static SurfaceRef Make3dRef(Node n, string defaultKind, NodeKind refKind)
        {
            string name = SurfaceName(n);
            if (name == null) return null;
            string kind = (defaultKind == "vol")
                ? (n is SurfaceRefNode sr && sr.Kind == refKind ? "vol" : "tex3d")
                : "geo";
            return new SurfaceRef { Kind = kind, Name = name };
        }

        // /^vol[0-7]$/ etc. as a literal check (the only patterns used are vol/geo).
        private static bool MatchesPattern(string name, string prefix)
        {
            if (name == null || name.Length != prefix.Length + 1) return false;
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) return false;
            char d = name[prefix.Length];
            return d >= '0' && d <= '7';
        }
    }

    // Discrete integer coercion matching ECMAScript Math.round in binary64,
    // round-before-clamp, -0.0 -> +0.0 normalization, and S016 refusal for non-finite
    // values or |rounded| >= 2^24.
    public readonly struct DiscreteIntResult
    {
        public readonly bool Ok;
        public readonly double Value;
        public readonly double Rounded;
        public readonly bool Clamped;
        public readonly string Reason;

        public DiscreteIntResult(bool ok, double value, double rounded, bool clamped, string reason)
        {
            Ok = ok; Value = value; Rounded = rounded; Clamped = clamped; Reason = reason;
        }
    }

    public static class DiscreteInt
    {
        public const int ExactIntLimit = 16777216; // 2^24
        private const double Two52 = 4503599627370496.0; // 2^52

        public static double JsRound(double x)
        {
            if (double.IsNaN(x) || double.IsInfinity(x)) return double.NaN;
            if (x == 0.0) return 0.0;
            if (x >= Two52 || x <= -Two52) return x;
            double f = Math.Floor(x);
            double r = (x - f) >= 0.5 ? (f + 1.0) : f;
            return r == 0.0 ? 0.0 : r;
        }

        public static DiscreteIntResult Coerce(double value, double? minVal = null, double? maxVal = null)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return new DiscreteIntResult(false, 0.0, double.NaN, false, "non_finite");
            double rounded = JsRound(value);
            if (double.IsNaN(rounded) || double.IsInfinity(rounded))
                return new DiscreteIntResult(false, 0.0, double.NaN, false, "non_finite");
            if (rounded <= -ExactIntLimit || rounded >= ExactIntLimit)
                return new DiscreteIntResult(false, 0.0, rounded, false, "out_of_exact_range");
            double clamped = rounded;
            if (minVal.HasValue && clamped < minVal.Value) clamped = minVal.Value;
            if (maxVal.HasValue && clamped > maxVal.Value) clamped = maxVal.Value;
            if (clamped == 0.0) clamped = 0.0;
            return new DiscreteIntResult(true, clamped, rounded, clamped != rounded, null);
        }
    }
}
