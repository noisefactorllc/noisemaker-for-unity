// EffectRegistry.cs — loads effect definitions and exposes the op/spec/starter/namespace
// tables the Validator and Expander need (reference/02 §10, reference/03 §3,
// reference/04 §2 registry).
//
// The runtime ships effect definitions as JSON under
//   unity/com.noisemaker.hlsl/Effects/<ns>/<effect>.json
// converted from shaders/effects/<ns>/<effect>/definition.js (PORTING-GUIDE §3 item 3:
// "name/namespace/func/globals/passes/textures"). This class:
//   1. Holds the EffectDefinition (the structured fields the Expander reads, reference/03 §3).
//   2. Derives the op `spec.args` list the Validator consumes (reference/02 §5.5),
//      mirroring canvas.js registerEffectWithRuntime EXACTLY:
//        - args is an ORDERED list over Object.entries(globals) (insertion order).
//        - type 'vec4' is rewritten to 'color' (the only type rewrite).
//        - enumPath = spec.enum || spec.enumPath; when spec.choices and no enumPath,
//          enumPath := "<ns>.<func>.<key>" and the choices are registered as enums.
//        - {name,type,default,enum,enumPath,min,max,uniform,choices} carried verbatim.
//   3. Tracks valid namespaces (for `search` validation) and starter ops (manifest flag).
//   4. Registers param aliases / effect aliases / choice enums.
//
// getEffect(name) returns the definition for the FULLY-QUALIFIED op name ("<ns>.<func>")
// AND the bare func, matching the reference registry's multi-key registration
// (canvas.js registerEffectWithRuntime registers func, ns.func, ns/name, ns.name).
//
// Pure C#, no UnityEngine. Uses the Graph-namespace JSON reader for parsing.

using System;
using System.Collections.Generic;
using System.IO;
using Noisemaker.Hlsl.Compiler.Graph;

namespace Noisemaker.Hlsl.Compiler
{
    // The op param spec the Validator iterates (spec.args[i]); reference/02 §5.5 ParamDef.
    public sealed class ParamDef
    {
        public string Name { get; set; }     // DSL parameter name (THE key in compiled args)
        public string Type { get; set; }     // float|int|surface|color|vec3|vec4|boolean|member|volume|geometry|string|...
        public JsonValue Default { get; set; } // default value (may be number/string/array/bool/null)
        public bool HasMin { get; set; }
        public double Min { get; set; }
        public bool HasMax { get; set; }
        public double Max { get; set; }
        public string Uniform { get; set; }   // GPU uniform name (NOT the args key — reference/02 H9)
        public string Enum { get; set; }       // enum prefix
        public string EnumPath { get; set; }   // enum prefix (takes precedence form)
        public OrderedMap<string, double> Choices { get; set; } // inline named choices, null if none
        public string DefaultFrom { get; set; } // fallback param (by DSL name)
    }

    public sealed class OpSpec
    {
        public string Name { get; set; }                 // bare func
        public string OpName { get; set; }                // "<ns>.<func>"
        public List<ParamDef> Args { get; set; } = new List<ParamDef>();
        public EffectDefinition Effect { get; set; }      // back-reference for the Expander
        public Dictionary<string, string> ParamAliases { get; } = new Dictionary<string, string>();
    }

    // The structured effect fields the Expander consumes (reference/03 §3). Raw JSON is
    // kept so passes/textures/globals can be read with their exact insertion order.
    public sealed class EffectDefinition
    {
        public string Name { get; set; }
        public string Namespace { get; set; }
        public string Func { get; set; }
        public bool Starter { get; set; }
        public JsonValue Globals { get; set; }       // { paramName: GlobalDef }  (ordered object)
        public JsonValue Passes { get; set; }         // [ PassDef ]
        public JsonValue Textures { get; set; }        // { texName: TextureSpec }
        public JsonValue Textures3d { get; set; }
        public JsonValue Shaders { get; set; }         // { progName: ShaderSource } (optional)
        public JsonValue UniformLayout { get; set; }
        public JsonValue UniformLayouts { get; set; }
        public string ExternalTexture { get; set; }
        public string ExternalMesh { get; set; }
        public string OutputTex { get; set; }
        public string OutputTex3d { get; set; }
        public string OutputGeo { get; set; }
        public string OutputXyz { get; set; }
        public string OutputVel { get; set; }
        public string OutputRgba { get; set; }
        public JsonValue CooperatingGroups { get; set; }
        public string Tiling { get; set; }
        public string LoopLevel { get; set; }
        public string Format { get; set; }
        public JsonValue Raw { get; set; }
    }

