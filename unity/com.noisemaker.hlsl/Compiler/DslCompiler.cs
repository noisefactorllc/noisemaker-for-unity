// DslCompiler.cs — the public C# DSL frontend entry point.
//
// Ports shaders/src/runtime/compiler.js compileGraph: lex -> parse -> validate ->
// expand -> allocate -> assemble RenderGraph (the phase-1 graph model). Lets Unity
// render live from Polymorphic DSL source, validated later against the golden JS path.
//
// Pipeline (reference/01..04):
//   1. Lexer.Lex(src)                         -> tokens
//   2. Parser.Parse(tokens, registry)         -> ProgramNode AST
//   3. Validator.Validate(ast, registry)      -> ValidateResult { plans, diagnostics, render }
//      (errors are collected, not thrown, except missing-search; reference/02 H11)
//   4. Expander.Expand(validated, registry)   -> passes / programs / textureSpecs / renderSurface
//   5. Resources.AllocateResources(passes)    -> allocations (phys_N)
//   6. assemble RenderGraph (GRAPH-JSON-SCHEMA.md)
//
// compileGraph in JS THROWS on error-severity diagnostics or expansion errors; this port
// surfaces them via CompileException so callers can decide whether to render.
//
// Pure C#, no UnityEngine. Emits the Graph.RenderGraph model + ToNormalizedJson for
// golden diffing against tools/export-graph.mjs.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Noisemaker.Hlsl.Compiler.Graph;

namespace Noisemaker.Hlsl.Compiler
{
    public sealed class CompileException : Exception
    {
        public List<Diagnostic> Diagnostics { get; }
        public List<string> ExpandErrors { get; }
        public CompileException(string message, List<Diagnostic> diags, List<string> expandErrors)
            : base(message)
        {
            Diagnostics = diags;
            ExpandErrors = expandErrors;
        }
    }

    public static class DslCompiler
    {
        private static readonly string[] CameraFieldNames = { "pos", "target", "up", "fov", "height", "near", "far" };

        internal static ProgramCameraSpec CompileProgramCameraCall(CallNode call, Func<Node, Node> resolve,
            Func<Node, JsonValue> compileAutomation)
        {
            var spec = new ProgramCameraSpec();
            if (call.Args.Count != 0) throw CameraError("camera() takes keyword arguments only");
            if (call.Kwargs == null) return spec;

            foreach (string key in call.Kwargs.Keys)
            {
                if (Array.IndexOf(CameraFieldNames, key) < 0)
                    throw CameraError("camera() unknown parameter '" + key + "'");
            }
            foreach (string name in CameraFieldNames)
            {
                if (!call.Kwargs.TryGet(name, out Node argument)) continue;
                Node node = resolve(argument);
                if (name == "pos" || name == "target" || name == "up")
                {
                    List<Node> elements;
                    if (node is CallNode vec3 && vec3.Name == "vec3" && (vec3.Kwargs == null || vec3.Kwargs.Count == 0))
                        elements = vec3.Args;
                    else if (node is ArrayLiteralNode arr) elements = arr.Elements;
                    else throw CameraError(name + " must contain exactly 3 values");
                    if (elements.Count != 3) throw CameraError(name + " must contain exactly 3 values");

                    double[] value = name == "pos" ? spec.Pos : name == "target" ? spec.Target : spec.Up;
                    JsonValue[] bindings = null;
                    for (int i = 0; i < value.Length; i++)
                    {
                        Node component = resolve(elements[i]);
                        if (component is NumberNode n && double.IsFinite(n.Value))
                            value[i] = n.Value;
                        else if (IsAnimationDescriptor(component))
                        {
                            bindings ??= new JsonValue[3];
                            bindings[i] = compileAutomation(component);
                        }
                        else
                            throw CameraError(name + " must contain finite numbers, or osc(), midi() or audio() components");
                    }
                    if (bindings != null) spec.Bindings.Add(name, bindings);
                }
                else if (IsAnimationDescriptor(node))
                    spec.Bindings.Add(name, new[] { compileAutomation(node) });
                else if (node is NumberNode number && double.IsFinite(number.Value))
                {
                    switch (name)
                    {
                        case "fov": spec.Fov = number.Value; break;
                        case "height": spec.Height = number.Value; break;
                        case "near": spec.Near = number.Value; break;
                        case "far": spec.Far = number.Value; break;
                    }
                }
                else
                    throw CameraError(name + " must be a finite number");
            }

            bool Literal(string name) => !spec.Bindings.ContainsKey(name);
            if (Literal("fov") && (spec.Fov <= 0 || spec.Fov > 179))
                throw CameraError("fov must be between 0 and 179 degrees");
            if (Literal("height") && spec.Height <= 0) throw CameraError("height must be greater than zero");
            if (Literal("near") && spec.Near <= 0) throw CameraError("near must be greater than zero");
            if (Literal("far") && spec.Far <= 0) throw CameraError("far must be greater than zero");
            if (Literal("near") && Literal("far") && spec.Far <= spec.Near)
                throw CameraError("far must be greater than near");
            if (Literal("pos") && Literal("target") &&
                (float)spec.Pos[0] == (float)spec.Target[0] &&
                (float)spec.Pos[1] == (float)spec.Target[1] &&
                (float)spec.Pos[2] == (float)spec.Target[2])
                throw CameraError("camera() pos must not equal its target");
            return spec;
        }

