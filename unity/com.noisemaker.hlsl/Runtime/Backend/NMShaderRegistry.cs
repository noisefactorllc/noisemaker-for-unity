// NMShaderRegistry.cs — resolves a normalized graph Pass to a Unity Shader +
// pass index. Render-pipeline-agnostic (only uses UnityEngine.Shader).
//
// Reference: GRAPH-JSON-SCHEMA.md ("## Pass") — a pass carries (namespace, func)
// which map to a Unity Shader named "Noisemaker/<namespace>/<func>" (see
// NMBlit.shader => "Noisemaker/Blit", Solid.shader => "Noisemaker/synth/solid").
// progName selects WHICH pass within that multi-pass Shader (e.g. blur H vs V).
//
// Pass-index resolution strategy (in order):
//   1. If the SubShader pass carries a tag "NMProg" == progName -> that pass index
//      (FindPassTagValue). This is the explicit, authored mapping.
//   2. Else fall back to pass NAME == progName (Shader.FindPassName style; we scan
//      via FindPassTagValue against the "Name" using ShaderData is editor-only, so
//      at runtime we cache a name->index from a build-time convention: a single-pass
//      effect resolves to index 0).
//   3. Else index 0 (single-pass effects).
//
// Blit passes (PassType.Blit / func=="blit") resolve to the shared "Noisemaker/Blit".
//
// Caching: (shaderName) -> Shader and (shaderName,progName) -> int pass index, so
// no per-frame Shader.Find / string work. No per-frame allocations after warmup.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Noisemaker.Hlsl.Compiler;
using Noisemaker.Hlsl.Compiler.Graph;
using PassType = Noisemaker.Hlsl.Compiler.Graph.PassType; // disambiguate vs UnityEngine.Rendering.PassType

namespace Noisemaker.Hlsl
{
    public sealed class NMShaderRegistry
    {
        public const string ShaderPrefix = "Noisemaker/";
        public const string BlitShaderName = "Noisemaker/Blit";
        // Tag that an authored multi-pass shader sets per Pass to name its program.
        // e.g.  Tags { "NMProg" = "blurH" }  on the first pass.
        public const string ProgTag = "NMProg";

        private readonly string _shadersEdition;
        private readonly Legacy1xEdition _legacyEdition;

        // Edition-qualified cache keys (Legacy1xStore.ShaderCacheKey) prevent
        // rolling 2.x and bundled 1.x editions from aliasing shaders or materials.
        private readonly Dictionary<string, Shader> _shaders =
            new Dictionary<string, Shader>(System.StringComparer.Ordinal);
        // key = edition + "|" + shaderName + "|" + progName  ->  pass index
        private readonly Dictionary<string, int> _passIndex =
            new Dictionary<string, int>(System.StringComparer.Ordinal);
        // Reusable Material per edition + shader and, for synth/noise, per type keyword.
        // Distinct materials preserve variants across deferred CommandBuffer draws.
        private readonly Dictionary<string, Material> _materials =
            new Dictionary<string, Material>(System.StringComparer.Ordinal);

        public string ShadersEdition => _shadersEdition;

        public NMShaderRegistry(string shadersEdition = null, Legacy1xEdition legacyEdition = null)
        {
            if (!string.IsNullOrEmpty(shadersEdition) && legacyEdition == null)
                throw new System.InvalidOperationException(
                    "ERR_UNSUPPORTED_SHADERS_EDITION: legacy shader edition '" + shadersEdition +
                    "' requires a resolved Legacy1xEdition supply");
            _shadersEdition = legacyEdition != null ? legacyEdition.Version : shadersEdition;
            _legacyEdition = legacyEdition;
        }

        public static NMShaderRegistry ForGraph(
            RenderGraph graph,
            EffectRegistry effectRegistry = null,
            Legacy1xStore legacyStore = null)
        {
            if (graph == null || !graph.IsLegacy1x)
                return new NMShaderRegistry();

            string requested = !string.IsNullOrEmpty(graph.ShadersEdition) ? graph.ShadersEdition : graph.Shaders;
            Legacy1xStore store = legacyStore
                ?? Legacy1xStore.TryLoadForEffectsDirectory(effectRegistry?.SourceDirectory)
                ?? Legacy1xStore.TryLoadDefaultPackageStore();
            if (store == null)
                throw new System.InvalidOperationException(
                    "ERR_UNSUPPORTED_SHADERS_EDITION: legacy 1.x store is unavailable for shaders edition '" +
                    requested + "'");
            Legacy1xEdition edition = store.ResolveEdition(requested);
            return new NMShaderRegistry(edition.Version, edition);
        }

        // The shader-pass selector (program basename) for a graph Pass. Normally
        // pass.ProgName, but blend state is fixed-function/baked in the .shader in this
        // port (the runtime never sets GPU blend), so a per-pass premultiplied-OVER
        // blend (src=ONE, dst=ONE_MINUS_SRC_ALPHA — the alpha-mode deposit) must route
        // to a DISTINCT shader pass that declares `Blend One OneMinusSrcAlpha`. By
        // convention that pass is named "<progName>_alpha". Additive blends
        // (bool true, or ["one","one"]) keep the plain progName (Blend One One pass).
        public static string ShaderProgForPass(Pass pass)
        {
            string prog = pass.ProgName;
            if (string.IsNullOrEmpty(prog)) return prog;
            if (IsPremultipliedOverBlend(pass.BlendFactors))
                return prog + "_alpha";
            return prog;
        }