    public sealed class EffectRegistry
    {
        // op name -> spec. Keyed by both "<ns>.<func>" and bare "<func>" (reference parity).
        private readonly Dictionary<string, OpSpec> _ops = new Dictionary<string, OpSpec>();
        private readonly Dictionary<string, EffectDefinition> _effects =
            new Dictionary<string, EffectDefinition>();

        // Starter op names (bare AND namespaced), reference/02 §9 STARTER_OPS.
        private readonly HashSet<string> _starterOps = new HashSet<string>();

        // Curated valid namespaces for `search` validation (reference/01 §3.2;
        // shaders/src/runtime/tags.js VALID_NAMESPACES / _builtinDescriptors). This is
        // FIXED bootstrap metadata — NOT derived from which effects happen to be loaded.
        // `io` and `user` carry no effects but ARE valid search namespaces (the blaster
        // corpus searches `user`); deriving from loaded effects wrongly rejected them.
        private static readonly string[] BuiltinNamespaces =
        {
            "io", "classicNoisedeck", "synth", "mixer", "filter",
            "render", "points", "synth3d", "filter3d", "user"
        };
        // Valid namespace ids for `search` validation (reference/01 §3.2).
        private readonly HashSet<string> _namespaces = new HashSet<string>(BuiltinNamespaces);

        // Deprecated effect aliases (reference/01 §8.4): "<ns>.<func>" -> replacement name.
        private readonly Dictionary<string, string> _effectAliases = new Dictionary<string, string>();
        private static readonly HashSet<string> BundledAudioEffectKeys =
            new HashSet<string> { "synth.scope", "synth.spectrum" };

        public IReadOnlyCollection<string> Namespaces { get { return _namespaces; } }

        // --- public API -----------------------------------------------------

        public bool IsValidNamespace(string ns) { return _namespaces.Contains(ns); }

        public OpSpec GetOp(string opName)
        {
            OpSpec s;
            return _ops.TryGetValue(opName, out s) ? s : null;
        }

        public EffectDefinition GetEffect(string name)
        {
            EffectDefinition d;
            return _effects.TryGetValue(name, out d) ? d : null;
        }