        private static bool IsAnimationDescriptor(Node node)
        {
            return node is OscillatorNode || node is MidiNode || node is AudioNode;
        }

        private static CompileException CameraError(string message)
        {
            return new CompileException(message, null, new List<string> { message });
        }


        // Compile DSL source into a RenderGraph. Throws DslSyntaxError on lex/parse errors,
        // CompileException on validator error-diagnostics or expansion errors (reference/02 §1.2).
        public static RenderGraph Compile(
            string dsl,
            EffectRegistry reg,
            ParserOptions options = null,
            Legacy1xStore legacyStore = null)
        {
            List<Token> tokens = Lexer.Lex(dsl);
            ProgramNode ast = Parser.Parse(tokens, reg, options);

            EffectRegistry activeReg = reg;
            string resolvedEdition = null;
            if (ast.Shaders != null)
            {
                Legacy1xStore store = legacyStore ?? Legacy1xStore.TryLoadForEffectsDirectory(reg?.SourceDirectory);
                if (store == null)
                {
                    throw new CompileException(
                        "ERR_UNSUPPORTED_SHADERS_EDITION",
                        null,
                        new List<string>
                        {
                            "Legacy 1.x edition store is unavailable for shaders '" + ast.Shaders.Value + "'."
                        });
                }
                try
                {
                    Legacy1xEdition edition = store.ResolveEdition(ast.Shaders.Value);
                    activeReg = edition.Registry.WithUserOverlay(reg);
                    resolvedEdition = edition.Version;
                }
                catch (InvalidOperationException ex)
                {
                    throw new CompileException("ERR_UNSUPPORTED_SHADERS_EDITION", null, new List<string> { ex.Message });
                }
            }

            ValidateResult validated = Validator.Validate(ast, activeReg);

            // reference compiler.js: error-severity diagnostics abort compilation.
            var errors = new List<Diagnostic>();
            foreach (Diagnostic d in validated.Diagnostics)
                if (d.Severity == DiagnosticSeverity.Error) errors.Add(d);
            if (errors.Count > 0)
                throw new CompileException("ERR_COMPILATION_FAILED", validated.Diagnostics, null);

            ExpandResult expanded = Expander.Expand(validated, activeReg);
            if (expanded.Errors.Count > 0)
                throw new CompileException("ERR_EXPANSION_FAILED", null, expanded.Errors);

            OrderedMap<string, string> allocations = Resources.AllocateResources(expanded.Passes);

            var graph = new RenderGraph
            {
                Id = HashSource(dsl),
                Source = dsl,
                Shaders = validated.Shaders,
                ShadersEdition = resolvedEdition,
                RenderSurface = expanded.RenderSurface,
                Passes = expanded.Passes,
                Programs = expanded.Programs,
                Allocations = allocations,
                Textures = BuildTextures(expanded),
                Camera = validated.Camera
            };
            return graph;
        }

        // extractTextureSpecs (compiler.js): start with expander textureSpecs (defaulting
        // width/height to 'screen', format to 'rgba16f'); then add pass output textures
        // that aren't already defined and aren't global_ (reference/04 §0 / compiler.js).
        private static OrderedMap<string, TextureSpec> BuildTextures(ExpandResult expanded)
        {
            var textures = new OrderedMap<string, TextureSpec>();
            foreach (var kv in expanded.TextureSpecs)
            {
                TextureSpec src = kv.Value;
                var spec = new TextureSpec
                {
                    Width = src.Width ?? Dim.FromScreen(),
                    Height = src.Height ?? Dim.FromScreen(),
                    Format = src.Format ?? "rgba16f",
                    Is3D = src.Is3D,
                    Depth = src.Depth
                };
                // GAP-004 (noisemaker@2f47612c2904): definition-level texture policies.
                // `filter` is 3D-only (whitelist "nearest"/"linear", matching the
                // Expander/GraphLoader and upstream effect-validator.js);
                // `mipmaps`/`persistent` are 2D-only — same branch structure as
                // compiler.js extractTextureSpecs().
                if (spec.Is3D)
                {
                    if (src.Filter == "nearest" || src.Filter == "linear") spec.Filter = src.Filter;
                }
                else { spec.Mipmaps = src.Mipmaps; spec.Persistent = src.Persistent; }
                textures.Add(kv.Key, spec);
            }
            foreach (Pass pass in expanded.Passes)
            {
                foreach (string texId in pass.Outputs.Values)
                {
                    if (texId == null) continue;
                    if (texId.StartsWith("global_")) continue;
                    if (textures.ContainsKey(texId)) continue;
                    textures.Add(texId, new TextureSpec
                    {
                        Width = Dim.FromScreen(),
                        Height = Dim.FromScreen(),
                        Format = "rgba16f"
                    });
                }
            }
            return textures;
        }

