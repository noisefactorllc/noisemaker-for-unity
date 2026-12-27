// GraphLoader.cs — maps normalized graph JSON into the RenderGraph model.
//
// Implements the GRAPH-JSON-SCHEMA.md contract exactly. Pure C#, no UnityEngine.
//
// Distinctions preserved (reference/03 §9 hazard 5, reference/04 §9):
//   - "absent" (JSON key missing)   -> C# null / left at default
//   - JSON null                      -> kept as null where the field is nullable
//   - 0 / false                      -> valid values, NEVER treated as "missing"
// Numbers are read as double; schema-typed ints are cast via (int).
//
// Dim parsing follows reference/03 §2.4 variant detection (object branch keys:
// param > screenDivide > scale, checked in that order, matching resolveDimension).

using System;
using System.Collections.Generic;

namespace Noisemaker.Hlsl.Compiler.Graph
{
    public static class GraphLoader
    {
        public static RenderGraph FromJson(string json)
        {
            return FromJsonValue(JsonValue.Parse(json));
        }

        public static RenderGraph FromJsonValue(JsonValue root)
        {
            if (root == null || root.Kind != JsonKind.Object)
                throw new FormatException("Render graph root must be a JSON object");

            var g = new RenderGraph
            {
                Id = GetString(root, "id"),
                Source = GetString(root, "source"),
                Shaders = GetString(root, "shaders"),
                ShadersEdition = GetString(root, "shadersEdition"),
                RenderSurface = GetString(root, "renderSurface")
            };

            // passes (ordered array)
            JsonValue passes = root.Get("passes");
            if (passes != null && passes.Kind == JsonKind.Array)
            {
                foreach (JsonValue p in passes.AsArray)
                    g.Passes.Add(ParsePass(p));
            }

            // allocations: texId -> "phys_N" (string)
            JsonValue alloc = root.Get("allocations");
            if (alloc != null && alloc.Kind == JsonKind.Object)
            {
                foreach (var kv in alloc.AsObject)
                    g.Allocations.Add(kv.Key, kv.Value.AsString);
            }

            // textures: texId -> TextureSpec
            JsonValue textures = root.Get("textures");
            if (textures != null && textures.Kind == JsonKind.Object)
            {
                foreach (var kv in textures.AsObject)
                    g.Textures.Add(kv.Key, ParseTextureSpec(kv.Value));
            }

            // programs: programId -> Program (optional)
            JsonValue programs = root.Get("programs");
            if (programs != null && programs.Kind == JsonKind.Object)
            {
                foreach (var kv in programs.AsObject)
                    g.Programs.Add(kv.Key, ParseProgram(kv.Value));
            }

            // camera: optional ProgramCameraSpec ({ source?, fields: { ... }, bound? })
            JsonValue camera = root.Get("camera");
            if (camera != null && camera.Kind != JsonKind.Null)
                g.Camera = ParseCamera(camera);

            return g;
        }

        private static ProgramCameraSpec ParseCamera(JsonValue camera)
        {
            if (camera.Kind != JsonKind.Object)
                throw new FormatException("camera must be a JSON object");

            if (camera.Has("source"))
            {
                JsonValue src = camera.Get("source");
                if (src != null && src.Kind != JsonKind.Null && src.Kind != JsonKind.String)
                    throw new FormatException("camera.source must be a string");
            }
            if (camera.Has("bound"))
            {
                JsonValue bound = camera.Get("bound");
                if (bound != null && bound.Kind != JsonKind.Null && bound.Kind != JsonKind.Array)
                    throw new FormatException("camera.bound must be an array");
            }

            JsonValue fields = camera.Get("fields");
            if (fields == null || fields.Kind != JsonKind.Object)
                throw new FormatException("camera.fields must be a JSON object");

            var spec = new ProgramCameraSpec();
            ParseCameraVec3(fields, "pos", spec.Pos, spec);
            ParseCameraVec3(fields, "target", spec.Target, spec);
            ParseCameraVec3(fields, "up", spec.Up, spec);
            spec.Fov = ParseCameraScalar(fields, "fov", spec.Fov, spec);
            spec.Height = ParseCameraScalar(fields, "height", spec.Height, spec);
            spec.Near = ParseCameraScalar(fields, "near", spec.Near, spec);
            spec.Far = ParseCameraScalar(fields, "far", spec.Far, spec);
            return spec;
        }