        // True for the [ONE, ONE_MINUS_SRC_ALPHA] factor pair (case-insensitive;
        // accepts "ONE_MINUS_SRC_ALPHA"/"one_minus_src_alpha"/"oneMinusSrcAlpha").
        private static bool IsPremultipliedOverBlend(string[] factors)
        {
            if (factors == null || factors.Length != 2) return false;
            string src = factors[0];
            string dst = factors[1];
            if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(dst)) return false;
            bool srcOne = string.Equals(src, "ONE", System.StringComparison.OrdinalIgnoreCase);
            string dstNorm = dst.Replace("_", "").Replace("-", "");
            bool dstOMSA = string.Equals(dstNorm, "ONEMINUSSRCALPHA",
                System.StringComparison.OrdinalIgnoreCase);
            return srcOne && dstOMSA;
        }

        // Shader name for a pass. Blit passes share the single blit shader.
        public static string ShaderNameForPass(Pass pass, Legacy1xEdition legacyEdition = null, string shadersEdition = null)
        {
            return Legacy1xStore.ShaderNameForPass(pass, legacyEdition, shadersEdition);
        }

        // Instance shader name using this registry's active edition (never falls back to rolling
        // "Noisemaker/<ns>/<func>" when an edition is active).
        public string ResolveShaderName(Pass pass)
        {
            return Legacy1xStore.ShaderNameForPass(pass, _legacyEdition, _shadersEdition);
        }

        // Edition-qualified cache key for a pass.
        public string ResolveCacheKey(Pass pass)
        {
            return Legacy1xStore.ShaderCacheKey(pass, _legacyEdition, _shadersEdition);
        }

        // Optional external name->Shader resolver, checked BEFORE Shader.Find.
        // In editor batchmode Shader.Find cannot see package shaders that are not
        // always-included; the editor parity runner sets this to an AssetDatabase-
        // backed map. In a player build, add the shaders to "Always Included Shaders"
        // (or a Resources folder) so Shader.Find resolves them and this stays null.
        public static System.Func<string, Shader> ExternalResolver;

        // Resolve (and cache) the Shader for a pass. Returns null if not found
        // (the pipeline logs a clear error / throws in ValidatePrograms).
        public Shader ResolveShader(Pass pass)
        {
            string name = ResolveShaderName(pass);
            string cacheKey = ResolveCacheKey(pass);
            Shader sh;
            if (_shaders.TryGetValue(cacheKey, out sh)) return sh;
            sh = ExternalResolver != null ? ExternalResolver(name) : null;
            if (sh == null) sh = Shader.Find(name);
            _shaders[cacheKey] = sh; // cache even nulls to avoid repeated Find
            return sh;
        }

        // Reusable Material wrapping the pass's shader. Built once per edition+shader.
        public Material ResolveMaterial(Pass pass)
        {
            string cacheKey = ResolveCacheKey(pass);
            int noiseType = -1;
            if (pass.Namespace == "synth" && pass.Func == "noise")
            {
                if (!pass.Defines.TryGetValue("NOISE_TYPE", out noiseType)) noiseType = 10;
                if (noiseType < 0 || (noiseType > 6 && noiseType != 10 && noiseType != 11))
                    noiseType = -1;
            }
            string materialKey = noiseType >= 0 ? cacheKey + "|type=" + noiseType : cacheKey;
            Material m;
            if (_materials.TryGetValue(materialKey, out m) && m != null) return m;
            Shader sh = ResolveShader(pass);
            if (sh == null) return null;
            m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            if (noiseType >= 0) m.EnableKeyword("NM_NOISE_TYPE_" + noiseType);
            _materials[materialKey] = m;
            return m;
        }

        // Resolve the pass index within the shader for pass.ProgName.
        // CommandBuffer.DrawProcedural / Blit take an int shaderPass.
        public int ResolvePassIndex(Pass pass)
        {
            string prog = ShaderProgForPass(pass);
            if (string.IsNullOrEmpty(prog)) return 0;
            Material mat = ResolveMaterial(pass);
            if (mat == null) return 0;

            string key = ResolveCacheKey(pass) + "|" + prog;
            int idx;
            if (_passIndex.TryGetValue(key, out idx)) return idx;

            // Primary: match the SubShader Pass "Name" (Material.FindPass is a runtime
            // API). Our multi-pass .shaders name each Pass after its progName (blurH/blurV).
            idx = mat.FindPass(prog);
            // Fallbacks: an explicit NMProg tag, else single-pass index 0.
            if (idx < 0) idx = FindPassTagValue(mat.shader, prog);
            if (idx < 0) idx = 0;
            _passIndex[key] = idx;
            return idx;
        }

        // Scan SubShader 0's passes for one whose ProgTag matches progName, returning
        // its index; -1 if none. FindPassTagValue(passIndex, tagName) reads a pass tag
        // at runtime (available on Shader since 2019). Falls back to 0 on -1.
        private static int FindPassTagValue(Shader sh, string progName)
        {
            int passCount = sh.passCount; // SubShader 0 active-variant pass count
            var tagId = new ShaderTagId(ProgTag);
            for (int i = 0; i < passCount; i++)
            {
                ShaderTagId val = sh.FindPassTagValue(i, tagId);
                // ShaderTagId.none has null name.
                if (val.name == progName) return i;
            }
            // No NMProg tag: single-pass effect -> index 0.
            // TODO(verify): authored multi-pass effects MUST set Tags{"NMProg"=...};
            // confirm against the .shader ports once they exist (none multi-pass yet).
            return 0;
        }

        public void Dispose()
        {
            foreach (var kv in _materials)
            {
                if (kv.Value != null)
                {
#if UNITY_EDITOR
                    Object.DestroyImmediate(kv.Value);
#else
                    Object.Destroy(kv.Value);
#endif
                }
            }
            _materials.Clear();
            _shaders.Clear();
            _passIndex.Clear();
        }
    }
}