        // hashSource (compiler.js): 32-bit ((h<<5)-h)+c rolling hash, base-36 string.
        // PARITY: JS `hash & hash` keeps it a signed 32-bit int; toString(36) on a
        // negative number yields a leading '-'. Replicate via unchecked int arithmetic.
        private static string HashSource(string source)
        {
            int hash = 0;
            for (int i = 0; i < source.Length; i++)
            {
                int ch = source[i];
                unchecked { hash = ((hash << 5) - hash) + ch; }
            }
            return ToBase36(hash);
        }

        private static string ToBase36(int value)
        {
            const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
            if (value == 0) return "0";
            bool negative = value < 0;
            // Use long to safely negate int.MinValue.
            long v = negative ? -(long)value : value;
            var sb = new StringBuilder();
            while (v > 0) { sb.Insert(0, digits[(int)(v % 36)]); v /= 36; }
            if (negative) sb.Insert(0, '-');
            return sb.ToString();
        }

        // --- normalized JSON serialization (golden diffing) -----------------

        // Serialize a RenderGraph to the normalized JSON (GRAPH-JSON-SCHEMA.md) for
        // byte-diffing against tools/export-graph.mjs (modulo compiledAt, which is omitted).
        // TODO(verify): diff this against the golden exporter output once buildable.
        public static string ToNormalizedJson(RenderGraph g)
        {
            var sb = new StringBuilder();
            sb.Append('{');
            WriteString(sb, "id", g.Id); sb.Append(',');
            WriteString(sb, "source", g.Source); sb.Append(',');
            if (!string.IsNullOrEmpty(g.Shaders))
            {
                WriteString(sb, "shaders", g.Shaders); sb.Append(',');
            }
            if (!string.IsNullOrEmpty(g.ShadersEdition))
            {
                WriteString(sb, "shadersEdition", g.ShadersEdition); sb.Append(',');
            }
            WriteKey(sb, "renderSurface"); WriteJsonString(sb, g.RenderSurface); sb.Append(',');

            WriteKey(sb, "passes"); sb.Append('[');
            for (int i = 0; i < g.Passes.Count; i++)
            {
                if (i > 0) sb.Append(',');
                WritePass(sb, g.Passes[i]);
            }
            sb.Append(']'); sb.Append(',');

            WriteKey(sb, "allocations"); WriteStringMap(sb, g.Allocations); sb.Append(',');

            WriteKey(sb, "textures"); sb.Append('{');
            bool first = true;
            foreach (var kv in g.Textures)
            {
                if (!first) sb.Append(','); first = false;
                WriteKey(sb, kv.Key); WriteTextureSpec(sb, kv.Value);
            }
            sb.Append('}'); sb.Append(',');

            WriteKey(sb, "programs"); sb.Append('{');
            first = true;
            foreach (var kv in g.Programs)
            {
                if (!first) sb.Append(','); first = false;
                WriteKey(sb, kv.Key); WriteProgram(sb, kv.Value);
            }
            sb.Append('}');

            if (g.Camera != null)
            {
                sb.Append(','); WriteKey(sb, "camera"); WriteCamera(sb, g.Camera);
            }

            sb.Append('}');
            return sb.ToString();
        }