        private static void ParseCameraVec3(JsonValue fields, string name, double[] target, ProgramCameraSpec spec)
        {
            if (!fields.Has(name)) return;
            JsonValue v = fields.Get(name);
            if (v == null || v.Kind != JsonKind.Array || v.AsArray.Count != 3)
                throw new FormatException("camera.fields." + name + " must be a 3-element array");

            JsonValue[] bindings = null;
            for (int i = 0; i < 3; i++)
            {
                JsonValue elem = v.AsArray[i];
                if (elem.Kind == JsonKind.Number && double.IsFinite(elem.AsNumber))
                    target[i] = elem.AsNumber;
                else if (IsAutomationDescriptor(elem))
                {
                    bindings ??= new JsonValue[3];
                    bindings[i] = elem;
                }
                else
                    throw new FormatException("camera.fields." + name + "[" + i + "] must be a finite number or animation descriptor");
            }
            if (bindings != null) spec.Bindings[name] = bindings;
        }

        private static double ParseCameraScalar(JsonValue fields, string name, double fallback, ProgramCameraSpec spec)
        {
            if (!fields.Has(name)) return fallback;
            JsonValue v = fields.Get(name);
            if (v != null && v.Kind == JsonKind.Number && double.IsFinite(v.AsNumber))
                return v.AsNumber;
            if (IsAutomationDescriptor(v))
            {
                spec.Bindings[name] = new[] { v };
                return fallback;
            }
            throw new FormatException("camera.fields." + name + " must be a finite number or animation descriptor");
        }

        private static bool IsAutomationDescriptor(JsonValue v)
        {
            if (v == null || v.Kind != JsonKind.Object) return false;
            JsonValue t = v.Get("type");
            if (t == null || t.Kind != JsonKind.String) return false;
            return t.AsString == "Oscillator" || t.AsString == "Midi" || t.AsString == "Audio";
        }

        // ---- Pass ----------------------------------------------------------

