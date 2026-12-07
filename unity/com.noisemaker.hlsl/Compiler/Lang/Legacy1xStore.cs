// Legacy1xStore.cs — isolated immutable store for bundled legacy 1.x shader editions.
//
// Reads only unity/com.noisemaker.hlsl/Legacy1x/{editions.json,catalog.json,shaders.json}
// (never rolling Effects/ or Shaders/) and constructs an isolated EffectRegistry per
// resolved 1.x release so `shaders 1`, `shaders 1.0`, and `shaders 1.0.353` compile
// against authentic 1.x definitions and shader sources without mutating 2.x state.

using System;
using System.Collections.Generic;
using System.IO;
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

        internal Legacy1xEdition(
            string version,
            string tag,
            string revision,
            string contentDigest,
            EffectRegistry registry,
            Dictionary<string, string> shaders)
        {
            Version = version;
            Tag = tag;
            Revision = revision;
            ContentDigest = contentDigest;
            Registry = registry;
            Shaders = shaders;
        }
    }

    public sealed class Legacy1xStore
    {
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

                    store._editions[version] = new Legacy1xEdition(
                        version, tag, revision, contentDigest, reg, shaders);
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