        private static void WriteCamera(StringBuilder sb, ProgramCameraSpec cam)
        {
            sb.Append('{');
            WriteString(sb, "source", "statement"); sb.Append(',');
            WriteKey(sb, "fields"); sb.Append('{');
            for (int f = 0; f < CameraFieldNames.Length; f++)
            {
                if (f > 0) sb.Append(',');
                string name = CameraFieldNames[f];
                WriteKey(sb, name);
                cam.Bindings.TryGetValue(name, out JsonValue[] bindings);
                if (name == "pos" || name == "target" || name == "up")
                {
                    double[] vec = name == "pos" ? cam.Pos : name == "target" ? cam.Target : cam.Up;
                    sb.Append('[');
                    for (int i = 0; i < 3; i++)
                    {
                        if (i > 0) sb.Append(',');
                        if (bindings != null && i < bindings.Length && bindings[i] != null)
                            WriteCameraAutomationValue(sb, bindings[i]);
                        else
                            sb.Append(JsNum(vec != null && i < vec.Length ? vec[i] : 0.0));
                    }
                    sb.Append(']');
                }
                else if (bindings != null && bindings.Length > 0 && bindings[0] != null)
                {
                    WriteCameraAutomationValue(sb, bindings[0]);
                }
                else
                {
                    double scalar = name == "fov" ? cam.Fov
                        : name == "height" ? cam.Height
                        : name == "near" ? cam.Near
                        : cam.Far;
                    sb.Append(JsNum(scalar));
                }
            }
            sb.Append('}'); sb.Append(',');
            WriteKey(sb, "bound"); sb.Append('[');
            bool firstBound = true;
            foreach (string name in CameraFieldNames)
            {
                if (!HasCameraBinding(cam, name)) continue;
                if (!firstBound) sb.Append(',');
                firstBound = false;
                WriteJsonString(sb, name);
            }
            sb.Append("]}");
        }

        private static bool HasCameraBinding(ProgramCameraSpec cam, string name)
        {
            if (!cam.Bindings.TryGetValue(name, out JsonValue[] arr) || arr == null) return false;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null) return true;
            return false;
        }