        private static Pass ParsePass(JsonValue p)
        {
            if (p.Kind != JsonKind.Object)
                throw new FormatException("pass entry must be an object");

            var pass = new Pass
            {
                Id = GetString(p, "id"),
                PassType = ParsePassType(p),
                Namespace = GetString(p, "namespace"),
                Func = GetString(p, "func"),
                ProgName = GetString(p, "progName"),
                Program = GetString(p, "program"),
                DrawMode = GetString(p, "drawMode"),
                CountUniform = GetString(p, "countUniform"),
                EffectKey = GetString(p, "effectKey"),
                NodeId = GetString(p, "nodeId")
            };
            string qualifiedEffect = !string.IsNullOrEmpty(pass.Namespace) &&
                !string.IsNullOrEmpty(pass.Func)
                ? pass.Namespace + "." + pass.Func : null;
            pass.RequiresLegacyAudio =
                Noisemaker.Hlsl.Compiler.EffectRegistry.BundledEffectHasTag(
                    pass.EffectKey, "audio") ||
                Noisemaker.Hlsl.Compiler.EffectRegistry.BundledEffectHasTag(
                    qualifiedEffect, "audio");

            // defines: MACRO_NAME -> int
            JsonValue defines = p.Get("defines");
            if (defines != null && defines.Kind == JsonKind.Object)
            {
                foreach (var kv in defines.AsObject)
                    pass.Defines.Add(kv.Key, (int)kv.Value.AsNumber);
            }

            // inputs / outputs: name -> texId string
            CopyStringMap(p.Get("inputs"), pass.Inputs);
            CopyStringMap(p.Get("outputs"), pass.Outputs);

            // uniforms: name -> literal value
            JsonValue uniforms = p.Get("uniforms");
            if (uniforms != null && uniforms.Kind == JsonKind.Object)
            {
                foreach (var kv in uniforms.AsObject)
                    pass.Uniforms.Add(kv.Key, ParseUniformValue(kv.Value));
            }

            // uniformSpecs: name -> { min, max } (scalar numbers or equal-length numeric arrays)
            JsonValue specs = p.Get("uniformSpecs");
            if (specs != null && specs.Kind == JsonKind.Object)
            {
                foreach (var kv in specs.AsObject)
                {
                    JsonValue s = kv.Value;
                    JsonValue minVal = s.Get("min");
                    JsonValue maxVal = s.Get("max");
                    bool hasScalarRange = minVal != null && minVal.Kind == JsonKind.Number
                                       && maxVal != null && maxVal.Kind == JsonKind.Number;
                    double[] minArray = null;
                    double[] maxArray = null;
                    bool hasArrayRange = !hasScalarRange
                                      && TryParseNumberArray(minVal, out minArray)
                                      && TryParseNumberArray(maxVal, out maxArray)
                                      && minArray.Length == maxArray.Length;
                    pass.UniformSpecs.Add(kv.Key, new UniformSpec
                    {
                        Type = GetString(s, "type"),
                        LegacyRound = GetBool(s, "legacyRound", false),
                        HasRange = hasScalarRange || hasArrayRange,
                        Min = hasScalarRange ? minVal.AsNumber : 0,
                        Max = hasScalarRange ? maxVal.AsNumber : (hasArrayRange ? 0 : 100),
                        MinArray = hasArrayRange ? minArray : null,
                        MaxArray = hasArrayRange ? maxArray : null
                    });
                }
            }

            // optional execution modifiers — absent stays null/false.
            // count may be a NUMBER (literal vertex count) OR a STRING mode
            // ("input"/"auto"/"screen") per reference webgl2.js points draw. A string
            // count is preserved in CountMode (GetNullableInt only accepts numbers and
            // would otherwise silently drop "input", collapsing the deposit to the 1000
            // default and scattering the wrong point count).
            JsonValue countVal = p.Get("count");
            if (countVal != null && countVal.Kind == JsonKind.Number)
                pass.Count = (int)countVal.AsNumber;
            else if (countVal != null && countVal.Kind == JsonKind.String)
                pass.CountMode = countVal.AsString;
            pass.DrawBuffers = GetNullableInt(p, "drawBuffers");
            // blend is "truthy" in the reference: a bool true, OR a non-empty blend-mode
            // array (["one","one"]) / string ("One One") all mean additive accumulation.
            // GetBool only matched the bool form and dropped the array form (dla),
            // leaving Blend=false. Treat any present non-null/non-false value as truthy.
            JsonValue blendVal = p.Get("blend");
            pass.BlendSpecified = p.Has("blend");
            pass.Blend = IsTruthyBlend(blendVal);
            // Capture an explicit two-factor array ["src","dst"] (e.g. ["ONE",
            // "ONE_MINUS_SRC_ALPHA"] for the alpha deposit; ["one","one"] is additive).
            pass.BlendFactors = ParseBlendFactors(blendVal);
            // conditions (runIf/skipIf, reference 0ed489ec): the round's `.flatMap()`
            // per-viewMode-clone pattern (pointsRender/pointsBillboardRender) is the first
            // use of pass.conditions in a compiled graph — parse it so a loaded golden
            // graph.json gates correctly at runtime (NMPipeline.ShouldSkipPass).
            pass.Conditions = ParseConditions(p.Get("conditions"));
            pass.Repeat = ParseRepeat(p.Get("repeat"));
            // GAP-005 pass-field row (noisemaker@fa83eeab): labels/controls copied
            // verbatim onto the compiled pass. ClearSpecified preserves the
            // authored `clear: null` form for byte-identical graph round-trips
            // (the oracle emits clear whenever the key is present, including null).
            pass.ClearSpecified = p.Has("clear");
            JsonValue clear = p.Get("clear");
            pass.Clear = (clear != null && clear.Kind != JsonKind.Null) ? clear : null;
            pass.PassName = GetString(p, "name");
            pass.DeclaredType = GetString(p, "type");
            JsonValue samplerTypes = p.Get("samplerTypes");
            pass.SamplerTypes = (samplerTypes != null && samplerTypes.Kind != JsonKind.Null) ? samplerTypes : null;

            // metadata
            pass.StepIndex = GetNullableInt(p, "stepIndex");
            pass.InheritsVolumeSize = GetBool(p, "inheritsVolumeSize", false);
            pass.InheritsStateSize = GetBool(p, "inheritsStateSize", false);

            // DSL LOOPS: optional loop-group tagging (absent -> 0 = not in a loop).
            int? loopGroup = GetNullableInt(p, "loopGroupId");
            if (loopGroup.HasValue) pass.LoopGroupId = loopGroup.Value;
            int? loopIters = GetNullableInt(p, "loopIterations");
            if (loopIters.HasValue) pass.LoopIterations = loopIters.Value;

            // VOLUME-WRITE viewport (synth3d/filter3d): pass.viewport = { width, height }
            // as Dims (e.g. { param: volumeSize } x { param: volumeSize, power: 2 } =
            // 64 x 4096 atlas). Drives NMRenderBackend's _NM_Resolution override so
            // NM_FragCoord recovers integer atlas-pixel -> voxel addressing. Absent ->
            // null (full-target screen resolution, the 2D-effect case).
            // GAP-005 grammar (noisemaker@fa83eeab): x/y offsets (default 0) and the
            // w/h aliases (upstream reads `spec.w ?? spec.width`); mirrored here so a
            // hand-authored graph and the live-DSL pass model agree.
            JsonValue viewport = p.Get("viewport");
            if (viewport != null && viewport.Kind == JsonKind.Object)
            {
                JsonValue vx = viewport.Get("x");
                JsonValue vy = viewport.Get("y");
                JsonValue vw = viewport.Get("w") ?? viewport.Get("width");
                JsonValue vh = viewport.Get("h") ?? viewport.Get("height");
                if (vx != null && vx.Kind != JsonKind.Null) pass.ViewportX = ParseDim(vx);
                if (vy != null && vy.Kind != JsonKind.Null) pass.ViewportY = ParseDim(vy);
                if (vw != null && vw.Kind != JsonKind.Null) pass.ViewportWidth = ParseDim(vw);
                if (vh != null && vh.Kind != JsonKind.Null) pass.ViewportHeight = ParseDim(vh);
            }

            JsonValue scoped = p.Get("scopedParams");
            if (scoped != null && scoped.Kind == JsonKind.Object)
            {
                pass.ScopedParams = new OrderedMap<string, string>();
                foreach (var kv in scoped.AsObject)
                    pass.ScopedParams.Add(kv.Key, kv.Value.AsString);
            }
            // JSON null / absent scopedParams -> leave null (schema: null when absent)

            return pass;
        }

