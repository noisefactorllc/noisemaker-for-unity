// Legacy1xStore.cs — isolated immutable store for bundled legacy 1.x shader editions.
//
// Reads only unity/com.noisemaker.hlsl/Legacy1x/{editions.json,catalog.json,shaders.json}
// (never rolling Effects/ or Shaders/Effects/) and constructs an isolated EffectRegistry
// plus edition-specific native Unity shader asset mapping ("Noisemaker/Legacy1x/...") per
// resolved 1.x release so `shaders 1`, `shaders 1.0`, and `shaders 1.0.353` compile and
// resolve against authentic immutable 1.x definitions and native HLSL shader assets.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Noisemaker.Hlsl.Compiler.Graph;

namespace Noisemaker.Hlsl.Compiler
{
    public sealed class Legacy1xEdition
    {
        public string Version { get; }
        public string Tag { get; }
        public string Revision { get; }
        public string ContentDigest { get; }
        public EffectRegistry Registry { get; }
        public IReadOnlyDictionary<string, string> Shaders { get; }
        public IReadOnlyDictionary<string, string> ShaderAssets { get; }

        internal Legacy1xEdition(
            string version,
            string tag,
            string revision,
            string contentDigest,
            EffectRegistry registry,
            Dictionary<string, string> shaders,
            Dictionary<string, string> shaderAssets)
        {
            Version = version;
            Tag = tag;
            Revision = revision;
            ContentDigest = contentDigest;
            Registry = registry;
            Shaders = shaders;
            ShaderAssets = shaderAssets;
        }

        public bool TryGetShaderAssetName(string ns, string func, out string shaderAssetName)
        {
            shaderAssetName = null;
            if (string.IsNullOrEmpty(ns) || string.IsNullOrEmpty(func)) return false;
            return ShaderAssets.TryGetValue(ns + "/" + func, out shaderAssetName);
        }

        public string ResolveShaderAssetName(Pass pass)
        {
            if (pass == null)
                throw new ArgumentNullException(nameof(pass));
            if (pass.PassType == PassType.Blit || pass.Func == "blit")
                return "Noisemaker/Blit";
            if (TryGetShaderAssetName(pass.Namespace, pass.Func, out string shaderName))
                return shaderName;
            throw new InvalidOperationException(
                "ERR_MISSING_LEGACY_SHADER: bundled 1.x edition '" + Version +
                "' has no native shader asset for '" + pass.Namespace + "/" + pass.Func + "'");
        }
    }

    public sealed class Legacy1xStore
    {
        public const string RollingShaderPrefix = "Noisemaker/";
        public const string BlitShaderName = "Noisemaker/Blit";

        private readonly Dictionary<string, string> _lineMap =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Legacy1xEdition> _editions =
            new Dictionary<string, Legacy1xEdition>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Legacy1xStore> _cache =
            new Dictionary<string, Legacy1xStore>(StringComparer.Ordinal);

        public static Legacy1xStore LoadFromDirectory(string legacyRoot)
        {
            if (string.IsNullOrEmpty(legacyRoot))
                throw new InvalidOperationException("Legacy 1.x directory path is required");
            string full = Path.GetFullPath(legacyRoot);
            lock (_cache)
            {
                if (_cache.TryGetValue(full, out Legacy1xStore cached)) return cached;
            }
            string editionsPath = Path.Combine(full, "editions.json");
            string catalogPath = Path.Combine(full, "catalog.json");
            string shadersPath = Path.Combine(full, "shaders.json");
            if (!File.Exists(editionsPath) || !File.Exists(catalogPath) || !File.Exists(shadersPath))
                throw new InvalidOperationException("Legacy 1.x bundle is incomplete at " + full);

            JsonValue editionsDoc = JsonValue.Parse(File.ReadAllText(editionsPath));
            JsonValue catalogPool = JsonValue.Parse(File.ReadAllText(catalogPath));
            JsonValue shaderPool = JsonValue.Parse(File.ReadAllText(shadersPath));

            var store = new Legacy1xStore();
            JsonValue lineMap = editionsDoc.Get("lineMap");
            if (lineMap != null && lineMap.Kind == JsonKind.Object)
            {
                foreach (var kv in lineMap.AsObject)
                    if (kv.Value != null && kv.Value.Kind == JsonKind.String)
                        store._lineMap[kv.Key] = kv.Value.AsString;
            }

            JsonValue editionsObj = editionsDoc.Get("editions");
            if (editionsObj != null && editionsObj.Kind == JsonKind.Object)
            {
                foreach (var kv in editionsObj.AsObject)
                {
                    JsonValue rec = kv.Value;
                    if (rec == null || rec.Kind != JsonKind.Object) continue;
                    string version = rec.Get("version")?.AsString ?? kv.Key;
                    string tag = rec.Get("tag")?.AsString ?? "";
                    string revision = rec.Get("revision")?.AsString ?? "";
                    string contentDigest = rec.Get("contentDigest")?.AsString ?? "";

                    var reg = new EffectRegistry();
                    JsonValue effectsMap = rec.Get("effects");
                    if (effectsMap != null && effectsMap.Kind == JsonKind.Object)
                    {
                        foreach (var ekv in effectsMap.AsObject)
                        {
                            string defKey = ekv.Value?.AsString;
                            JsonValue def = defKey != null ? catalogPool.Get(defKey) : null;
                            if (def == null)
                                throw new InvalidOperationException(
                                    "Legacy 1.x edition " + version + " missing definition " + defKey + " for " + ekv.Key);
                            reg.Register(def);
                        }
                    }

                    var shaders = new Dictionary<string, string>(StringComparer.Ordinal);
                    JsonValue shadersMap = rec.Get("shaders");
                    if (shadersMap != null && shadersMap.Kind == JsonKind.Object)
                    {
                        foreach (var skv in shadersMap.AsObject)
                        {
                            string sKey = skv.Value?.AsString;
                            JsonValue src = sKey != null ? shaderPool.Get(sKey) : null;
                            if (src == null || src.Kind != JsonKind.String)
                                throw new InvalidOperationException(
                                    "Legacy 1.x edition " + version + " missing shader " + sKey + " for " + skv.Key);
                            shaders[skv.Key] = src.AsString;
                        }
                    }

                    var shaderAssets = new Dictionary<string, string>(StringComparer.Ordinal);
                    JsonValue assetsMap = rec.Get("shaderAssets");
                    if (assetsMap != null && assetsMap.Kind == JsonKind.Object)
                    {
                        foreach (var akv in assetsMap.AsObject)
                        {
                            string assetName = akv.Value?.AsString;
                            if (!string.IsNullOrEmpty(assetName))
                                shaderAssets[akv.Key] = assetName;
                        }
                    }

                    store._editions[version] = new Legacy1xEdition(
                        version, tag, revision, contentDigest, reg, shaders, shaderAssets);
                }
            }

            lock (_cache)
            {
                _cache[full] = store;
            }
            return store;
        }