        public bool EffectHasTag(string name, string tag)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(tag)) return false;
            EffectDefinition effect = GetEffect(name);
            JsonValue tags = effect != null && effect.Raw != null
                ? effect.Raw.Get("tags") : null;
            if (tags == null || tags.Kind != JsonKind.Array) return false;
            foreach (JsonValue value in tags.AsArray)
                if (value.Kind == JsonKind.String && value.AsString == tag) return true;
            return false;
        }

        internal static bool BundledEffectHasTag(string name, string tag)
        {
            return tag == "audio" && !string.IsNullOrEmpty(name) &&
                BundledAudioEffectKeys.Contains(name);
        }

        // reference/02 §9 isStarterOp.
        public bool IsStarterOp(string name)
        {
            if (name == null) return false;
            if (name == "particles" || name == "render.particles") return false; // hard override
            if (_starterOps.Contains(name)) return true;
            string[] parts = name.Split('.');
            if (parts.Length > 1)
            {
                string canonical = parts[parts.Length - 1];
                if (_starterOps.Contains(canonical))
                {
                    foreach (string op in _starterOps)
                        if (op.EndsWith("." + canonical, StringComparison.Ordinal)) return false;
                    return true;
                }
            }
            return false;
        }

        // reference/01 §8.4 checkEffectAlias.
        public string CheckEffectAlias(string opName)
        {
            string newName;
            if (!_effectAliases.TryGetValue(opName, out newName)) return null;
            string oldName = opName.Contains(".")
                ? opName.Substring(opName.LastIndexOf('.') + 1) : opName;
            return "effect '" + oldName + "' is deprecated, use '" + newName +
                   "' instead.";
        }

        // --- loading --------------------------------------------------------

        public string SourceDirectory { get; private set; }

        // Load every Effects/<ns>/<effect>.json under a root directory and register it.
        // TODO(verify): no Unity here — exercise once the JSON definitions are shipped.
        public static EffectRegistry LoadFromDirectory(string effectsRoot)
        {
            var reg = new EffectRegistry { SourceDirectory = effectsRoot };
            if (!Directory.Exists(effectsRoot)) return reg;
            string[] files = Directory.GetFiles(effectsRoot, "*.json", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.Ordinal); // deterministic registration order
            foreach (string file in files)
            {
                string text = File.ReadAllText(file);
                JsonValue json = JsonValue.Parse(text);
                reg.Register(json);
            }
            return reg;
        }

        // Return a per-compile copy with caller-registered user.* effects overlaid without
        // mutating either `this` (e.g. a cached immutable legacy 1.x registry) or `callerRegistry`.
        public EffectRegistry WithUserOverlay(EffectRegistry callerRegistry)
        {
            if (callerRegistry == null || ReferenceEquals(callerRegistry, this)) return this;
            var userDefs = new List<JsonValue>();
            var seen = new HashSet<EffectDefinition>();
            foreach (var kv in callerRegistry._effects)
            {
                EffectDefinition eff = kv.Value;
                if (eff == null || !seen.Add(eff)) continue;
                bool isUser = eff.Namespace == "user"
                    || kv.Key.StartsWith("user.", StringComparison.Ordinal)
                    || kv.Key.StartsWith("user/", StringComparison.Ordinal);
                if (!isUser || eff.Raw == null || eff.Raw.Kind != JsonKind.Object) continue;
                if (string.IsNullOrEmpty(eff.Namespace))
                {
                    var normalized = new OrderedMap<string, JsonValue>();
                    foreach (var f in eff.Raw.AsObject) normalized.Add(f.Key, f.Value);
                    normalized["namespace"] = JsonValue.Of("user");
                    userDefs.Add(JsonValue.Of(normalized));
                }
                else
                {
                    userDefs.Add(eff.Raw);
                }
            }
            if (userDefs.Count == 0) return this;
            var copy = new EffectRegistry { SourceDirectory = SourceDirectory };
            foreach (var kv in _ops) copy._ops[kv.Key] = kv.Value;
            foreach (var kv in _effects) copy._effects[kv.Key] = kv.Value;
            foreach (string s in _starterOps) copy._starterOps.Add(s);
            foreach (string ns in _namespaces) copy._namespaces.Add(ns);
            foreach (var kv in _effectAliases) copy._effectAliases[kv.Key] = kv.Value;
            foreach (JsonValue def in userDefs) copy.Register(def);
            return copy;
        }

        // Register a single effect-definition JSON object.
        public void Register(JsonValue def)
        {
            if (def == null || def.Kind != JsonKind.Object) return;
            ValidatePortableEnvelope(def);
            var paramAliases = def.Has("paramAliases") ? def.Get("paramAliases").AsObject : null;
            JsonValue normalizedPasses = NormalizePasses(def.Get("passes"));

            var e = new EffectDefinition
            {
                Name = Str(def, "name"),
                Namespace = Str(def, "namespace"),
                Func = Str(def, "func"),
                Starter = DeriveStarter(def, normalizedPasses),
                Globals = def.Get("globals"),
                Passes = normalizedPasses,
                Textures = def.Get("textures"),
                Textures3d = def.Get("textures3d"),
                Shaders = def.Get("shaders"),
                UniformLayout = def.Get("uniformLayout"),
                UniformLayouts = def.Get("uniformLayouts"),
                ExternalTexture = Str(def, "externalTexture"),
                ExternalMesh = Str(def, "externalMesh"),
                OutputTex = Str(def, "outputTex"),
                OutputTex3d = Str(def, "outputTex3d"),
                OutputGeo = Str(def, "outputGeo"),
                OutputXyz = Str(def, "outputXyz"),
                OutputVel = Str(def, "outputVel"),
                OutputRgba = Str(def, "outputRgba"),
                CooperatingGroups = def.Get("cooperatingGroups"),
                Tiling = Str(def, "tiling"),
                LoopLevel = Str(def, "loopLevel"),
                Format = Str(def, "format"),
                Raw = def
            };

            string ns = e.Namespace;
            string func = e.Func;
            if (string.IsNullOrEmpty(func)) return;
            if (!string.IsNullOrEmpty(ns)) _namespaces.Add(ns);

            // Multi-key effect registration (canvas.js registerEffectWithRuntime).
            _effects[func] = e;
            if (!string.IsNullOrEmpty(ns))
            {
                _effects[ns + "." + func] = e;
                _effects[ns + "." + e.Name] = e;
            }

            // Build the op spec exactly like registerEffectWithRuntime.
            var spec = new OpSpec { Name = func, OpName = ns + "." + func, Effect = e };
            if (paramAliases != null)
            {
                foreach (var alias in paramAliases)
                {
                    spec.ParamAliases[alias.Key] = alias.Value.AsString;
                }
            }
            if (e.Globals != null && e.Globals.Kind == JsonKind.Object)
            {
                foreach (var kv in e.Globals.AsObject)
                {
                    string key = kv.Key;
                    JsonValue g = kv.Value;
                    string type = Str(g, "type");
                    // enumPath = spec.enum || spec.enumPath
                    string enumPath = Str(g, "enum");
                    if (enumPath == null) enumPath = Str(g, "enumPath");

                    OrderedMap<string, double> choices = ParseChoices(g.Get("choices"));
                    if (choices != null && choices.Count > 0 && enumPath == null && ns != null)
                    {
                        // choices with no explicit enum: synthesize an enum path and
                        // register the choices as enums (canvas.js parity).
                        enumPath = ns + "." + func + "." + key;
                        foreach (var c in choices)
                            Enums.RegisterChoice(new[] { ns, func, key, c.Key }, c.Value);
                    }

                    var pd = new ParamDef
                    {
                        Name = key,
                        // vec4 -> color is the ONLY type rewrite.
                        Type = (type == "vec4") ? "color" : type,
                        Default = g.Get("default"),
                        Uniform = Str(g, "uniform"),
                        Enum = enumPath,
                        EnumPath = enumPath,
                        Choices = choices,
                        DefaultFrom = Str(g, "defaultFrom")
                    };
                    double? mn = Num(g, "min");
                    double? mx = Num(g, "max");
                    if (mn.HasValue) { pd.HasMin = true; pd.Min = mn.Value; }
                    if (mx.HasValue) { pd.HasMax = true; pd.Max = mx.Value; }
                    spec.Args.Add(pd);
                }
            }

            if (ns != null)
            {
                _ops[ns + "." + func] = spec;
                if (!_ops.ContainsKey(func)) _ops[func] = spec; // bare resolution fallback
            }
            else
            {
                _ops[func] = spec;
            }

            // Starter flag (manifest-driven, reference/02 §9): register bare + namespaced.
            if (e.Starter)
            {
                _starterOps.Add(func);
                if (ns != null) _starterOps.Add(ns + "." + func);
            }

            // deprecatedBy + hidden -> effect alias (reference/01 §8.4).
            string deprecatedBy = Str(def, "deprecatedBy");
            if (Bool(def, "hidden") && deprecatedBy != null && ns != null)
                _effectAliases[ns + "." + func] = deprecatedBy;
        }

        // --- helpers --------------------------------------------------------

        private static OrderedMap<string, double> ParseChoices(JsonValue choices)
        {
            if (choices == null || choices.Kind != JsonKind.Object) return null;
            var map = new OrderedMap<string, double>();
            foreach (var kv in choices.AsObject)
            {
                // reference skips keys ending ':' (UI separators). Numeric values only.
                if (kv.Key.EndsWith(":", StringComparison.Ordinal)) continue;
                if (kv.Value.Kind == JsonKind.Number) map.Add(kv.Key, kv.Value.AsNumber);
            }
            return map;
        }

        // Pipeline inputs whose presence makes an effect a non-starter (reference
        // scripts/generate-shader-manifest.mjs PIPELINE_INPUTS + agent surfaces).
        private static readonly HashSet<string> PipelineInputs = new HashSet<string>
        {
            "inputTex", "inputTex3d", "inputXyz", "inputVel", "inputRgba",
            "o0", "o1", "o2", "o3", "o4", "o5", "o6", "o7",
            "global_xyz0", "global_vel0", "global_rgba0"
        };

        // Starter detection — mirrors the LIVE reference runtime, canvas.js
        // isStarterEffect() (the path registerStarterOpForEffect() feeds into
        // registerStarterOps, and which tools/export-graph.mjs reproduces for the
        // golden). An effect is a starter (can begin a chain with no upstream input)
        // iff NONE of its pass `inputs` VALUES is a pipeline input; a pass-less
        // effect is a starter. The reference runtime ignores the definition's
        // explicit `starter` boolean AND does not consider surface-typed globals
        // here — so neither do we. (Honoring the explicit flag previously demoted
        // mixer/channelCombine, whose rTex/gTex/bTex surface globals are supplied as
        // explicit read() args, to a non-starter, breaking `channelCombine(...).
        // write(o3)` with S005 even though the demo/golden compile it fine.)
        // Fail closed on unsupported Portable Effect format/version envelopes.
        public static void ValidatePortableEnvelope(JsonValue def)
        {
            if (def == null || def.Kind != JsonKind.Object) return;
            JsonValue fmt = def.Get("format");
            JsonValue ver = def.Get("version");
            if (fmt != null)
            {
                if (fmt.Kind != JsonKind.String || fmt.AsString != "noisemaker-portable-effect")
                    throw new InvalidOperationException("Unsupported portable effect format: expected 'noisemaker-portable-effect'");
                if (ver == null || ver.Kind != JsonKind.Number || ver.AsNumber != 2.0)
                    throw new InvalidOperationException("Unsupported portable effect version: expected 2");
            }
            // Legacy non-portable definitions omit `format` and remain accepted regardless of `version`.
            JsonValue tiling = def.Get("tiling");
            if (tiling != null && tiling.Kind != JsonKind.Null)
            {
                if (tiling.Kind != JsonKind.String ||
                    (tiling.AsString != "exact" && tiling.AsString != "approximate" && tiling.AsString != "none"))
                    throw new InvalidOperationException("Invalid tiling: expected 'exact', 'approximate', or 'none'");
            }
            JsonValue loopLevel = def.Get("loopLevel");
            if (loopLevel != null && loopLevel.Kind != JsonKind.Null)
            {
                if (loopLevel.Kind != JsonKind.String ||
                    (loopLevel.AsString != "exact" && loopLevel.AsString != "approximate" && loopLevel.AsString != "none"))
                    throw new InvalidOperationException("Invalid loopLevel: expected 'exact', 'approximate', or 'none'");
            }
            JsonValue cg = def.Get("cooperatingGroups");
            if (cg != null && cg.Kind != JsonKind.Null)
            {
                if (cg.Kind != JsonKind.Array)
                    throw new InvalidOperationException("Invalid cooperatingGroups: expected array");
                foreach (JsonValue entry in cg.AsArray)
                {
                    if (entry == null || entry.Kind != JsonKind.Object)
                        throw new InvalidOperationException("Invalid cooperatingGroups entry: expected object");
                    string grp = Str(entry, "group");
                    string role = Str(entry, "role");
                    JsonValue res = entry.Get("resources");
                    if (string.IsNullOrEmpty(grp) || string.IsNullOrEmpty(role) || res == null || res.Kind != JsonKind.Object)
                        throw new InvalidOperationException("Invalid cooperatingGroups entry: group, role, and resources object required");
                }
            }
        }

        private static JsonValue NormalizePasses(JsonValue passes)
        {
            if (passes == null || passes.Kind != JsonKind.Object) return passes;
            var list = new List<JsonValue>();
            foreach (var kv in passes.AsObject)
            {
                if (kv.Value == null || kv.Value.Kind != JsonKind.Object) continue;
                var map = new OrderedMap<string, JsonValue>();
                if (!kv.Value.Has("name")) map.Add("name", JsonValue.Of(kv.Key));
                foreach (var f in kv.Value.AsObject) map.Add(f.Key, f.Value);
                list.Add(JsonValue.Of(map));
            }
            return JsonValue.Of(list);
        }

        private static bool DeriveStarter(JsonValue def, JsonValue normalizedPasses)
        {
            return !ReadsPipelineInput(normalizedPasses);
        }

        private static bool ReadsPipelineInput(JsonValue passes)
        {
            // No passes => starter (reference isStarterEffect: passes.length === 0).
            if (passes == null || passes.Kind != JsonKind.Array) return false;
            foreach (JsonValue p in passes.AsArray)
            {
                if (p == null || p.Kind != JsonKind.Object) continue;
                JsonValue inputs = p.Get("inputs");
                if (inputs == null || inputs.Kind != JsonKind.Object) continue;
                foreach (var kv in inputs.AsObject)
                {
                    // Reference checks input VALUES only (not keys), not surface globals.
                    JsonValue v = kv.Value;
                    if (v != null && v.Kind == JsonKind.String && PipelineInputs.Contains(v.AsString))
                        return true;
                }
            }
            return false;
        }

        private static string Str(JsonValue obj, string key)
        {
            JsonValue v = obj.Get(key);
            if (v == null || v.Kind != JsonKind.String) return null;
            return v.AsString;
        }
        private static bool Bool(JsonValue obj, string key)
        {
            JsonValue v = obj.Get(key);
            return v != null && v.Kind == JsonKind.Bool && v.AsBool;
        }
        private static double? Num(JsonValue obj, string key)
        {
            JsonValue v = obj.Get(key);
            if (v == null || v.Kind != JsonKind.Number) return null;
            return v.AsNumber;
        }
    }
}