        private static PassType ParsePassType(JsonValue p)
        {
            string t = GetString(p, "passType");
            if (t == null)
            {
                // reference effect passes omit a type; blit passes carry type:"render"
                // and the normalizer also sets passType. Fall back to func=="blit".
                string func = GetString(p, "func");
                return string.Equals(func, "blit", StringComparison.Ordinal)
                    ? PassType.Blit : PassType.Effect;
            }
            return string.Equals(t, "blit", StringComparison.Ordinal)
                ? PassType.Blit : PassType.Effect;
        }

        private static Repeat ParseRepeat(JsonValue r)
        {
            if (r == null || r.Kind == JsonKind.Null) return null;
            if (r.Kind == JsonKind.Number) return Repeat.FromCount((int)r.AsNumber);
            if (r.Kind == JsonKind.String) return Repeat.FromUniform(r.AsString);
            throw new FormatException("repeat must be a number or string");
        }

        private static UniformValue ParseUniformValue(JsonValue v)
        {
            switch (v.Kind)
            {
                case JsonKind.Null: return UniformValue.Null;
                case JsonKind.Bool: return UniformValue.Of(v.AsBool);
                case JsonKind.Number: return UniformValue.Of(v.AsNumber);
                case JsonKind.String: return UniformValue.Of(v.AsString);
                case JsonKind.Array:
                {
                    // vec2/3/4 or palette arrays: numeric arrays. If any element is
                    // non-numeric, fall back to preserving the raw object.
                    var arr = v.AsArray;
                    var nums = new List<double>(arr.Count);
                    bool allNumbers = true;
                    for (int i = 0; i < arr.Count; i++)
                    {
                        if (arr[i].Kind == JsonKind.Number) nums.Add(arr[i].AsNumber);
                        else { allNumbers = false; break; }
                    }
                    if (allNumbers) return UniformValue.Of(nums);
                    return UniformValue.OfObject(v);
                }
                case JsonKind.Object:
                    // automation config (Oscillator/Midi/Audio) or other structured
                    // value: preserve raw for the runtime UniformBinder.
                    return UniformValue.OfObject(v);
                default:
                    return UniformValue.Null;
            }
        }