        public static Legacy1xStore TryLoadForEffectsDirectory(string effectsRoot)
        {
            if (string.IsNullOrEmpty(effectsRoot)) return null;
            string packageRoot = Path.GetDirectoryName(Path.GetFullPath(effectsRoot));
            if (string.IsNullOrEmpty(packageRoot)) return null;
            string legacyRoot = Path.Combine(packageRoot, "Legacy1x");
            if (!Directory.Exists(legacyRoot)) return null;
            return LoadFromDirectory(legacyRoot);
        }

        // Probe standard Unity package roots (Packages/com.noisemaker.hlsl/Legacy1x and
        // ancestor directories of the loaded assembly) when a runtime caller passes only a
        // deserialized RenderGraph without an EffectRegistry.
        public static Legacy1xStore TryLoadDefaultPackageStore()
        {
            var candidates = new List<string>
            {
                Path.Combine("Packages", "com.noisemaker.hlsl", "Legacy1x"),
                Path.Combine("unity", "com.noisemaker.hlsl", "Legacy1x"),
            };
            string asmLoc = null;
            try { asmLoc = Assembly.GetExecutingAssembly().Location; }
            catch { asmLoc = null; }
            if (!string.IsNullOrEmpty(asmLoc))
            {
                string dir = Path.GetDirectoryName(asmLoc);
                for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
                {
                    candidates.Add(Path.Combine(dir, "Legacy1x"));
                    candidates.Add(Path.Combine(dir, "unity", "com.noisemaker.hlsl", "Legacy1x"));
                    candidates.Add(Path.Combine(dir, "Packages", "com.noisemaker.hlsl", "Legacy1x"));
                    dir = Path.GetDirectoryName(dir);
                }
            }
            foreach (string candidate in candidates)
            {
                if (!string.IsNullOrEmpty(candidate) && File.Exists(Path.Combine(candidate, "editions.json")))
                    return LoadFromDirectory(candidate);
            }
            return null;
        }

        // Resolve the Unity Shader.name for a pass under the active edition (or rolling 2.x).
        // Never falls back to rolling "Noisemaker/<ns>/<func>" when an edition is requested.
        public static string ShaderNameForPass(Pass pass, Legacy1xEdition legacyEdition = null, string shadersEdition = null)
        {
            if (pass == null)
                throw new ArgumentNullException(nameof(pass));
            if (pass.PassType == PassType.Blit || pass.Func == "blit")
                return BlitShaderName;
            if (pass.Namespace != "user" && (!string.IsNullOrEmpty(shadersEdition) || legacyEdition != null))
            {
                if (legacyEdition == null)
                    throw new InvalidOperationException(
                        "ERR_UNSUPPORTED_SHADERS_EDITION: legacy shader edition '" + shadersEdition +
                        "' requires a resolved Legacy1xEdition supply");
                return legacyEdition.ResolveShaderAssetName(pass);
            }
            return RollingShaderPrefix + pass.Namespace + "/" + pass.Func;
        }

        // Edition-qualified cache key so 1.x editions and rolling 2.x never share cache entries.
        public static string ShaderCacheKey(Pass pass, Legacy1xEdition legacyEdition = null, string shadersEdition = null)
        {
            string editionKey = legacyEdition != null
                ? legacyEdition.Version
                : (!string.IsNullOrEmpty(shadersEdition) ? shadersEdition : "2.x");
            return editionKey + "|" + ShaderNameForPass(pass, legacyEdition, shadersEdition);
        }

        public string ResolveEditionVersion(string requested)
        {
            if (string.IsNullOrEmpty(requested) || !_lineMap.TryGetValue(requested, out string mapped))
                throw new InvalidOperationException("Legacy shader edition '" + requested + "' is not bundled");
            if (!_editions.ContainsKey(mapped))
                throw new InvalidOperationException("Legacy shader edition '" + requested + "' mapped to missing release '" + mapped + "'");
            return mapped;
        }

        public Legacy1xEdition ResolveEdition(string requested)
        {
            string version = ResolveEditionVersion(requested);
            return _editions[version];
        }

        public ICollection<string> AvailableEditions => _editions.Keys;
    }
}