        private static void WriteCameraAutomationValue(StringBuilder sb, JsonValue value)
        {
            if (value == null || value.Kind == JsonKind.Null)
            {
                sb.Append("null");
                return;
            }
            switch (value.Kind)
            {
                case JsonKind.Bool:
                    sb.Append(value.AsBool ? "true" : "false");
                    break;
                case JsonKind.Number:
                    sb.Append(JsNum(value.AsNumber));
                    break;
                case JsonKind.String:
                    WriteJsonString(sb, value.AsString);
                    break;
                case JsonKind.Array:
                    sb.Append('[');
                    for (int i = 0; i < value.AsArray.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        WriteCameraAutomationValue(sb, value.AsArray[i]);
                    }
                    sb.Append(']');
                    break;
                case JsonKind.Object:
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in value.AsObject)
                    {
                        if (kv.Key == "_ast" || kv.Key == "_varRef") continue;
                        if (kv.Key == "_invalid" && kv.Value != null &&
                            kv.Value.Kind == JsonKind.Bool && !kv.Value.AsBool)
                            continue;
                        if (!first) sb.Append(',');
                        first = false;
                        WriteKey(sb, kv.Key);
                        WriteCameraAutomationValue(sb, kv.Value);
                    }
                    sb.Append('}');
                    break;
            }
        }

        private static void WritePass(StringBuilder sb, Pass p)
        {
            sb.Append('{');
            WriteString(sb, "id", p.Id); sb.Append(',');
            WriteString(sb, "passType", p.PassType == PassType.Blit ? "blit" : "effect"); sb.Append(',');
            WriteKey(sb, "namespace"); WriteJsonString(sb, p.Namespace); sb.Append(',');
            WriteString(sb, "func", p.Func); sb.Append(',');
            WriteKey(sb, "progName"); WriteJsonString(sb, p.ProgName); sb.Append(',');
            WriteString(sb, "program", p.Program); sb.Append(',');

            WriteKey(sb, "defines"); sb.Append('{');
            bool f = true;
            foreach (var kv in p.Defines) { if (!f) sb.Append(','); f = false; WriteKey(sb, kv.Key); sb.Append(kv.Value.ToString(CultureInfo.InvariantCulture)); }
            sb.Append('}'); sb.Append(',');

            WriteKey(sb, "inputs"); WriteStringMap(sb, p.Inputs); sb.Append(',');
            WriteKey(sb, "outputs"); WriteStringMap(sb, p.Outputs); sb.Append(',');

            WriteKey(sb, "uniforms"); sb.Append('{');
            f = true;
            foreach (var kv in p.Uniforms) { if (!f) sb.Append(','); f = false; WriteKey(sb, kv.Key); WriteUniform(sb, kv.Value); }
            sb.Append('}'); sb.Append(',');

            WriteKey(sb, "uniformSpecs"); sb.Append('{');
            f = true;
            foreach (var kv in p.UniformSpecs)
            {
                if (!f) sb.Append(','); f = false;
                WriteKey(sb, kv.Key); sb.Append('{');
                bool firstSpecField = true;
                if (kv.Value.Type != null)
                {
                    WriteKey(sb, "type"); WriteJsonString(sb, kv.Value.Type);
                    firstSpecField = false;
                }
                if (kv.Value.LegacyRound)
                {
                    if (!firstSpecField) sb.Append(',');
                    WriteKey(sb, "legacyRound"); sb.Append("true");
                    firstSpecField = false;
                }
                if (kv.Value.HasRange)
                {
                    if (!firstSpecField) sb.Append(',');
                    if (kv.Value.MinArray != null) {
                        WriteKey(sb, "min"); WriteNumArray(sb, kv.Value.MinArray); sb.Append(',');
                        WriteKey(sb, "max"); WriteNumArray(sb, kv.Value.MaxArray);
                    }
                    else
                    {
                        WriteKey(sb, "min"); sb.Append(JsNum(kv.Value.Min)); sb.Append(','); WriteKey(sb, "max"); sb.Append(JsNum(kv.Value.Max));
                    }
                }
                sb.Append('}');
            }
            sb.Append('}');

            if (p.DrawMode != null) { sb.Append(','); WriteString(sb, "drawMode", p.DrawMode); }
            // count may be a NUMBER (literal vertex count) or a STRING mode (e.g.
            // "input" — derive the scatter count from the xyzTex dimensions). The
            // expander stores the string form in CountMode; the reference oracle emits
            // it verbatim as `count`. Emit whichever is present so the live-DSL graph
            // stays byte-identical to the oracle for points/deposit passes (count:"input").
            if (p.Count.HasValue) { sb.Append(','); WriteKey(sb, "count"); sb.Append(p.Count.Value); }
            else if (p.CountMode != null) { sb.Append(','); WriteString(sb, "count", p.CountMode); }
            if (p.CountUniform != null) { sb.Append(','); WriteString(sb, "countUniform", p.CountUniform); }
            if (p.DrawBuffers.HasValue) { sb.Append(','); WriteKey(sb, "drawBuffers"); sb.Append(p.DrawBuffers.Value); }
            // blend: emit the explicit two-factor array (["src","dst"]) when present
            // (matches the reference normalized graph, which passes the array through),
            // else the explicit bool value whenever the source field was present.
            // Blend remains runtime truthiness; BlendSpecified preserves the
            // structural difference between absent and `blend: false`.
            if (p.BlendFactors != null && p.BlendFactors.Length == 2)
            {
                sb.Append(','); WriteKey(sb, "blend"); sb.Append('[');
                WriteJsonString(sb, p.BlendFactors[0]); sb.Append(',');
                WriteJsonString(sb, p.BlendFactors[1]); sb.Append(']');
            }
            else if (p.BlendSpecified)
            {
                sb.Append(','); WriteKey(sb, "blend"); sb.Append(p.Blend ? "true" : "false");
            }
            if (p.Repeat != null)
            {
                sb.Append(','); WriteKey(sb, "repeat");
                if (p.Repeat.IsCount) sb.Append(p.Repeat.Count);
                else WriteJsonString(sb, p.Repeat.UniformName);
            }
            // GAP-005 (noisemaker@fa83eeab): the reference expanded pass carries
            // passDef.clear verbatim and export-graph normalizePass emits it whenever
            // the key is present (including an authored null). Match that emission
            // point — after repeat, before conditions, exactly the oracle's key order
            // (drawMode, count, countUniform, drawBuffers, blend, repeat, clear,
            // conditions). The pre-candidate order emitted conditions BEFORE repeat —
            // a latent byte-order mismatch against the oracle that no corpus pass
            // exercised (no program authors both). normalizePass is the port-local
            // oracle contract (fa83eeab does not touch it); the reorder brings the
            // live writer into fidelity with it.
            // Runtime grammar: the reference consumes pass.clear truthily only
            // (webgpu.js `loadOp: pass.clear ? 'clear' : 'load'`); the effect
            // validator's PASS_KEYS whitelist does not admit clear/samplerTypes on
            // definition passes at 8eeb7b5a, so this row reaches the model only
            // through hand-authored graphs. Emit the authored JSON verbatim (any
            // literal form) instead of restricting to bool — NMRenderBackend's
            // ClearColorOf accepts bool/number/array the same way.
            if (p.ClearSpecified)
            {
                sb.Append(','); WriteKey(sb, "clear"); WriteClearValue(sb, p.Clear);
            }
            // conditions (runIf/skipIf, reference 0ed489ec): the round's `.flatMap()`
            // per-viewMode-clone pattern is the first use of pass.conditions — expander.js
            // now sets `conditions: passDef.conditions` on the compiled pass, and
            // export-graph.mjs's normalizePass() carries it through unconditionally. Match
            // that here so the live C# graph stays byte-identical to the oracle.
            if (p.Conditions != null)
            {
                sb.Append(','); WriteKey(sb, "conditions"); sb.Append('{');
                bool firstField = true;
                if (p.Conditions.RunIf != null)
                {
                    if (!firstField) sb.Append(','); firstField = false;
                    WriteKey(sb, "runIf"); WriteConditionList(sb, p.Conditions.RunIf);
                }
                if (p.Conditions.SkipIf != null)
                {
                    if (!firstField) sb.Append(','); firstField = false;
                    WriteKey(sb, "skipIf"); WriteConditionList(sb, p.Conditions.SkipIf);
                }
                sb.Append('}');
            }
            if (p.ViewportX != null || p.ViewportY != null ||
                p.ViewportWidth != null || p.ViewportHeight != null)
            {
                sb.Append(','); WriteKey(sb, "viewport"); sb.Append('{');
                bool firstVp = true;
                if (p.ViewportX != null) { WriteKey(sb, "x"); WriteDim(sb, p.ViewportX); firstVp = false; }
                if (p.ViewportY != null) { if (!firstVp) sb.Append(','); WriteKey(sb, "y"); WriteDim(sb, p.ViewportY); firstVp = false; }
                if (p.ViewportWidth != null) { if (!firstVp) sb.Append(','); WriteKey(sb, "width"); WriteDim(sb, p.ViewportWidth); firstVp = false; }
                if (p.ViewportHeight != null) { if (!firstVp) sb.Append(','); WriteKey(sb, "height"); WriteDim(sb, p.ViewportHeight); }
                sb.Append('}');
            }
            // Always emit (null when absent) to match the reference normalized graph,
            // which emits effectKey/scopedParams unconditionally (export-graph normalizePass).
            sb.Append(','); WriteKey(sb, "effectKey"); WriteJsonString(sb, p.EffectKey);
            if (p.NodeId != null) { sb.Append(','); WriteString(sb, "nodeId", p.NodeId); }
            if (p.StepIndex.HasValue) { sb.Append(','); WriteKey(sb, "stepIndex"); sb.Append(p.StepIndex.Value); }
            if (p.InheritsVolumeSize) { sb.Append(','); WriteKey(sb, "inheritsVolumeSize"); sb.Append("true"); }
            if (p.InheritsStateSize) { sb.Append(','); WriteKey(sb, "inheritsStateSize"); sb.Append("true"); }
            sb.Append(','); WriteKey(sb, "scopedParams");
            if (p.ScopedParams != null) WriteStringMap(sb, p.ScopedParams); else sb.Append("null");
            // DSL LOOPS: emit loop-group tagging only when set (0 = none), round-tripped
            // by GraphLoader.ReadPass.
            if (p.LoopGroupId != 0)
            {
                sb.Append(','); WriteKey(sb, "loopGroupId"); sb.Append(p.LoopGroupId);
                sb.Append(','); WriteKey(sb, "loopIterations"); sb.Append(p.LoopIterations);
            }
            sb.Append('}');
        }

        private static void WriteClearValue(StringBuilder sb, JsonValue clear)
        {
            // Verbatim JSON emission for pass.clear (GAP-005). C# null (authored
            // `clear: null` round-tripped as Clear=null + ClearSpecified) and JSON
            // null both emit `null`; other literals emit their JSON form. The
            // reference consumes clear truthily only (webgpu.js
            // `loadOp: pass.clear ? 'clear' : 'load'`), so the value form is
            // author's-choice data, matching NMRenderBackend's bool/number/array
            // ClearColorOf grammar.
            if (clear == null || clear.Kind == JsonKind.Null) { sb.Append("null"); return; }
            switch (clear.Kind)
            {
                case JsonKind.Bool: sb.Append(clear.AsBool ? "true" : "false"); break;
                case JsonKind.Number: sb.Append(JsNum(clear.AsNumber)); break;
                case JsonKind.String: WriteJsonString(sb, clear.AsString); break;
                case JsonKind.Array:
                    sb.Append('[');
                    bool first = true;
                    foreach (JsonValue v in clear.AsArray)
                    {
                        if (!first) sb.Append(','); first = false;
                        WriteClearValue(sb, v);
                    }
                    sb.Append(']');
                    break;
                case JsonKind.Object:
                    sb.Append('{');
                    bool firstKv = true;
                    foreach (var kv in clear.AsObject)
                    {
                        if (!firstKv) sb.Append(','); firstKv = false;
                        WriteKey(sb, kv.Key); WriteClearValue(sb, kv.Value);
                    }
                    sb.Append('}');
                    break;
            }
        }

        private static void WriteProgram(StringBuilder sb, Program prog)
        {
            sb.Append('{');
            WriteKey(sb, "uniformLayout"); sb.Append('{');
            bool f = true;
            foreach (var kv in prog.UniformLayout)
            {
                if (!f) sb.Append(','); f = false;
                WriteKey(sb, kv.Key); sb.Append('{');
                WriteKey(sb, "slot"); sb.Append(kv.Value.Slot); sb.Append(',');
                WriteKey(sb, "components"); WriteJsonString(sb, kv.Value.Components);
                sb.Append('}');
            }
            sb.Append('}'); sb.Append(',');
            WriteKey(sb, "defines"); sb.Append('{');
            f = true;
            foreach (var kv in prog.Defines) { if (!f) sb.Append(','); f = false; WriteKey(sb, kv.Key); sb.Append(kv.Value); }
            sb.Append('}');
            sb.Append('}');
        }

        private static void WriteTextureSpec(StringBuilder sb, TextureSpec t)
        {
            // Field order + usage mirror the reference compiler.js: width, height, format,
            // usage, [depth], [is3D]. Render textures get the render usage set; is3D (WebGPU
            // volume) textures get the storage set. format defaults to rgba16f.
            sb.Append('{');
            WriteKey(sb, "width"); WriteDim(sb, t.Width); sb.Append(',');
            WriteKey(sb, "height"); WriteDim(sb, t.Height); sb.Append(',');
            WriteString(sb, "format", t.Format ?? "rgba16f"); sb.Append(',');
            WriteKey(sb, "usage"); sb.Append(t.Is3D
                ? "[\"storage\",\"sample\",\"copySrc\",\"copyDst\"]"
                : "[\"render\",\"sample\",\"copySrc\",\"copyDst\"]");
            if (t.Depth != null) { sb.Append(','); WriteKey(sb, "depth"); WriteDim(sb, t.Depth); }
            if (t.Is3D) { sb.Append(','); WriteKey(sb, "is3D"); sb.Append("true"); }
            // GAP-004 (noisemaker@2f47612c2904): definition-level texture policies, in
            // compiler.js key order: `filter` on 3D specs (truthy string only);
            // `mipmaps`/`persistent` on 2D specs when authored.
            if (t.Is3D)
            {
                if (!string.IsNullOrEmpty(t.Filter)) { sb.Append(','); WriteKey(sb, "filter"); WriteJsonString(sb, t.Filter); }
            }
            else
            {
                if (t.Mipmaps.HasValue) { sb.Append(','); WriteKey(sb, "mipmaps"); sb.Append(t.Mipmaps.Value ? "true" : "false"); }
                if (t.Persistent.HasValue) { sb.Append(','); WriteKey(sb, "persistent"); sb.Append(t.Persistent.Value ? "true" : "false"); }
            }
            sb.Append('}');
        }

        private static void WriteDim(StringBuilder sb, Dim d)
        {
            if (d == null) { sb.Append("null"); return; }
            switch (d.Kind)
            {
                case DimKind.Number: sb.Append(JsNum(d.Number)); break;
                case DimKind.Screen: WriteJsonString(sb, d.ScreenLiteral ?? "screen"); break;
                case DimKind.Percent: WriteJsonString(sb, JsNum(d.Percent) + "%"); break;
                case DimKind.Param:
                    sb.Append('{'); WriteKey(sb, "param"); WriteJsonString(sb, d.Param);
                    if (d.ParamDefault.HasValue) { sb.Append(','); WriteKey(sb, "paramDefault"); sb.Append(JsNum(d.ParamDefault.Value)); }
                    if (d.Multiply.HasValue) { sb.Append(','); WriteKey(sb, "multiply"); sb.Append(JsNum(d.Multiply.Value)); }
                    if (d.Power.HasValue) { sb.Append(','); WriteKey(sb, "power"); sb.Append(JsNum(d.Power.Value)); }
                    if (d.DefaultValue.HasValue) { sb.Append(','); WriteKey(sb, "default"); sb.Append(JsNum(d.DefaultValue.Value)); }
                    if (d.Inherit) { sb.Append(','); WriteKey(sb, "inherit"); sb.Append("true"); }
                    sb.Append('}');
                    break;
                case DimKind.ScreenDivide:
                    sb.Append('{'); WriteKey(sb, "screenDivide"); WriteJsonString(sb, d.ScreenDivide);
                    if (d.DefaultValue.HasValue) { sb.Append(','); WriteKey(sb, "default"); sb.Append(JsNum(d.DefaultValue.Value)); }
                    sb.Append('}');
                    break;
                case DimKind.Scale:
                    sb.Append('{'); WriteKey(sb, "scale"); sb.Append(JsNum(d.Scale));
                    if (d.ClampMin.HasValue || d.ClampMax.HasValue)
                    {
                        sb.Append(','); WriteKey(sb, "clamp"); sb.Append('{');
                        bool wrote = false;
                        if (d.ClampMin.HasValue) { WriteKey(sb, "min"); sb.Append(JsNum(d.ClampMin.Value)); wrote = true; }
                        if (d.ClampMax.HasValue) { if (wrote) sb.Append(','); WriteKey(sb, "max"); sb.Append(JsNum(d.ClampMax.Value)); }
                        sb.Append('}');
                    }
                    sb.Append('}');
                    break;
            }
        }

        private static void WriteUniform(StringBuilder sb, UniformValue u)
        {
            switch (u.Kind)
            {
                case UniformValueKind.Null: sb.Append("null"); break;
                case UniformValueKind.Number: sb.Append(JsNum(u.Number)); break;
                case UniformValueKind.Bool: sb.Append(u.Bool ? "true" : "false"); break;
                case UniformValueKind.String: WriteJsonString(sb, u.String); break;
                case UniformValueKind.NumberArray:
                    sb.Append('[');
                    for (int i = 0; i < u.NumberArray.Count; i++) { if (i > 0) sb.Append(','); sb.Append(JsNum(u.NumberArray[i])); }
                    sb.Append(']');
                    break;
                case UniformValueKind.Object: WriteJsonValue(sb, u.Object); break;
                default: sb.Append("null"); break;
            }
        }

        private static void WriteJsonValue(StringBuilder sb, JsonValue value)
        {
            if (value == null || value.Kind == JsonKind.Null)
            {
                sb.Append("null");
                return;
            }
            switch (value.Kind)
            {
                case JsonKind.Bool:
                    sb.Append(value.AsBool ? "true" : "false");
                    break;
                case JsonKind.Number:
                    sb.Append(JsNum(value.AsNumber));
                    break;
                case JsonKind.String:
                    WriteJsonString(sb, value.AsString);
                    break;
                case JsonKind.Array:
                    sb.Append('[');
                    for (int i = 0; i < value.AsArray.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        WriteJsonValue(sb, value.AsArray[i]);
                    }
                    sb.Append(']');
                    break;
                case JsonKind.Object:
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in value.AsObject)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteKey(sb, kv.Key);
                        WriteJsonValue(sb, kv.Value);
                    }
                    sb.Append('}');
                    break;
            }
        }

        private static void WriteStringMap(StringBuilder sb, OrderedMap<string, string> map)
        {
            sb.Append('{');
            bool f = true;
            foreach (var kv in map)
            {
                if (!f) sb.Append(','); f = false;
                WriteKey(sb, kv.Key); WriteJsonString(sb, kv.Value);
            }
            sb.Append('}');
        }

        private static void WriteString(StringBuilder sb, string key, string value)
        {
            WriteKey(sb, key); WriteJsonString(sb, value);
        }
        // conditions.runIf / conditions.skipIf: [{uniform, equals}].
        private static void WriteConditionList(StringBuilder sb, System.Collections.Generic.List<Graph.PassCondition> list)
        {
            sb.Append('[');
            bool f = true;
            foreach (var c in list)
            {
                if (!f) sb.Append(','); f = false;
                sb.Append('{');
                WriteKey(sb, "uniform"); WriteJsonString(sb, c.Uniform); sb.Append(',');
                WriteKey(sb, "equals"); sb.Append(JsNum(c.EqualsValue));
                sb.Append('}');
            }
            sb.Append(']');
        }
        private static void WriteKey(StringBuilder sb, string key)
        {
            WriteJsonString(sb, key); sb.Append(':');
        }
        private static void WriteJsonString(StringBuilder sb, string s)
        {
            if (s == null) { sb.Append("null"); return; }
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // JS JSON.stringify number formatting: integers without ".0", others round-trip.
        private static string JsNum(double v)
        {
            if (v == Math.Floor(v) && !double.IsInfinity(v) && Math.Abs(v) < 1e15)
                return ((long)v).ToString(CultureInfo.InvariantCulture);
            return v.ToString("R", CultureInfo.InvariantCulture);
        }

        private static void WriteNumArray(StringBuilder sb, double[] values)
        {
            sb.Append('[');
            for (int i = 0; i < values.Length; i++)
                { if (i > 0) sb.Append(','); sb.Append(JsNum(values[i])); }
            sb.Append(']');
        }
    }
}