        // ---- TextureSpec & Dim --------------------------------------------

        private static TextureSpec ParseTextureSpec(JsonValue s)
        {
            if (s.Kind != JsonKind.Object)
                throw new FormatException("texture spec must be an object");

            var spec = new TextureSpec
            {
                Width = ParseDim(s.Get("width")),
                Height = ParseDim(s.Get("height")),
                Is3D = GetBool(s, "is3D", false),
                Format = GetString(s, "format")   // null when absent (pipeline defaults)
            };
            // GAP-004 texture policies (noisemaker@2f47612c2904): carried as data.
            // Placement matches the Expander and extractTextureSpecs: Filter is
            // 3D-only ("nearest"/"linear"); Mipmaps/Persistent are 2D-only, null
            // when absent. (Upstream effect-validator.js enforces placement on
            // effect definitions; the loader keeps the same asymmetry so a
            // hand-authored out-of-place field is not parsed or re-emitted.)
            if (!spec.Is3D)
            {
                JsonValue mipmaps = s.Get("mipmaps");
                if (mipmaps != null && mipmaps.Kind == JsonKind.Bool)
                    spec.Mipmaps = mipmaps.AsBool;
                JsonValue persistent = s.Get("persistent");
                if (persistent != null && persistent.Kind == JsonKind.Bool)
                    spec.Persistent = persistent.AsBool;
            }
            if (spec.Is3D)
            {
                // Whitelist matches effect-validator.js TEXTURE_FILTERS.
                string filter = GetString(s, "filter");
                if (filter == "nearest" || filter == "linear") spec.Filter = filter;
            }
            JsonValue depth = s.Get("depth");
            if (depth != null && depth.Kind != JsonKind.Null)
                spec.Depth = ParseDim(depth);
            return spec;
        }

        // Dim variants per reference/03 §2.4 / reference/04 §9.
        public static Dim ParseDim(JsonValue d)
        {
            if (d == null || d.Kind == JsonKind.Null) return null;

            if (d.Kind == JsonKind.Number)
                return Dim.FromNumber(d.AsNumber);

            if (d.Kind == JsonKind.String)
            {
                string str = d.AsString;
                if (str == "screen" || str == "auto") return Dim.FromScreen(str);
                if (str.Length > 0 && str[str.Length - 1] == '%')
                {
                    // parseFloat semantics: numeric prefix before '%'.
                    string num = str.Substring(0, str.Length - 1);
                    return Dim.FromPercent(ParseDouble(num));
                }
                // Unknown string dim (e.g. "resolution"): preserve the literal for
                // byte-faithful re-emit; resolves to screenSize at runtime (reference parity).
                return Dim.FromScreen(str);
            }

            if (d.Kind == JsonKind.Object)
            {
                // Detection order mirrors resolveDimension: param, then screenDivide,
                // then scale.
                if (d.Has("param"))
                {
                    return Dim.FromParam(
                        d.Get("param").AsString,
                        GetNullableNumber(d, "paramDefault"),
                        GetNullableNumber(d, "multiply"),
                        GetNullableNumber(d, "power"),
                        GetNullableNumber(d, "default"),
                        GetBool(d, "inherit", false));
                }
                if (d.Has("screenDivide"))
                {
                    return Dim.FromScreenDivide(
                        d.Get("screenDivide").AsString,
                        GetNullableNumber(d, "default"));
                }
                if (d.Has("scale"))
                {
                    double? cmin = null, cmax = null;
                    JsonValue clamp = d.Get("clamp");
                    if (clamp != null && clamp.Kind == JsonKind.Object)
                    {
                        cmin = GetNullableNumber(clamp, "min");
                        cmax = GetNullableNumber(clamp, "max");
                    }
                    return Dim.FromScale(d.Get("scale").AsNumber, cmin, cmax);
                }
            }

            // Unrecognized -> screen fallback (matches resolveDimension step 7).
            return Dim.FromScreen();
        }

        // ---- Program ------------------------------------------------------

        private static Program ParseProgram(JsonValue p)
        {
            var prog = new Program { Raw = p };
            if (p.Kind != JsonKind.Object) return prog;

            JsonValue layout = p.Get("uniformLayout");
            if (layout != null && layout.Kind == JsonKind.Object)
            {
                foreach (var kv in layout.AsObject)
                {
                    JsonValue slot = kv.Value;
                    if (slot.Kind != JsonKind.Object) continue;
                    prog.UniformLayout.Add(kv.Key, new UniformSlot
                    {
                        Slot = (int)GetNumber(slot, "slot", 0),
                        Components = GetString(slot, "components")
                    });
                }
            }

            JsonValue defines = p.Get("defines");
            if (defines != null && defines.Kind == JsonKind.Object)
            {
                foreach (var kv in defines.AsObject)
                {
                    if (kv.Value.Kind == JsonKind.Number)
                        prog.Defines.Add(kv.Key, (int)kv.Value.AsNumber);
                }
            }

            return prog;
        }

        // ---- helpers ------------------------------------------------------

        private static void CopyStringMap(JsonValue obj, OrderedMap<string, string> into)
        {
            if (obj == null || obj.Kind != JsonKind.Object) return;
            foreach (var kv in obj.AsObject)
                into.Add(kv.Key, kv.Value.IsNull ? null : kv.Value.AsString);
        }

        private static string GetString(JsonValue obj, string key)
        {
            JsonValue v = obj.Get(key);
            if (v == null || v.Kind == JsonKind.Null) return null;
            return v.AsString;
        }

        // conditions (runIf/skipIf, reference 0ed489ec §4.9): { runIf: [{uniform, equals}],
        // skipIf: [...] } -> PassConditions. Null when the pass declares neither list.
        private static PassConditions ParseConditions(JsonValue conditions)
        {
            if (conditions == null || conditions.Kind != JsonKind.Object) return null;
            var runIf = ParseConditionList(conditions.Get("runIf"));
            var skipIf = ParseConditionList(conditions.Get("skipIf"));
            if (runIf == null && skipIf == null) return null;
            return new PassConditions { RunIf = runIf, SkipIf = skipIf };
        }

        private static System.Collections.Generic.List<PassCondition> ParseConditionList(JsonValue arr)
        {
            if (arr == null || arr.Kind != JsonKind.Array) return null;
            var list = new System.Collections.Generic.List<PassCondition>();
            foreach (JsonValue entry in arr.AsArray)
            {
                string uniform = GetString(entry, "uniform");
                JsonValue eq = entry.Get("equals");
                if (uniform == null || eq == null || eq.Kind != JsonKind.Number) continue;
                list.Add(new PassCondition { Uniform = uniform, EqualsValue = eq.AsNumber });
            }
            return list;
        }

        private static double GetNumber(JsonValue obj, string key, double fallback)
        {
            JsonValue v = obj.Get(key);
            return (v != null && v.Kind == JsonKind.Number) ? v.AsNumber : fallback;
        }

        private static bool TryParseNumberArray(JsonValue v, out double[] values)
        {
            values = null;
            if (v == null || v.Kind != JsonKind.Array) return false;
            var items = v.AsArray;
            if (items.Count == 0) return false;
            var result = new double[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                JsonValue elem = items[i];
                if (elem == null || elem.Kind != JsonKind.Number || !double.IsFinite(elem.AsNumber))
                    return false;
                result[i] = elem.AsNumber;
            }
            values = result;
            return true;
        }

        private static double? GetNullableNumber(JsonValue obj, string key)
        {
            JsonValue v = obj.Get(key);
            if (v == null || v.Kind != JsonKind.Number) return null;
            return v.AsNumber;
        }

        private static int? GetNullableInt(JsonValue obj, string key)
        {
            JsonValue v = obj.Get(key);
            if (v == null || v.Kind != JsonKind.Number) return null;
            return (int)v.AsNumber;
        }

        private static bool GetBool(JsonValue obj, string key, bool fallback)
        {
            JsonValue v = obj.Get(key);
            return (v != null && v.Kind == JsonKind.Bool) ? v.AsBool : fallback;
        }

        // blend truthiness (reference: `if (pass.blend) { additive }`). JS truthiness:
        // bool true, any non-empty array (["one","one"]), any non-empty string
        // ("One One"), or a non-zero number. null / absent / false / empty / 0 => false.
        public static bool IsTruthyBlend(JsonValue v)
        {
            if (v == null) return false;
            switch (v.Kind)
            {
                case JsonKind.Bool: return v.AsBool;
                case JsonKind.Array: return v.AsArray.Count > 0;
                case JsonKind.String: return !string.IsNullOrEmpty(v.AsString);
                case JsonKind.Number: return v.AsNumber != 0.0;
                default: return false;
            }
        }

        // GAP-005 (noisemaker@fa83eeab): JS truthiness for pass.clear — the
        // reference consumes it as `pass.clear ? 'clear' : 'load'` (webgpu.js),
        // so `false`, 0, "" and null/absent mean NO clear, while any array
        // (even empty) or object is truthy. Unlike IsTruthyBlend (whose
        // empty-array case predates this row), arrays are ALWAYS truthy here,
        // matching JavaScript semantics exactly.
        public static bool IsTruthy(JsonValue v)
        {
            if (v == null) return false;
            switch (v.Kind)
            {
                case JsonKind.Bool: return v.AsBool;
                case JsonKind.Number: return v.AsNumber != 0.0;
                case JsonKind.String: return v.AsString.Length > 0;
                case JsonKind.Array:
                case JsonKind.Object: return true;
                default: return false; // JSON null
            }
        }

        // Parse an explicit two-factor blend array ["src","dst"] into a string[2].
        // null for any non-array form (bool/string/number/absent) — those resolve to
        // additive ONE/ONE via the Blend bool. Strings are kept verbatim (the backend
        // normalizes case when routing the alpha shader pass).
        public static string[] ParseBlendFactors(JsonValue v)
        {
            if (v == null || v.Kind != JsonKind.Array) return null;
            var arr = v.AsArray;
            if (arr.Count != 2) return null;
            if (arr[0].Kind != JsonKind.String || arr[1].Kind != JsonKind.String) return null;
            return new[] { arr[0].AsString, arr[1].AsString };
        }

        private static double ParseDouble(string s)
        {
            return double.Parse(s,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
