// Expander.cs — Logical Graph (plans) -> Render Graph (passes), a port of
// shaders/src/runtime/expander.js (reference/03) emitting the NORMALIZED schema
// (GRAPH-JSON-SCHEMA.md): passType / namespace / func / progName / defines / ...
//
// SCOPE: builtin _read / _write / _read3d / _write3d, real 2D + 3D effect passes,
// programs, 2D + 3D texture specs (is3D), two-pass arg/uniform processing (incl. the
// volumeSize inheritance guard), inputs/outputs mapping (2D / 3D / geo / agent lanes),
// palette expansion, scoped params, last-pass-to-surface fusion, inline-write dedupe,
// final blit, render surface resolution. Subchain markers + DSL loops implemented.
//
// PARITY-CRITICAL behaviors replicated:
//  - compile-time defines: GLOBALS are iterated sorted by name; the suffix joins the
//    entries `__K_V` in that insertion order (NOT re-sorted by define name); value
//    stringified like JS String(v) (reference/03 §4.5 hazard 3).
//  - ALL programs get the nodeId prefix; per-program uniformLayouts take precedence.
//  - colorMode first-pass / non-surface second-pass arg ordering (reference/03 §4.8).
//  - inputs resolution order (reference/03 §5.1); outputs incl. last-pass fusion (§5.3).
//  - 0 vs missing distinction; insertion order preserved (reference/03 §9 hazards 4/5).
//
// Pure C#, no UnityEngine. Emits into the Graph.RenderGraph model.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Noisemaker.Hlsl.Compiler.Graph;

namespace Noisemaker.Hlsl.Compiler
{
    public sealed class ExpandResult
    {
        public List<Pass> Passes { get; } = new List<Pass>();
        public List<string> Errors { get; } = new List<string>();
        public OrderedMap<string, Program> Programs { get; } = new OrderedMap<string, Program>();
        public OrderedMap<string, TextureSpec> TextureSpecs { get; } = new OrderedMap<string, TextureSpec>();
        public string RenderSurface { get; set; }
    }

    public sealed class Expander
    {
        private static readonly System.Text.RegularExpressions.Regex SurfaceRefPattern =
            new System.Text.RegularExpressions.Regex("^(?:o|vol|geo|xyz|vel|rgba)[0-7]$");

        private readonly EffectRegistry _reg;
        private readonly List<Plan> _plans;
        private readonly string _render;

        private readonly ExpandResult _result = new ExpandResult();
        private readonly Dictionary<string, string> _textureMap = new Dictionary<string, string>();
        private string _lastWrittenSurface;
        private bool _blitRegistered;

        // DSL LOOPS: active subchain-loop bracket state. While inside an
        // `iterations:N` subchain, every effect/blit pass emitted is tagged with the
        // current loop group + iteration count so the runtime can re-run the bracket.
        private int _loopGroupCounter;        // monotonic; 0 reserved for "no loop"
        private int _activeLoopGroupId;       // 0 when not inside an iterated bracket
        private int _activeLoopIterations;    // iteration count for the active bracket

        // PARTICLE PIPELINE (reference/03 §4.4 step 1, §6.1). Set to the nodeId of the
        // effect that CREATES particle state (textures.global_xyz, i.e. pointsEmit);
        // particle textures (global_xyz/vel/rgba/points_trail/life_data) are scoped by
        // this id so multiple particle pipelines in one program don't collide. null when
        // no particle pipeline is active. Reset per chain.
        private string _currentParticlePipelineId;
        private string _currentParticleHeightTex;
        private string _currentParticleDiffuseTex;
        private int _currentParticleFieldActive;
        private int _currentParticleDiffuseActive;
        private string _currentInputXyz;   // agent-state cursors (reference/03 §4.10)
        private string _currentInputVel;
        private string _currentInputRgba;
        // 3D / geo pipeline cursors (reference/03 §4.1/§4.10; synth3d/filter3d subsystem).
        // currentInput3d is the live volume virtualTexId (e.g. global_vol0 or a node's
        // volumeCache); currentInputGeo is the live geometry-buffer virtualTexId. Reset per chain.
        private string _currentInput3d;
        private string _currentInputGeo;

        // 2.x cooperating groups, private-global isolation, element `_id:`, inline starters,
        // and particle surface forwarding (with `shaders 1*` legacy fallback).
        private static readonly Regex Legacy1xShadersRe = new Regex(@"^1(?:\.(?:0|[1-9][0-9]*)){0,2}$", RegexOptions.Compiled);
        private static readonly HashSet<string> GroupOwnerRoles = new HashSet<string> { "owner", "writer", "host-filled" };
        private readonly bool _legacy1x;
        private sealed class CoopGroupInfo { public string ScopeId; public int? OwnerStep; }
        private sealed class CoopGroupResource { public string Group; public string Role; public string ResourceRole; }
        private Dictionary<string, CoopGroupInfo> _chainCooperatingGroups;
        private Dictionary<string, string> _seenPrivateGlobals;
        private Dictionary<string, string> _nodePrivateScopes;
        private Dictionary<string, HashSet<EffectDefinition>> _globalTextureUsers;
        private Dictionary<string, string> _sizeParamOwners;
        private string _scopeNodeId;
        private string _instanceScopeId;
        private string _stateKey;
        private string _stateId;
        private EffectDefinition _currentEffectDef;
        private bool _createsParticleTextures;
        private Dictionary<string, string> _inlineBoundInputs;
        private Dictionary<string, double> _stepColorModeUniforms;
        private bool _inheritsUpstreamVolumeSize;
        private bool _ownsVolumeSize;
        private bool _inheritsUpstreamStateSize;
        private HashSet<string> _ownedTextures;
        private sealed class VolumeSource { public string Param; public UniformValue Value; }
        private sealed class VolumeRead { public string Surface; public VolumeSource Writer; }
        private readonly Dictionary<string, VolumeSource> _writtenVolumes = new Dictionary<string, VolumeSource>();
        private readonly Dictionary<string, VolumeRead> _readVolumes = new Dictionary<string, VolumeRead>();
        private readonly Dictionary<string, string> _exportedTextures = new Dictionary<string, string>();
        private string _currentVolumeSizeParam;
        private string _stepVolumeSizeParam;

        public static string ElementStateKey(string identity, string op)
        {
            return "id_" + identity + "@" + op;
        }

        private static bool IsLegacy1xEdition(ValidateResult validated)
        {
            return validated != null && !string.IsNullOrEmpty(validated.Shaders) && Legacy1xShadersRe.IsMatch(validated.Shaders);
        }

        private Expander(List<Plan> plans, string render, EffectRegistry reg, bool legacy1x)
        {
            _plans = plans;
            _render = render;
            _reg = reg;
            _legacy1x = legacy1x;
        }

        public static ExpandResult Expand(ValidateResult validated, EffectRegistry reg)
        {
            return new Expander(validated.Plans, validated.Render, reg, IsLegacy1xEdition(validated)).Run();
        }

        private ExpandResult Run()
        {
            for (int planIndex = 0; planIndex < _plans.Count; planIndex++)
                ExpandPlan(_plans[planIndex], planIndex);

            ResolveVolumeHandoffs();

            if (_render != null) _result.RenderSurface = _render;
            else if (_lastWrittenSurface != null) _result.RenderSurface = _lastWrittenSurface;
            else
            {
                _result.Errors.Add("No render surface specified and no write() found - add render(oN) or write(oN)");
                _result.RenderSurface = null;
            }
            return _result;
        }

        private void ExpandPlan(Plan plan, int planIndex)
        {
            string currentInput = null;
            SurfaceRef lastInlineWriteTarget = null;
            var pipelineUniforms = new OrderedMap<string, UniformValue>();
            string chainScopeId = "chain_" + planIndex;
            string volumeSizeParam = "volumeSize_" + chainScopeId;
            _currentVolumeSizeParam = volumeSizeParam;
            _stepVolumeSizeParam = volumeSizeParam;
            // A particle pipeline is scoped to its chain (begins with pointsEmit here).
            _currentParticlePipelineId = null;
            _currentParticleHeightTex = null;
            _currentParticleDiffuseTex = null;
            _currentParticleFieldActive = 0;
            _currentParticleDiffuseActive = 0;
            _currentInputXyz = _currentInputVel = _currentInputRgba = null;
            _currentInput3d = _currentInputGeo = null;
            _chainCooperatingGroups = _legacy1x ? new Dictionary<string, CoopGroupInfo>() : CollectChainCooperatingGroups(plan.Chain, chainScopeId);
            _globalTextureUsers = _legacy1x ? CollectGlobalTextureUsers(plan.Chain) : new Dictionary<string, HashSet<EffectDefinition>>();
            _seenPrivateGlobals = new Dictionary<string, string>();
            _sizeParamOwners = new Dictionary<string, string>();
            var seenEffects = new HashSet<EffectDefinition>();

            for (int stepPos = 0; stepPos < plan.Chain.Count; stepPos++)
            {
                Step step = plan.Chain[stepPos];

                if (step.Builtin && step.Op == "_read")
                {
                    ArgValue tex = step.Args.Get("tex");
                    if (tex != null && tex.Kind == ArgKind.Surface && tex.Surface.Kind == "output")
                        currentInput = "global_" + tex.Surface.Name;
                    string nodeIdR = "node_" + step.Temp;
                    if (currentInput != null) _textureMap[nodeIdR + "_out"] = currentInput;
                    continue;
                }
                // _read3d (reference/03 §4.1; expander.js lines 162-185). Two-arg starter:
                // sets the 3D + geo cursors from the named vol/geo surfaces (VolRef/GeoRef →
                // global_<name>; plain name passes through) and registers _out3d/_outGeo so a
                // step.from can pick them up.
                if (step.Builtin && step.Op == "_read3d")
                {
                    ArgValue tex3d = step.Args.Get("tex3d");
                    ArgValue geo = step.Args.Get("geo");
                    if (tex3d != null && tex3d.Kind == ArgKind.Surface)
                    {
                        SurfaceRef s = tex3d.Surface;
                        _currentInput3d = s.Kind == "vol" ? "global_" + s.Name : s.Name;
                    }
                    if (geo != null && geo.Kind == ArgKind.Surface)
                    {
                        SurfaceRef s = geo.Surface;
                        _currentInputGeo = s.Kind == "geo" ? "global_" + s.Name : s.Name;
                    }
                    if (_currentInput3d != null)
                    {
                        _writtenVolumes.TryGetValue(_currentInput3d, out VolumeSource volume);
                        _currentVolumeSizeParam = volumeSizeParam;
                        _readVolumes[_currentVolumeSizeParam] = new VolumeRead { Surface = _currentInput3d, Writer = volume };
                        UniformValue volVal = (volume != null && volume.Value != null) ? volume.Value : UniformValue.Of(64.0);
                        pipelineUniforms.Add("volumeSize", volVal);
                        pipelineUniforms.Add(_currentVolumeSizeParam, volVal);
                    }
                    string nodeId3 = "node_" + step.Temp;
                    if (_currentInput3d != null) _textureMap[nodeId3 + "_out3d"] = _currentInput3d;
                    if (_currentInputGeo != null) _textureMap[nodeId3 + "_outGeo"] = _currentInputGeo;
                    continue;
                }
                // _write3d (reference/03 §4.1; expander.js lines 233-285). Chainable: blits the
                // live 3D + geo lanes into global_<vol>/global_<geo> (each skipped on name=="none"
                // or already-equal) and passes all three lanes through.
                if (step.Builtin && step.Op == "_write3d")
                {
                    ArgValue tex3d = step.Args.Get("tex3d");
                    ArgValue geo = step.Args.Get("geo");
                    string nodeIdW3 = "node_" + step.Temp;
                    if (tex3d != null && tex3d.Kind == ArgKind.Surface && tex3d.Surface.Name != "none" && _currentInput3d != null)
                    {
                        string targetVol = "global_" + tex3d.Surface.Name;
                        _exportedTextures[targetVol] = _currentInput3d;
                        // reference 0ed489ec: an exported global_<vol> surface never got a
                        // TextureSpec registered here before — copy the source volume's spec so
                        // the target actually allocates (was previously left for some OTHER path
                        // to register it, which doesn't happen for every chain, e.g.
                        // reactionDiffusion3d -> write3d(vol0)).
                        if (_result.TextureSpecs.ContainsKey(_currentInput3d))
                            _result.TextureSpecs.Add(targetVol, CloneTextureSpec(_result.TextureSpecs[_currentInput3d]));
                        if (pipelineUniforms.TryGetValue("volumeSize", out UniformValue volVal) && volVal != null)
                            _writtenVolumes[targetVol] = new VolumeSource { Param = _currentVolumeSizeParam, Value = volVal };
                        if (_currentInput3d != targetVol)
                        {
                            var blit = NewBlit(nodeIdW3 + "_write3d_vol_blit", _currentInput3d, targetVol, nodeIdW3, step.Temp);
                            _result.Passes.Add(blit);
                            EnsureBlitProgram();
                        }
                    }
                    if (geo != null && geo.Kind == ArgKind.Surface && geo.Surface.Name != "none" && _currentInputGeo != null)
                    {
                        string targetGeo = "global_" + geo.Surface.Name;
                        _exportedTextures[targetGeo] = _currentInputGeo;
                        if (_result.TextureSpecs.ContainsKey(_currentInputGeo))
                            _result.TextureSpecs.Add(targetGeo, CloneTextureSpec(_result.TextureSpecs[_currentInputGeo]));
                        if (_currentInputGeo != targetGeo)
                        {
                            var blit = NewBlit(nodeIdW3 + "_write3d_geo_blit", _currentInputGeo, targetGeo, nodeIdW3, step.Temp);
                            _result.Passes.Add(blit);
                        }
                    }
                    if (currentInput != null) _textureMap[nodeIdW3 + "_out"] = currentInput;
                    if (_currentInput3d != null) _textureMap[nodeIdW3 + "_out3d"] = _currentInput3d;
                    if (_currentInputGeo != null) _textureMap[nodeIdW3 + "_outGeo"] = _currentInputGeo;
                    continue;
                }
                if (step.Builtin && step.Op == "_write")
                {
                    ArgValue tex = step.Args.Get("tex");
                    if (tex != null && tex.Kind == ArgKind.Surface && currentInput != null)
                    {
                        SurfaceRef s = tex.Surface;
                        if (s.Name != "none")
                        {
                            string target = "global_" + s.Name;
                            if (currentInput != target)
                            {
                                string nodeIdW = "node_" + step.Temp;
                                var blit = NewBlit(nodeIdW + "_write_blit", currentInput, target, nodeIdW, step.Temp);
                                _result.Passes.Add(blit);
                                EnsureBlitProgram();
                                _lastWrittenSurface = s.Name;
                                lastInlineWriteTarget = new SurfaceRef { Kind = s.Kind, Name = s.Name };
                            }
                        }
                        _textureMap["node_" + step.Temp + "_out"] = currentInput;
                    }
                    continue;
                }
                // Subchain markers are passthrough metadata nodes (reference/03 expander
                // lines 288-318 registerPassthrough): they emit no pass, only keep the
                // texture cursor continuous. DSL LOOPS: a begin marker carrying
                // `iterations > 1` opens an iterated bracket; every pass emitted until the
                // matching end marker is tagged with the loop group (see TagLoop in
                // ExpandPasses / NewBlit call sites). The end marker closes it.
                if (step.Builtin && step.Op == "_subchain_begin")
                {
                    if (currentInput != null) _textureMap["node_" + step.Temp + "_out"] = currentInput;
                    ArgValue iters = step.Args.Get("iterations");
                    if (iters != null && iters.Kind == ArgKind.Number && iters.Number > 1)
                    {
                        _activeLoopGroupId = ++_loopGroupCounter;
                        _activeLoopIterations = (int)System.Math.Floor(iters.Number);
                    }
                    continue;
                }
                if (step.Builtin && step.Op == "_subchain_end")
                {
                    if (currentInput != null) _textureMap["node_" + step.Temp + "_out"] = currentInput;
                    ArgValue iters = step.Args.Get("iterations");
                    if (iters != null && iters.Kind == ArgKind.Number && iters.Number > 1)
                    {
                        _activeLoopGroupId = 0;
                        _activeLoopIterations = 0;
                    }
                    continue;
                }

                lastInlineWriteTarget = null;

                if (step.Args.Has("_skip") && step.Args.Get("_skip").Kind == ArgKind.Bool && step.Args.Get("_skip").Bool)
                {
                    string nodeIdS = "node_" + step.Temp;
                    if (currentInput != null) _textureMap[nodeIdS + "_out"] = currentInput;
                    continue;
                }

                string effectName = step.Op;
                EffectDefinition effectDef = _reg.GetEffect(effectName);
                if (effectDef == null) { _result.Errors.Add("Effect '" + effectName + "' not found"); continue; }

                string nodeId = "node_" + step.Temp;
                ArgValue idArg = step.Args.Get("_id");
                string identity = (idArg != null && idArg.Kind == ArgKind.String && !string.IsNullOrEmpty(idArg.String) && !step.IdDuplicate)
                    ? idArg.String : null;
                string stateKey = identity != null ? ElementStateKey(identity, effectName) : null;
                string stateId = stateKey ?? nodeId;
                _scopeNodeId = nodeId;
                _stateKey = stateKey;
                _stateId = stateId;
                _currentEffectDef = effectDef;
                _nodePrivateScopes = new Dictionary<string, string>();
                if (_legacy1x)
                {
                    _instanceScopeId = stateKey ?? (seenEffects.Contains(effectDef) ? chainScopeId + "_" + nodeId : chainScopeId);
                    seenEffects.Add(effectDef);
                }
                else
                {
                    _instanceScopeId = stateKey ?? chainScopeId;
                }
                _ownedTextures = OwnedTextures(effectDef);
                var scopedParamMap = new OrderedMap<string, string>();

                bool createsParticleTextures = effectDef.Textures != null && effectDef.Textures.Kind == JsonKind.Object &&
                    effectDef.Textures.Has("global_xyz");
                _createsParticleTextures = createsParticleTextures;
                if (createsParticleTextures)
                {
                    _currentParticlePipelineId = stateId;
                    _currentInputXyz = _currentInputVel = _currentInputRgba = null;
                }

                // 2.x inline starter input binding: bind upstream texture to first unset matching input.
                var inlineBoundInputs = new Dictionary<string, string>();
                bool inlineBoundVolume = false, inlineBoundGeo = false;
                if (!_legacy1x && step.InlineStarter && step.From.HasValue)
                {
                    string prevNodeId = "node_" + step.From.Value;
                    string upstream2d = _textureMap.TryGetValue(prevNodeId + "_out", out string u2) ? u2 : currentInput;
                    string upstream3d = _textureMap.TryGetValue(prevNodeId + "_out3d", out string u3) ? u3 : _currentInput3d;
                    string upstreamGeo = _textureMap.TryGetValue(prevNodeId + "_outGeo", out string ug) ? ug : _currentInputGeo;
                    var authoredSet = step.AuthoredInputs != null ? new HashSet<string>(step.AuthoredInputs) : new HashSet<string>();
                    bool bound2d = false;
                    if (effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object)
                    {
                        foreach (var gkv in effectDef.Globals.AsObject)
                        {
                            if (authoredSet.Contains(gkv.Key) || gkv.Value == null || gkv.Value.Kind != JsonKind.Object) continue;
                            string gtype = StrOf(gkv.Value, "type");
                            if (gtype == "surface" && !bound2d && upstream2d != null) { inlineBoundInputs[gkv.Key] = upstream2d; bound2d = true; }
                            else if (gtype == "volume" && !inlineBoundVolume && upstream3d != null) { inlineBoundInputs[gkv.Key] = upstream3d; inlineBoundVolume = true; }
                            else if (gtype == "geometry" && !inlineBoundGeo && upstreamGeo != null) { inlineBoundInputs[gkv.Key] = upstreamGeo; inlineBoundGeo = true; }
                        }
                    }
                }
                _inlineBoundInputs = inlineBoundInputs;

                bool declaresVolumeSize = effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object && effectDef.Globals.Has("volumeSize");
                _inheritsUpstreamVolumeSize = declaresVolumeSize && _currentInput3d != null && !step.InlineStarter && pipelineUniforms.ContainsKey("volumeSize");
                _ownsVolumeSize = declaresVolumeSize && !_inheritsUpstreamVolumeSize;
                _stepVolumeSizeParam = _currentVolumeSizeParam;
                if (_ownsVolumeSize)
                {
                    _stepVolumeSizeParam = _stateKey != null
                        ? ("volumeSize_" + _stateKey)
                        : ClaimSizeParam(volumeSizeParam, true);
                    _currentVolumeSizeParam = _stepVolumeSizeParam;
                }
                _inheritsUpstreamStateSize = _currentParticlePipelineId != null && !createsParticleTextures && pipelineUniforms.ContainsKey("stateSize");

                if (createsParticleTextures)
                {
                    _currentParticleHeightTex = null;
                    _currentParticleDiffuseTex = null;
                    _currentParticleFieldActive = 0;
                    _currentParticleDiffuseActive = 0;
                    pipelineUniforms.Remove("fieldActive");
                    pipelineUniforms.Remove("diffuseActive");
                    string hRes = inlineBoundInputs.TryGetValue("heightTex", out string ih) ? ih
                        : (step.Args.Has("heightTex") ? ResolveSurfaceArg(step.Args.Get("heightTex"), currentInput) : null);
                    if (hRes != null) { _currentParticleHeightTex = hRes; _currentParticleFieldActive = 1; }
                    string dRes = inlineBoundInputs.TryGetValue("diffuseTex", out string idf) ? idf
                        : (step.Args.Has("diffuseTex") ? ResolveSurfaceArg(step.Args.Get("diffuseTex"), currentInput) : null);
                    if (dRes != null) { _currentParticleDiffuseTex = dRes; _currentParticleDiffuseActive = 1; }
                }

                // --- compile-time defines (reference/03 §4.5) ---
                var defines = new OrderedMap<string, int>();
                string defineSuffix = BuildDefines(effectDef, step, defines, out var rawDefineValues);

                // --- program collection (reference/03 §4.6) ---
                CollectPrograms(effectDef, nodeId, defineSuffix, defines, rawDefineValues);

                // --- texture-spec collection 2D (reference/03 §6) ---
                CollectTextures(effectDef, nodeId, chainScopeId, scopedParamMap);
                CollectTextures3d(effectDef, nodeId, chainScopeId);

                // --- resolve input cursor ---
                if (step.From.HasValue)
                {
                    string key = "node_" + step.From.Value + "_out";
                    currentInput = _textureMap.TryGetValue(key, out string v) ? v : null;
                }

                // --- globals -> pipelineUniforms defaults + colorMode (reference/03 §4.7) ---
                _stepColorModeUniforms = new Dictionary<string, double>();
                var colorModeControlled = new HashSet<string>();
                ApplyGlobalDefaults(effectDef, step, pipelineUniforms, colorModeControlled);

                // --- args two passes (reference/03 §4.8) ---
                ArgsFirstPass(effectDef, step, pipelineUniforms, colorModeControlled);
                ArgsSecondPass(effectDef, step, pipelineUniforms, colorModeControlled);

                // --- per-pass expansion (reference/03 §4.9) ---
                ExpandPasses(effectDef, step, nodeId, defineSuffix, defines, plan, pipelineUniforms, scopedParamMap,
                             stepPos, currentInput, chainScopeId);

                // When an inline starter replaces the chain image without consuming or
                // producing 3D, geometry, or particle channels, clear stale upstream channels.
                if (step.InlineStarter)
                {
                    if (!inlineBoundVolume && string.IsNullOrEmpty(effectDef.OutputTex3d) &&
                        (!_textureMap.TryGetValue(nodeId + "_out3d", out string out3d) || string.IsNullOrEmpty(out3d)))
                    {
                        _currentInput3d = null;
                    }
                    if (!inlineBoundGeo && string.IsNullOrEmpty(effectDef.OutputGeo))
                    {
                        _currentInputGeo = null;
                    }
                    if (!createsParticleTextures && string.IsNullOrEmpty(effectDef.OutputXyz) &&
                        (!_textureMap.TryGetValue(nodeId + "_outXyz", out string outXyz) || string.IsNullOrEmpty(outXyz)) &&
                        FindCooperatingGroupResource(effectDef, "global_xyz") == null)
                    {
                        _currentInputXyz = null;
                        _currentInputVel = null;
                        _currentInputRgba = null;
                        _currentParticlePipelineId = null;
                    }
                }

                // --- cursor update (reference/03 §4.10, 2D only in scope) ---
                currentInput = _textureMap.TryGetValue(nodeId + "_out", out string cur) ? cur : null;
                if (effectDef.OutputTex != null && currentInput == null)
                {
                    string internalTex = effectDef.OutputTex;
                    if (internalTex == "inputTex")
                    {
                        if (step.From.HasValue)
                        {
                            string prev = "node_" + step.From.Value + "_out";
                            if (_textureMap.TryGetValue(prev, out string prevOut))
                            {
                                _textureMap[nodeId + "_out"] = prevOut;
                                currentInput = prevOut;
                            }
                        }
                    }
                    else
                    {
                        string vtid = internalTex.StartsWith("global_")
                            ? ScopeChainTex(internalTex, chainScopeId) : stateId + "_" + internalTex;
                        _textureMap[nodeId + "_out"] = vtid;
                        currentInput = vtid;
                    }
                }
                if (_textureMap.TryGetValue(nodeId + "_out3d", out string oTex3d)) _currentInput3d = oTex3d;
                if (_textureMap.TryGetValue(nodeId + "_outXyz", out string oXyz)) _currentInputXyz = oXyz;
                if (_textureMap.TryGetValue(nodeId + "_outVel", out string oVel)) _currentInputVel = oVel;
                if (_textureMap.TryGetValue(nodeId + "_outRgba", out string oRgba)) _currentInputRgba = oRgba;
                ApplyAgentPassthrough(effectDef.OutputXyz, nodeId + "_outXyz", stateId, chainScopeId, "inputXyz", ref _currentInputXyz);
                ApplyAgentPassthrough(effectDef.OutputVel, nodeId + "_outVel", stateId, chainScopeId, "inputVel", ref _currentInputVel);
                ApplyAgentPassthrough(effectDef.OutputRgba, nodeId + "_outRgba", stateId, chainScopeId, "inputRgba", ref _currentInputRgba);
                if (effectDef.OutputTex3d != null && !_textureMap.ContainsKey(nodeId + "_out3d"))
                {
                    string internalTex = effectDef.OutputTex3d;
                    if (internalTex == "inputTex3d")
                    {
                        if (_currentInput3d != null) _textureMap[nodeId + "_out3d"] = _currentInput3d;
                    }
                    else
                    {
                        string vtid = internalTex.StartsWith("global_")
                            ? ScopeChainTex(internalTex, chainScopeId) : stateId + "_" + internalTex;
                        _textureMap[nodeId + "_out3d"] = vtid;
                        _currentInput3d = vtid;
                    }
                }
                if (effectDef.OutputGeo != null)
                {
                    string geoTex = effectDef.OutputGeo;
                    if (geoTex == "inputGeo")
                    {
                        if (_currentInputGeo != null) _textureMap[nodeId + "_outGeo"] = _currentInputGeo;
                    }
                    else
                    {
                        string vgid = stateId + "_" + geoTex;
                        _textureMap[nodeId + "_outGeo"] = vgid;
                        _currentInputGeo = vgid;
                    }
                }
            }

            // --- final chain output (reference/03 §4.11) ---
            if (plan.Write != null && currentInput != null)
            {
                string outName = plan.Write.Name;
                _lastWrittenSurface = outName;
                bool alreadyWritten = lastInlineWriteTarget != null &&
                    lastInlineWriteTarget.Kind == "output" && lastInlineWriteTarget.Name == outName;
                if (alreadyWritten) return;
                string target = "global_" + outName;
                if (currentInput != target)
                {
                    var blit = NewBlit("final_blit_" + outName, currentInput, target, null, null);
                    _result.Passes.Add(blit);
                    EnsureBlitProgram();
                }
            }
        }

        // --- defines (reference/03 §4.5) ------------------------------------

        private string BuildDefines(EffectDefinition effectDef, Step step, OrderedMap<string, int> defines,
                                    out Dictionary<string, double> rawValues)
        {
            rawValues = new Dictionary<string, double>();
            var pairs = new List<KeyValuePair<string, double>>();
            var boolDefines = new System.Collections.Generic.HashSet<string>();
            if (effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object)
            {
                var names = new List<string>();
                foreach (var kv in effectDef.Globals.AsObject) names.Add(kv.Key);
                names.Sort(StringComparer.Ordinal); // SORTED — deterministic
                foreach (string globalName in names)
                {
                    JsonValue def = effectDef.Globals.Get(globalName);
                    string defineName = StrOf(def, "define");
                    if (defineName == null) continue;
                    string type = StrOf(def, "type");
                    if (type == "boolean") boolDefines.Add(defineName);  // reference stringifies bool defines as true/false in the program key
                    // value = default, overridden by step.args[globalName]
                    double? value = NumDefault(def);
                    if (step.Args.Has(globalName))
                    {
                        ArgValue av = step.Args.Get(globalName);
                        if (av != null && av.Kind == ArgKind.Number) value = av.Number;
                        else if (av != null && av.Kind == ArgKind.Bool) value = av.Bool ? 1 : 0;
                    }
                    // member-string default would resolve via enum; numeric/define values in scope.
                    if (value.HasValue)
                    {
                        // JS: compileTimeDefines[def.define] = value — an object keyed by
                        // define name, so a duplicate define overwrites IN PLACE (first
                        // insertion keeps its position).
                        int existing = pairs.FindIndex(p => p.Key == defineName);
                        if (existing >= 0) pairs[existing] = new KeyValuePair<string, double>(defineName, value.Value);
                        else pairs.Add(new KeyValuePair<string, double>(defineName, value.Value));
                        rawValues[defineName] = value.Value;
                    }
                }
            }
            // Suffix order = Object.entries(compileTimeDefines) INSERTION order, which is
            // the global-name-sorted loop above — the reference does NOT re-sort by define
            // name (expander.js 371-394: sortedGlobalNames drives the object; entries are
            // read back in insertion order). Re-sorting here by define name diverged for
            // effects where the orders differ (e.g. classicNoisedeck noise: global `type`
            // sorts last but its define NOISE_TYPE sorts before REFRACT_MODE).
            var sb = new System.Text.StringBuilder();
            foreach (var p in pairs)
            {
                defines.Add(p.Key, (int)p.Value);
                string sv = boolDefines.Contains(p.Key) ? (p.Value != 0.0 ? "true" : "false") : JsNumberString(p.Value);
                sb.Append("__").Append(p.Key).Append("_").Append(sv);
            }
            return sb.ToString();
        }

        // --- program collection (reference/03 §4.6) -------------------------

        private void CollectPrograms(EffectDefinition effectDef, string nodeId, string defineSuffix,
                                     OrderedMap<string, int> defines, Dictionary<string, double> rawDefines)
        {
            if (effectDef.Shaders == null || effectDef.Shaders.Kind != JsonKind.Object) return;
            foreach (var kv in effectDef.Shaders.AsObject)
            {
                string progName = kv.Key;
                string uniqueProgName = nodeId + "_" + progName + defineSuffix;
                if (_result.Programs.ContainsKey(uniqueProgName)) continue;
                var prog = new Program { Raw = kv.Value };
                // per-program layout precedence: uniformLayouts[progName] || uniformLayout
                JsonValue layout = null;
                if (effectDef.UniformLayouts != null && effectDef.UniformLayouts.Kind == JsonKind.Object)
                    layout = effectDef.UniformLayouts.Get(progName);
                if (layout == null) layout = effectDef.UniformLayout;
                if (layout != null && layout.Kind == JsonKind.Object)
                    foreach (var l in layout.AsObject)
                        if (l.Value.Kind == JsonKind.Object)
                            prog.UniformLayout.Add(l.Key, new UniformSlot
                            {
                                Slot = (int)NumOr(l.Value, "slot", 0),
                                Components = StrOf(l.Value, "components")
                            });
                foreach (var d in defines) prog.Defines.Add(d.Key, d.Value);
                _result.Programs.Add(uniqueProgName, prog);
            }
        }

        // --- texture specs (reference/03 §6.2 / §6.3) -----------------------

        private void CollectTextures(EffectDefinition effectDef, string nodeId, string chainScopeId,
                                     OrderedMap<string, string> scopedParamMap)
        {
            if (effectDef.Textures == null || effectDef.Textures.Kind != JsonKind.Object) return;
            foreach (var kv in effectDef.Textures.AsObject)
            {
                string texName = kv.Key;
                JsonValue specJson = kv.Value;
                CoopGroupResource groupDecl = _legacy1x ? null : FindCooperatingGroupResource(effectDef, texName);
                bool isParticle = _legacy1x ? IsParticleTex(texName) : (groupDecl != null && groupDecl.Group == "particles");
                bool particleScoped = isParticle && _currentParticlePipelineId != null;

                string virtualTexId;
                if (texName.StartsWith("global_")) virtualTexId = ScopeChainTex(texName, chainScopeId);
                else virtualTexId = _stateId + "_" + texName;

                TextureSpec spec = ParseTextureSpec(specJson, false);
                bool hasParamRef = DimReferencesParam(spec.Width) || DimReferencesParam(spec.Height);
                bool shouldScopeParams = particleScoped || (!particleScoped && texName.StartsWith("global_")) ||
                                         (_currentParticlePipelineId != null && !texName.StartsWith("global_")) ||
                                         hasParamRef;
                string scopeSuffix = particleScoped ? _currentParticlePipelineId : chainScopeId;
                if (shouldScopeParams)
                {
                    bool isPrivateTex = !texName.StartsWith("global_") || IsPrivateGlobal(texName);
                    Func<string, string> chainSizeParam = (scopedParam) =>
                    {
                        if (particleScoped) return scopedParam;
                        if (_stateKey != null && isPrivateTex)
                        {
                            string tail = "_" + scopeSuffix;
                            string prefix = scopedParam.EndsWith(tail, StringComparison.Ordinal)
                                ? scopedParam.Substring(0, scopedParam.Length - tail.Length) : scopedParam;
                            return prefix + "_" + _stateKey;
                        }
                        return ClaimSizeParam(scopedParam, isPrivateTex);
                    };
                    spec.Width = ScopeDimSpec(spec.Width, scopeSuffix, scopedParamMap, texName, chainSizeParam);
                    spec.Height = ScopeDimSpec(spec.Height, scopeSuffix, scopedParamMap, texName, chainSizeParam);
                }
                _result.TextureSpecs.Add(virtualTexId, spec);
            }
        }

        // --- 3D texture specs (reference/03 §4.4 step 4 / §6.2) -------------
        private void CollectTextures3d(EffectDefinition effectDef, string nodeId, string chainScopeId)
        {
            if (effectDef.Textures3d == null || effectDef.Textures3d.Kind != JsonKind.Object) return;
            foreach (var kv in effectDef.Textures3d.AsObject)
            {
                string texName = kv.Key;
                string virtualTexId = texName.StartsWith("global_")
                    ? ScopeChainTex(texName, chainScopeId) : _stateId + "_" + texName;
                TextureSpec spec = ParseTextureSpec(kv.Value, true);
                spec.Is3D = true;
                _result.TextureSpecs.Add(virtualTexId, spec);
            }
        }

        // --- globals defaults + colorMode (reference/03 §4.7) ---------------

        private void ApplyGlobalDefaults(EffectDefinition effectDef, Step step, OrderedMap<string, UniformValue> pipe,
                                         HashSet<string> colorModeControlled)
        {
            if (effectDef.Globals == null || effectDef.Globals.Kind != JsonKind.Object) return;
            foreach (var kv in effectDef.Globals.AsObject)
            {
                string globalName = kv.Key;
                JsonValue def = kv.Value;
                string uniform = StrOf(def, "uniform");
                JsonValue dflt = def.Get("default");
                if (uniform != null && dflt != null && dflt.Kind != JsonKind.Null)
                {
                    bool resetOwnVol = uniform == "volumeSize" && _ownsVolumeSize;
                    bool resetOwnState = uniform == "stateSize" && _createsParticleTextures;
                    if (resetOwnVol || resetOwnState || !pipe.ContainsKey(uniform))
                    {
                        UniformValue val = ResolveDefaultUniform(def, dflt);
                        if (val != null) pipe.Add(uniform, val);
                    }
                }
                string type = StrOf(def, "type");
                string colorModeUniform = StrOf(def, "colorModeUniform");
                if (type == "surface" && colorModeUniform != null)
                {
                    if (_inlineBoundInputs.ContainsKey(globalName))
                    {
                        _stepColorModeUniforms[colorModeUniform] = 1.0;
                        if (!IsParticleForwardedFlag(globalName, colorModeUniform))
                            pipe.Add(colorModeUniform, UniformValue.Of(1.0));
                        colorModeControlled.Add(colorModeUniform);
                    }
                    else if (ShouldInheritParticleSurface(effectDef, step, globalName))
                    {
                        if (globalName == "heightTex" && colorModeUniform == "fieldActive")
                            _stepColorModeUniforms["fieldActive"] = _currentParticleFieldActive;
                        else if (globalName == "diffuseTex" && colorModeUniform == "diffuseActive")
                            _stepColorModeUniforms["diffuseActive"] = _currentParticleDiffuseActive;
                    }
                    else if (!step.Args.Has(globalName))
                    {
                        bool isNone = dflt != null && dflt.Kind == JsonKind.String && dflt.AsString == "none";
                        double activeVal = isNone ? 0.0 : 1.0;
                        _stepColorModeUniforms[colorModeUniform] = activeVal;
                        if (!IsParticleForwardedFlag(globalName, colorModeUniform))
                            pipe.Add(colorModeUniform, UniformValue.Of(activeVal));
                    }
                }
            }
        }

        // --- args two passes (reference/03 §4.8) ----------------------------

        private void ArgsFirstPass(EffectDefinition effectDef, Step step, OrderedMap<string, UniformValue> pipe,
                                   HashSet<string> colorModeControlled)
        {
            foreach (string argName in step.Args.Keys)
            {
                if (ShouldInheritParticleSurface(effectDef, step, argName))
                {
                    string cmu = GlobalColorModeUniform(effectDef, argName);
                    if (cmu != null) colorModeControlled.Add(cmu);
                    continue;
                }
                ArgValue arg = step.Args.Get(argName);
                bool isSurfaceVal = (arg != null && arg.Kind == ArgKind.Surface && IsTextureArgKind(arg.Surface.Kind))
                    || (arg != null && arg.Kind == ArgKind.String && effectDef.Globals != null
                        && effectDef.Globals.Kind == JsonKind.Object && effectDef.Globals.Has(argName)
                        && StrOf(effectDef.Globals.Get(argName), "type") == "surface");
                if (isSurfaceVal)
                {
                    string colorModeUniform = GlobalColorModeUniform(effectDef, argName);
                    if (colorModeUniform != null)
                    {
                        bool isNone = !_inlineBoundInputs.ContainsKey(argName) &&
                            ((arg.Kind == ArgKind.String && arg.String == "none") ||
                             (arg.Kind == ArgKind.Surface && arg.Surface.Name == "none"));
                        double activeVal = isNone ? 0.0 : 1.0;
                        _stepColorModeUniforms[colorModeUniform] = activeVal;
                        if (!IsParticleForwardedFlag(argName, colorModeUniform))
                            pipe.Add(colorModeUniform, UniformValue.Of(activeVal));
                        colorModeControlled.Add(colorModeUniform);
                    }
                }
            }
        }

        private void ArgsSecondPass(EffectDefinition effectDef, Step step, OrderedMap<string, UniformValue> pipe,
                                    HashSet<string> colorModeControlled)
        {
            foreach (string argName in step.Args.Keys)
            {
                ArgValue arg = step.Args.Get(argName);
                if (arg != null && arg.Kind == ArgKind.Surface && IsTextureArgKind(arg.Surface.Kind)) continue;
                if (argName == "_skip" || argName == "_id" || argName == "_seed") continue;
                string uniformName = GlobalUniformName(effectDef, argName) ?? argName;
                if (colorModeControlled.Contains(uniformName)) continue;
                if (uniformName == "volumeSize" && _inheritsUpstreamVolumeSize) continue;
                if (uniformName == "stateSize" && _inheritsUpstreamStateSize) continue;
                UniformValue v = ArgToUniform(arg);
                if (v != null) pipe.Add(uniformName, v);
            }
        }

        // --- per-pass expansion (reference/03 §4.9) -------------------------

        private void ExpandPasses(EffectDefinition effectDef, Step step, string nodeId, string defineSuffix,
                                  OrderedMap<string, int> defines,
                                  Plan plan, OrderedMap<string, UniformValue> pipe, OrderedMap<string, string> scopedParamMap,
                                  int stepPos, string currentInput, string chainScopeId)
        {
            if (effectDef.Passes == null || effectDef.Passes.Kind != JsonKind.Array) return;
            List<JsonValue> passDefs = effectDef.Passes.AsArray;

            // define-tagged globals become COMPILE-TIME DEFINES (pass.Defines), not
            // runtime uniforms. Exclude their keys from THIS effect's pass uniforms
            // (reference keeps them in the pipeline for DOWNSTREAM passes, but the
            // defining pass carries them as defines). reference/03 §4.5/§4.9. Without
            // this, pass.Defines is empty so the backend never SetInt()s the define
            // (e.g. NOISE_TYPE/LOOP_OFFSET) and the shader uses its fallback default.
            var defineKeys = new System.Collections.Generic.HashSet<string>();
            if (effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object)
                foreach (var gk in effectDef.Globals.AsObject)
                {
                    if (StrOf(gk.Value, "define") == null) continue;
                    defineKeys.Add(gk.Key);
                    string un = StrOf(gk.Value, "uniform");
                    if (un != null) defineKeys.Add(un);
                }
            // conditionalUniforms (reference 0ed489ec §4.9): every uniform name referenced
            // by ANY pass's conditions.runIf/skipIf, scanned once per effect. A conditional
            // selector (e.g. viewMode) must use the same integer in every shader pass AND in
            // CPU-side pass selection, so it needs a uniformSpec even though it has `choices`
            // (ordinarily excluded below — see the `!hasChoices` check).
            var conditionalUniforms = new System.Collections.Generic.HashSet<string>();
            for (int ci = 0; ci < passDefs.Count; ci++)
            {
                JsonValue cond = passDefs[ci].Get("conditions");
                if (cond == null || cond.Kind != JsonKind.Object) continue;
                foreach (string condKey in new[] { "runIf", "skipIf" })
                {
                    JsonValue list = cond.Get(condKey);
                    if (list == null || list.Kind != JsonKind.Array) continue;
                    foreach (JsonValue entry in list.AsArray)
                    {
                        string u = StrOf(entry, "uniform");
                        if (u != null) conditionalUniforms.Add(u);
                    }
                }
            }
            for (int i = 0; i < passDefs.Count; i++)
            {
                JsonValue passDef = passDefs[i];
                string passId = nodeId + "_pass_" + i;
                string programName = nodeId + "_" + StrOf(passDef, "program") + defineSuffix;

                var pass = new Pass
                {
                    Id = passId,
                    PassType = PassType.Effect,
                    Program = programName,
                    ProgName = StrOf(passDef, "program"),
                    DrawMode = StrOf(passDef, "drawMode"),
                    CountUniform = StrOf(passDef, "countUniform"),
                    EffectKey = step.Op,
                    RequiresLegacyAudio = _reg.EffectHasTag(step.Op, "audio"),
                    Func = effectDef.Func ?? step.Op,
                    Namespace = effectDef.Namespace,
                    NodeId = nodeId,
                    StepIndex = step.Temp,
                    // DSL LOOPS: tag with the active iterated-subchain bracket (0 = none).
                    LoopGroupId = _activeLoopGroupId,
                    LoopIterations = _activeLoopGroupId != 0 ? _activeLoopIterations : 0
                };
                if (_stateKey != null) pass.StateId = _stateKey;
                if (_inheritsUpstreamVolumeSize)
                    pass.InheritsVolumeSize = true;
                if (_inheritsUpstreamStateSize)
                    pass.InheritsStateSize = true;
                int? drawBuffers = NullableInt(passDef, "drawBuffers");
                if (drawBuffers.HasValue) pass.DrawBuffers = drawBuffers;
                // count may be a NUMBER (literal vertex count) OR a STRING mode
                // ("input"/"auto"/"screen") per reference webgl2.js points draw. A string
                // count must be preserved in CountMode (NullableInt only accepts numbers
                // and would otherwise silently drop "input", collapsing the deposit scatter
                // to the 1000 default and rendering the trail far too sparse). Mirrors
                // GraphLoader's count handling so the live-DSL path matches the graph.json
                // path. (The pointsRender/flow3d deposit passes use count:"input".)
                JsonValue countVal = passDef.Get("count");
                if (countVal != null && countVal.Kind == JsonKind.Number)
                    pass.Count = (int)countVal.AsNumber;
                else if (countVal != null && countVal.Kind == JsonKind.String)
                    pass.CountMode = countVal.AsString;
                // blend: bool true OR a two-factor array (["one","one"] additive,
                // ["ONE","ONE_MINUS_SRC_ALPHA"] premultiplied OVER). Mirror GraphLoader's
                // truthiness so the live-DSL graph matches the golden graph.json (the
                // earlier bool-only parse dropped the array form, leaving Blend=false for
                // dla and the alpha deposit).
                JsonValue blend = passDef.Get("blend");
                pass.BlendSpecified = passDef.Has("blend");
                pass.Blend = GraphLoader.IsTruthyBlend(blend);
                pass.BlendFactors = GraphLoader.ParseBlendFactors(blend);
                // conditions (runIf/skipIf, reference 0ed489ec): the round's `.flatMap()`
                // per-viewMode-clone pattern (pointsRender/pointsBillboardRender) is the
                // first reference use of pass.conditions — expander.js now carries
                // `conditions: passDef.conditions` straight through onto the compiled pass,
                // and Pipeline.shouldSkipPass actually gates on it. Mirror both: copy the
                // JSON conditions onto pass.Conditions here so NMPipeline.ShouldSkipPass
                // (already implemented, previously dormant) can gate.
                pass.Conditions = ParseConditions(passDef.Get("conditions"));
                JsonValue repeat = passDef.Get("repeat");
                if (repeat != null && repeat.Kind == JsonKind.Number) pass.Repeat = Repeat.FromCount((int)repeat.AsNumber);
                else if (repeat != null && repeat.Kind == JsonKind.String) pass.Repeat = Repeat.FromUniform(repeat.AsString);

                // GAP-005 pass-field row (noisemaker@fa83eeab): labels and per-pass
                // execution controls are copied VERBATIM onto the expanded pass.
                // PassName/DeclaredType stay queryable metadata (backend shader-kind
                // dispatch remains source-derived, so DeclaredType has no behavioral
                // consumer in this port); Clear drives the render-target clear
                // (NMRenderBackend — the analog of the reference WebGPU loadOp);
                // SamplerTypes selects per-binding samplers in the reference WebGPU
                // backend — retained as data with no Unity consumer (this port keeps
                // its engine-wide sampler states). ClearSpecified preserves the
                // authored `clear: null` form for byte-identical graph round-trips.
                pass.ClearSpecified = passDef.Has("clear");
                JsonValue clearVal = passDef.Get("clear");
                pass.Clear = (clearVal != null && clearVal.Kind != JsonKind.Null) ? clearVal : null;
                pass.PassName = StrOf(passDef, "name");
                pass.DeclaredType = StrOf(passDef, "type");
                JsonValue samplerTypes = passDef.Get("samplerTypes");
                pass.SamplerTypes = (samplerTypes != null && samplerTypes.Kind != JsonKind.Null) ? samplerTypes : null;

                // VOLUME-WRITE viewport (synth3d/filter3d atlas passes, reference/04 §10).
                // viewport: { width:<Dim>, height:<Dim> } sets the render region AND the
                // _NM_Resolution override (NMRenderBackend) so NM_FragCoord recovers the
                // atlas pixel -> voxel addressing. Scope-rewrite Dims like texture dims so a
                // chained volumeSize param resolves under the node's chain scope.
                // GAP-005 grammar (noisemaker@fa83eeab): x/y offsets (default 0) and the
                // w/h aliases (upstream reads `spec.w ?? spec.width`). Null guards
                // mirror GraphLoader.ReadPass exactly (Kind != JsonKind.Null), so an
                // authored `viewport:{"x":null}` is ignored on both paths.
                JsonValue viewport = passDef.Get("viewport");
                if (viewport != null && viewport.Kind == JsonKind.Object)
                {
                    JsonValue vx = viewport.Get("x");
                    JsonValue vy = viewport.Get("y");
                    JsonValue vw = viewport.Get("w") ?? viewport.Get("width");
                    JsonValue vh = viewport.Get("h") ?? viewport.Get("height");
                    if (vx != null && vx.Kind != JsonKind.Null) pass.ViewportX = ScopeDimSpec(GraphLoader.ParseDim(vx), chainScopeId, scopedParamMap);
                    if (vy != null && vy.Kind != JsonKind.Null) pass.ViewportY = ScopeDimSpec(GraphLoader.ParseDim(vy), chainScopeId, scopedParamMap);
                    if (vw != null && vw.Kind != JsonKind.Null) pass.ViewportWidth = ScopeDimSpec(GraphLoader.ParseDim(vw), chainScopeId, scopedParamMap);
                    if (vh != null && vh.Kind != JsonKind.Null) pass.ViewportHeight = ScopeDimSpec(GraphLoader.ParseDim(vh), chainScopeId, scopedParamMap);
                }

                if (StrOf(passDef, "entryPoint") != null || passDef.Has("workgroups") ||
                    passDef.Has("storageBuffers") || passDef.Has("storageTextures"))
                    throw new NotImplementedException("compute/MRT pass fields (entryPoint/workgroups/storage*) are not implemented in the first-cut Expander (reference/03 §2.1).");

                // compile-time defines for this pass (reference/03 §4.5), plus this round's
                // (0ed489ec) pass-level `defines` on top: the .flatMap() per-viewMode-clone
                // pattern gives each clone its OWN defines (VIEW_MODE/BLEND_MODE/BLUR_LAYER),
                // distinct from this effect's global define-tagged uniforms. Reference:
                // `programs[programName] = {...baseProgram, defines: {...compileTimeDefines,
                // ...passDef.defines}}` — pass-level entries are added on top (and would win
                // on a key collision, though in practice the key sets are disjoint). This
                // port uploads defines as runtime SetInt uniforms (PORTING-GUIDE.md), not
                // compile-time shader permutations, so a per-pass-varying value just works
                // once bound here — no separate program/variant registration is needed.
                pass.Defines = new OrderedMap<string, int>();
                if (defines != null) foreach (var d in defines) pass.Defines.Add(d.Key, d.Value);
                JsonValue passDefines = passDef.Get("defines");
                if (passDefines != null && passDefines.Kind == JsonKind.Object)
                {
                    foreach (var kv in passDefines.AsObject)
                    {
                        JsonValue dv = kv.Value;
                        int iv;
                        if (dv.Kind == JsonKind.Number) iv = (int)dv.AsNumber;
                        else if (dv.Kind == JsonKind.Bool) iv = dv.AsBool ? 1 : 0;
                        else continue;
                        pass.Defines.Add(kv.Key, iv); // OrderedMap.Add() overwrites an existing key
                    }
                    // Graph-parity only (reference expander.js): pass.Program gets the SAME
                    // `__KEY_val` suffix (sorted by key) the reference appends to its per-clone
                    // programName. This port never looks up a shader variant by this string (it
                    // resolves the Unity Shader by progName/blend, see NMShaderRegistry), but the
                    // exported graph JSON must match byte-for-byte for parity/graph-diff.py.
                    var sortedKeys = new List<string>();
                    foreach (var kv in passDefines.AsObject) sortedKeys.Add(kv.Key);
                    sortedKeys.Sort(StringComparer.Ordinal);
                    foreach (string k in sortedKeys)
                    {
                        JsonValue dv = passDefines.Get(k);
                        string valStr = dv.Kind == JsonKind.Bool ? (dv.AsBool ? "true" : "false") : JsNumberString(dv.AsNumber);
                        pass.Program += "__" + k + "_" + valStr;
                    }
                }

                // pass.uniforms = { ...pipelineUniforms, ...stepColorModeUniforms }, minus THIS effect's define-globals
                foreach (var u in pipe) if (!defineKeys.Contains(u.Key)) pass.Uniforms.Add(u.Key, u.Value);
                foreach (var cm in _stepColorModeUniforms)
                    if (!defineKeys.Contains(cm.Key)) pass.Uniforms.Add(cm.Key, UniformValue.Of(cm.Value));

                // defaults fill (reference/03 §4.9 step 5)
                if (effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object)
                    foreach (var kv in effectDef.Globals.AsObject)
                    {
                        JsonValue def = kv.Value;
                        string uniform = StrOf(def, "uniform");
                        JsonValue dflt = def.Get("default");
                        if (uniform != null && dflt != null && dflt.Kind != JsonKind.Null
                            && !pass.Uniforms.ContainsKey(uniform) && !defineKeys.Contains(uniform))
                        {
                            UniformValue val = ResolveDefaultUniform(def, dflt);
                            if (val != null) { pass.Uniforms.Add(uniform, val); pipe.Add(uniform, val); }
                        }
                    }

                // uniformSpecs (reference/03 §4.9 step 6)
                if (effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object)
                    foreach (var kv in effectDef.Globals.AsObject)
                    {
                        JsonValue def = kv.Value;
                        string uniform = StrOf(def, "uniform") ?? kv.Key;
                        string type = StrOf(def, "type");
                        bool hasChoices = def.Has("choices") && def.Get("choices").Kind == JsonKind.Object;
                        if ((type == "float" || type == "int") && !hasChoices)
                            pass.UniformSpecs.Add(uniform, new UniformSpec
                            {
                                Type = type,
                                Min = NumOr(def, "min", 0),
                                Max = NumOr(def, "max", 100)
                            });
                        else if (type == "int" && hasChoices)
                        {
                            bool isConditional = conditionalUniforms.Contains(uniform);
                            bool hasRange = def.Get("min") != null && def.Get("min").Kind == JsonKind.Number
                                         && def.Get("max") != null && def.Get("max").Kind == JsonKind.Number;
                            pass.UniformSpecs.Add(uniform, new UniformSpec
                            {
                                Type = "int",
                                LegacyRound = isConditional,
                                HasRange = hasRange,
                                Min = hasRange ? def.Get("min").AsNumber : 0,
                                Max = hasRange ? def.Get("max").AsNumber : 0
                            });
                        }
                        else if (type == "vec3") {
                            double[] min = Vec3Components(def, "min"), max = Vec3Components(def, "max");
                            if (min != null && max != null)
                                pass.UniformSpecs.Add(uniform, new UniformSpec { Type = "vec3", MinArray = min, MaxArray = max });
                        }
                    }

                // args -> uniforms (reference/03 §4.9 step 7)
                foreach (string argName in step.Args.Keys)
                {
                    ArgValue arg = step.Args.Get(argName);
                    if (arg != null && arg.Kind == ArgKind.Surface && IsTextureArgKind(arg.Surface.Kind)) continue;
                    if (argName == "_skip" || argName == "_id" || argName == "_seed") continue;
                    string uniformName = GlobalUniformName(effectDef, argName) ?? argName;
                    if (IsColorModeControlled(effectDef, uniformName)) continue;
                    // define-tagged globals are COMPILE-TIME defines, never runtime uniforms
                    // (reference/03 §4.5/§4.9). A define-global with no `uniform` field (e.g.
                    // noise `type`→NOISE_TYPE, `loopOffset`→LOOP_OFFSET) must NOT leak here.
                    if (defineKeys.Contains(argName) || defineKeys.Contains(uniformName)) continue;
                    if (uniformName == "volumeSize" && _inheritsUpstreamVolumeSize) continue;
                    if (uniformName == "stateSize" && _inheritsUpstreamStateSize) continue;
                    UniformValue v = ArgToUniform(arg);
                    if (v != null) { pass.Uniforms.Add(uniformName, v); pipe.Add(uniformName, v); }
                }

                // pass-level uniform wiring (reference/03 §4.9 step 8)
                JsonValue passUniforms = passDef.Get("uniforms");
                if (passUniforms != null && passUniforms.Kind == JsonKind.Object)
                    foreach (var kv in passUniforms.AsObject)
                    {
                        string uniformName = kv.Key;
                        // A NUMBER value (reference 0ed489ec, e.g. depthMerge's per-clone
                        // `runLength`) is a literal pass-level uniform override, not a global
                        // reference — bind it directly and skip the global-lookup fallbacks
                        // below (mirrors expander.js: `if (typeof globalRef === 'number') {
                        // pass.uniforms[uniformName] = globalRef; continue }`).
                        if (kv.Value.Kind == JsonKind.Number)
                        {
                            pass.Uniforms.Add(uniformName, UniformValue.Of(kv.Value.AsNumber));
                            continue;
                        }
                        string globalRef = kv.Value.Kind == JsonKind.String ? kv.Value.AsString : null;
                        if (pipe.ContainsKey(uniformName)) pass.Uniforms.Add(uniformName, pipe[uniformName]);
                        else if (globalRef != null && pipe.ContainsKey(globalRef)) pass.Uniforms.Add(uniformName, pipe[globalRef]);
                        else if (globalRef != null && effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object)
                        {
                            JsonValue gdef = effectDef.Globals.Get(globalRef);
                            if (gdef != null)
                            {
                                JsonValue gd = gdef.Get("default");
                                if (gd != null && gd.Kind != JsonKind.Null)
                                {
                                    UniformValue val = ResolveDefaultUniform(gdef, gd);
                                    if (val != null) pass.Uniforms.Add(uniformName, val);
                                }
                            }
                        }
                        // Propagate discrete-int UniformSpec onto pass-aliased uniforms so
                        // automation resolves with the canonical global's int range/rounding.
                        if (globalRef != null && !pass.UniformSpecs.ContainsKey(uniformName) &&
                            effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object)
                        {
                            JsonValue gdef = effectDef.Globals.Get(globalRef);
                            if (gdef != null && gdef.Kind == JsonKind.Object && StrOf(gdef, "type") == "int")
                            {
                                bool hasChoices = gdef.Has("choices") && gdef.Get("choices").Kind == JsonKind.Object;
                                bool isCond = conditionalUniforms.Contains(uniformName) || conditionalUniforms.Contains(globalRef);
                                bool hasRange = gdef.Get("min") != null && gdef.Get("min").Kind == JsonKind.Number
                                             && gdef.Get("max") != null && gdef.Get("max").Kind == JsonKind.Number;
                                pass.UniformSpecs.Add(uniformName, new UniformSpec
                                {
                                    Type = "int",
                                    LegacyRound = hasChoices && isCond,
                                    HasRange = hasRange || !hasChoices,
                                    Min = hasRange ? gdef.Get("min").AsNumber : (hasChoices ? 0 : NumOr(gdef, "min", 0)),
                                    Max = hasRange ? gdef.Get("max").AsNumber : (hasChoices ? 0 : NumOr(gdef, "max", 100))
                                });
                            }
                        }
                    }

                // palette expansion (reference/03 §4.9 step 9)
                ExpandPalettes(effectDef, pass, pipe);

                // inputs (reference/03 §5.1)
                MapInputs(effectDef, passDef, step, nodeId, plan, currentInput, pass, chainScopeId);

                // outputs (reference/03 §5.2 incl. last-pass fusion §5.3)
                MapOutputs(passDef, step, nodeId, plan, i, passDefs.Count, stepPos, pass, chainScopeId);

                // scoped-param propagation (reference/03 §4.9 step 12)
                foreach (var sp in scopedParamMap)
                {
                    if (pass.Uniforms.ContainsKey(sp.Key))
                    {
                        pass.Uniforms.Add(sp.Value, pass.Uniforms[sp.Key]);
                        pipe.Add(sp.Value, pass.Uniforms[sp.Key]);
                    }
                }
                if (scopedParamMap.Count > 0)
                {
                    pass.ScopedParams = new OrderedMap<string, string>();
                    foreach (var sp in scopedParamMap) pass.ScopedParams.Add(sp.Key, sp.Value);
                }

                _result.Passes.Add(pass);
            }
        }

        // --- inputs / outputs mapping (reference/03 §5) ---------------------

        private void MapInputs(EffectDefinition effectDef, JsonValue passDef, Step step, string nodeId,
                               Plan plan, string currentInput, Pass pass, string chainScopeId)
        {
            JsonValue inputs = passDef.Get("inputs");
            if (inputs == null || inputs.Kind != JsonKind.Object) return;
            // currentInput is the live pipeline cursor (set by step.from resolution or an
            // upstream _read), matching expander.js's `currentInput` local (reference/03 §5.1).
            string cur = currentInput;

            foreach (var kv in inputs.AsObject)
            {
                string uniformName = kv.Key;
                string texRef = kv.Value.Kind == JsonKind.String ? kv.Value.AsString : null;
                if (texRef == null) continue;

                bool isPipelineInput = texRef == "inputTex" ||
                    (texRef.StartsWith("o") && IntPrefixOk(texRef));

                if (isPipelineInput) { pass.Inputs.Add(uniformName, cur ?? texRef); }
                // §5.1 step 4: agent-state cursors (particle pipeline).
                else if (texRef == "inputXyz") pass.Inputs.Add(uniformName, _currentInputXyz ?? texRef);
                else if (texRef == "inputVel") pass.Inputs.Add(uniformName, _currentInputVel ?? texRef);
                else if (texRef == "inputRgba") pass.Inputs.Add(uniformName, _currentInputRgba ?? texRef);
                // §5.1 steps 2-3: 3D / geo pipeline inputs (synth3d/filter3d).
                else if (texRef == "inputTex3d") pass.Inputs.Add(uniformName, _currentInput3d ?? texRef);
                else if (texRef == "inputGeo") pass.Inputs.Add(uniformName, _currentInputGeo ?? texRef);
                else if (texRef == "noise") pass.Inputs.Add(uniformName, "global_noise");
                else if (texRef == "midiNoteGrid") pass.Inputs.Add(uniformName, "midiNoteGrid");
                else if (texRef == "feedback" || texRef == "selfTex")
                {
                    if (plan.Write != null)
                    {
                        string outName = plan.Write.Name;
                        string prefix = plan.Write.Kind == "feedback" ? "feedback" : "global";
                        pass.Inputs.Add(uniformName, prefix + "_" + outName);
                    }
                    else pass.Inputs.Add(uniformName, cur ?? "global_inputTex");
                }
                else if (effectDef.ExternalTexture != null && texRef == effectDef.ExternalTexture)
                    pass.Inputs.Add(uniformName, _stateKey != null ? (_stateKey + "_" + texRef) : (texRef + "_step_" + step.Temp));
                else if (_inlineBoundInputs.TryGetValue(texRef, out string inlineTex))
                    pass.Inputs.Add(uniformName, inlineTex);
                else if (ShouldInheritParticleSurface(effectDef, step, texRef) &&
                         ((texRef == "heightTex" && _currentParticleHeightTex != null) ||
                          (texRef == "diffuseTex" && _currentParticleDiffuseTex != null)))
                    pass.Inputs.Add(uniformName, texRef == "heightTex" ? _currentParticleHeightTex : _currentParticleDiffuseTex);
                else if (step.Args.Has(texRef))
                {
                    ArgValue arg = step.Args.Get(texRef);
                    if (arg == null) continue; // intentionally unbound
                    if (arg.Kind == ArgKind.Surface)
                    {
                        SurfaceRef s = arg.Surface;
                        if (s.Kind == "temp")
                        {
                            string key = "node_" + s.Index + "_out";
                            pass.Inputs.Add(uniformName, _textureMap.TryGetValue(key, out string tv) ? tv : null);
                        }
                        else if (s.Kind == "pipeline")
                        {
                            if (s.Name == "inputTex" || s.Name == "inputColor")
                                pass.Inputs.Add(uniformName, cur ?? s.Name);
                        }
                        else
                            pass.Inputs.Add(uniformName, s.Name == "none" ? "none" : "global_" + s.Name);
                    }
                    else if (arg.Kind == ArgKind.String)
                        pass.Inputs.Add(uniformName, ResolveGlobalSurfaceRef(arg.String));
                }
                else if (effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object &&
                         GlobalHasDefault(effectDef, texRef, out string defaultVal))
                {
                    if (defaultVal == "none") pass.Inputs.Add(uniformName, "none");
                    else if (defaultVal == "inputTex" || defaultVal == "inputColor") pass.Inputs.Add(uniformName, cur ?? defaultVal);
                    else if (SurfaceRefPattern.IsMatch(defaultVal)) pass.Inputs.Add(uniformName, "global_" + defaultVal);
                    else if (defaultVal.StartsWith("global_")) pass.Inputs.Add(uniformName, ScopeChainTex(defaultVal, chainScopeId));
                    else pass.Inputs.Add(uniformName, defaultVal);
                }
                else if (texRef.StartsWith("global_")) pass.Inputs.Add(uniformName, ScopeChainTex(texRef, chainScopeId));
                else if (texRef == "outputTex") pass.Inputs.Add(uniformName, nodeId + "_out");
                else pass.Inputs.Add(uniformName, _stateId + "_" + texRef);
            }
        }

        private void MapOutputs(JsonValue passDef, Step step, string nodeId, Plan plan, int i, int passCount,
                                int stepPos, Pass pass, string chainScopeId)
        {
            JsonValue outputs = passDef.Get("outputs");
            if (outputs == null || outputs.Kind != JsonKind.Object) return;
            foreach (var kv in outputs.AsObject)
            {
                string attachment = kv.Key;
                string texRef = kv.Value.Kind == JsonKind.String ? kv.Value.AsString : null;
                if (texRef == null) continue;
                string virtualTex;
                if (texRef == "outputTex")
                {
                    bool isLastStep = stepPos == plan.Chain.Count - 1;
                    bool isLastPass = i == passCount - 1;
                    if (isLastStep && isLastPass && plan.Write != null)
                    {
                        string outName = plan.Write.Name;
                        string prefix = plan.Write.Kind == "feedback" ? "feedback" : "global";
                        virtualTex = prefix + "_" + outName;
                        _lastWrittenSurface = outName;
                    }
                    else virtualTex = nodeId + "_out";
                    _textureMap[virtualTex] = virtualTex;
                    _textureMap[nodeId + "_out"] = virtualTex;
                }
                // §5.2: agent-state outputs → node-scoped state textures (registered so the
                // §4.10 cursor update can pick them up).
                else if (texRef == "outputXyz") { virtualTex = nodeId + "_outXyz"; _textureMap[nodeId + "_outXyz"] = virtualTex; }
                else if (texRef == "outputVel") { virtualTex = nodeId + "_outVel"; _textureMap[nodeId + "_outVel"] = virtualTex; }
                else if (texRef == "outputRgba") { virtualTex = nodeId + "_outRgba"; _textureMap[nodeId + "_outRgba"] = virtualTex; }
                // §5.2: agent-state write-back (read-modify-write the live cursor).
                else if (texRef == "inputXyz") virtualTex = _currentInputXyz ?? (nodeId + "_inputXyz");
                else if (texRef == "inputVel") virtualTex = _currentInputVel ?? (nodeId + "_inputVel");
                else if (texRef == "inputRgba") virtualTex = _currentInputRgba ?? (nodeId + "_inputRgba");
                // §5.2: 3D output → node-scoped state texture (registered for the §4.10 cursor).
                else if (texRef == "outputTex3d") { virtualTex = nodeId + "_out3d"; _textureMap[nodeId + "_out3d"] = virtualTex; }
                // §5.2: 3D / geo write-back (read-modify-write the live cursor).
                else if (texRef == "inputTex3d") virtualTex = _currentInput3d ?? (nodeId + "_inputTex3d");
                else if (texRef == "inputGeo") virtualTex = _currentInputGeo ?? (nodeId + "_inputGeo");
                else if (texRef.StartsWith("global_")) virtualTex = ScopeChainTex(texRef, chainScopeId);
                else if (texRef.StartsWith("feedback_")) virtualTex = texRef;
                else virtualTex = _stateId + "_" + texRef;
                pass.Outputs.Add(attachment, virtualTex);
            }
        }

        // --- palette expansion (reference/03 §4.9 step 9 / §7) --------------

        private void ExpandPalettes(EffectDefinition effectDef, Pass pass, OrderedMap<string, UniformValue> pipe)
        {
            if (effectDef.Globals == null || effectDef.Globals.Kind != JsonKind.Object) return;
            foreach (var kv in effectDef.Globals.AsObject)
            {
                JsonValue def = kv.Value;
                if (StrOf(def, "type") != "palette") continue;
                string uniformName = StrOf(def, "uniform") ?? kv.Key;
                if (!pass.Uniforms.ContainsKey(uniformName)) continue;
                UniformValue uv = pass.Uniforms[uniformName];
                if (uv.Kind != UniformValueKind.Number) continue;
                double index = uv.Number;
                List<KeyValuePair<string, double[]>> vecs = PaletteExpansion.ExpandVectors(index);
                if (vecs == null) continue;
                foreach (var v in vecs)
                    if (pass.Uniforms.ContainsKey(v.Key))
                    {
                        UniformValue arr = UniformValue.Of(new List<double>(v.Value));
                        pass.Uniforms.Add(v.Key, arr);
                        pipe.Add(v.Key, arr);
                    }
                int? mode = PaletteExpansion.ExpandMode(index);
                if (mode.HasValue && pass.Uniforms.ContainsKey("paletteMode"))
                {
                    UniformValue mv = UniformValue.Of((double)mode.Value);
                    pass.Uniforms.Add("paletteMode", mv);
                    pipe.Add("paletteMode", mv);
                }
            }
        }

        // --- helpers --------------------------------------------------------

        private Pass NewBlit(string id, string src, string dst, string nodeId, int? stepIndex)
        {
            var p = new Pass
            {
                Id = id,
                PassType = PassType.Blit,
                Program = "blit",
                ProgName = "blit",   // bare basename; matches the reference normalized graph (was null)
                Func = "blit",
                NodeId = nodeId,
                StepIndex = stepIndex,
                // DSL LOOPS: tag with the active iterated bracket (0 = none). The chain
                // final-blit runs after the bracket closes, so it is naturally untagged.
                LoopGroupId = _activeLoopGroupId,
                LoopIterations = _activeLoopGroupId != 0 ? _activeLoopIterations : 0
            };
            p.Inputs.Add("src", src);
            p.Outputs.Add("color", dst);
            return p;
        }

        // The blit program is registered lazily (reference/03 §2.3); the HLSL loader
        // resolves it by func=="blit" and does not need shader source, so Raw is null.
        private void EnsureBlitProgram()
        {
            if (_blitRegistered) return;
            if (!_result.Programs.ContainsKey("blit"))
                _result.Programs.Add("blit", new Program());
            _blitRegistered = true;
        }

        private static bool IsParticleTex(string name)
        {
            // Mirrors expander.js's particle-texture pattern (reference 27a2b58f):
            // global_(xyz|vel|rgba|points_trail|life_data|[a-z]+_base_color).
            if (name == null) return false;
            if (name == "global_xyz" || name == "global_vel" || name == "global_rgba" ||
                name == "global_points_trail" || name == "global_life_data")
                return true;
            if (!name.StartsWith("global_") || !name.EndsWith("_base_color")) return false;
            string behavior = name.Substring("global_".Length, name.Length - "global_".Length - "_base_color".Length);
            if (behavior.Length == 0) return false;
            foreach (char c in behavior)
                if (!(c >= 'a' && c <= 'z')) return false;
            return true;
        }
        // Mirrors expander.js TEXTURE_ARG_KINDS (upstream ad984822): every surface-ref
        // kind, including "pipeline" (a surface global defaulted to inputTex/inputColor
        // by the validator) and the 3D "vol"/"geo" kinds. Texture args are skipped by
        // the uniform loops and handled by the colorMode first pass / pass-input wiring.
        private static bool IsTextureArgKind(string kind)
        {
            return kind == "temp" || kind == "output" || kind == "source" || kind == "feedback" ||
                   kind == "vol" || kind == "geo" ||
                   kind == "xyz" || kind == "vel" || kind == "rgba" || kind == "pipeline";
        }

        private static string GlobalUniformName(EffectDefinition def, string argName)
        {
            if (def.Globals == null || def.Globals.Kind != JsonKind.Object) return null;
            JsonValue g = def.Globals.Get(argName);
            return g != null ? StrOf(g, "uniform") : null;
        }
        private static string GlobalColorModeUniform(EffectDefinition def, string argName)
        {
            if (def.Globals == null || def.Globals.Kind != JsonKind.Object) return null;
            JsonValue g = def.Globals.Get(argName);
            return g != null ? StrOf(g, "colorModeUniform") : null;
        }
        private static bool IsColorModeControlled(EffectDefinition def, string uniformName)
        {
            if (def.Globals == null || def.Globals.Kind != JsonKind.Object) return false;
            foreach (var kv in def.Globals.AsObject)
                if (StrOf(kv.Value, "colorModeUniform") == uniformName) return true;
            return false;
        }
        private static bool GlobalHasDefault(EffectDefinition def, string name, out string defaultVal)
        {
            defaultVal = null;
            JsonValue g = def.Globals.Get(name);
            if (g == null) return false;
            JsonValue d = g.Get("default");
            if (d == null || d.Kind == JsonKind.Null) return false;
            defaultVal = d.Kind == JsonKind.String ? d.AsString : null;
            return defaultVal != null;
        }

        private static UniformValue ArgToUniform(ArgValue arg)
        {
            if (arg == null) return null;
            switch (arg.Kind)
            {
                case ArgKind.Number: return UniformValue.Of(arg.Number);
                case ArgKind.Bool: return UniformValue.Of(arg.Bool);
                case ArgKind.String: return UniformValue.Of(arg.String);
                case ArgKind.NumberArray: return UniformValue.Of(new List<double>(arg.NumberArray));
                case ArgKind.Wrapped:
                    // Automation config (Oscillator/Midi/Audio). The validator resolves
                    // each descriptor to a JsonValue config; carry it verbatim as an
                    // Object uniform so the runtime UniformBinder evaluates it recursively
                    // per-frame (reference/04 §10.4).
                    if (arg.Wrapped is JsonValue jv) return UniformValue.OfObject(jv);
                    throw new NotImplementedException("non-JSON wrapped uniform values are not implemented (reference/03 §1.1).");
                default: return null;
            }
        }

        // Resolve a global's default to a UniformValue; member-string defaults resolve to
        // their enum int (reference/03 §4.7).
        private static UniformValue ResolveDefaultUniform(JsonValue def, JsonValue dflt)
        {
            string type = StrOf(def, "type");
            if (dflt.Kind == JsonKind.Number) return UniformValue.Of(dflt.AsNumber);
            if (dflt.Kind == JsonKind.Bool) return UniformValue.Of(dflt.AsBool);
            if (dflt.Kind == JsonKind.Array)
            {
                var nums = new List<double>();
                bool ok = true;
                foreach (JsonValue e in dflt.AsArray)
                    if (e.Kind == JsonKind.Number) nums.Add(e.AsNumber); else { ok = false; break; }
                if (ok) return UniformValue.Of(nums);
                return UniformValue.OfObject(dflt);
            }
            if (dflt.Kind == JsonKind.String)
            {
                if (type == "member")
                {
                    var path = new List<string>(dflt.AsString.Split('.'));
                    double? resolved = ResolveEnumNumberStatic(path);
                    if (resolved.HasValue) return UniformValue.Of(resolved.Value);
                }
                return UniformValue.Of(dflt.AsString);
            }
            return null;
        }

        // resolveEnum over the std/project enum tree (reference/03 §1 resolveEnum). The
        // expander only walks the enum tree (no symbols), matching expander.js.
        private static double? ResolveEnumNumberStatic(IReadOnlyList<string> path)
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

        private static string ResolveGlobalSurfaceRef(string name)
        {
            if (name == "none") return "none";
            if (name.StartsWith("global_")) return name;
            if (SurfaceRefPattern.IsMatch(name)) return "global_" + name;
            return name;
        }

        private static CoopGroupResource FindCooperatingGroupResource(EffectDefinition effectDef, string texName)
        {
            if (effectDef == null || string.IsNullOrEmpty(texName)) return null;
            if (effectDef.CooperatingGroups != null && effectDef.CooperatingGroups.Kind == JsonKind.Array)
            {
                foreach (JsonValue entry in effectDef.CooperatingGroups.AsArray)
                {
                    if (entry == null || entry.Kind != JsonKind.Object) continue;
                    JsonValue res = entry.Get("resources");
                    if (res != null && res.Kind == JsonKind.Object && res.Has(texName))
                    {
                        return new CoopGroupResource
                        {
                            Group = StrOf(entry, "group"),
                            Role = StrOf(entry, "role"),
                            ResourceRole = StrOf(res, texName)
                        };
                    }
                }
                return null;
            }
            // Legacy bundled 1.x fallback applies only to points/render definitions predating v2 metadata.
            if (effectDef.Tiling != null || effectDef.LoopLevel != null || effectDef.Format != null)
                return null;
            if (effectDef.Namespace != "points" && effectDef.Namespace != "render")
                return null;
            if (texName == "global_xyz" || texName == "global_vel" || texName == "global_rgba")
            {
                bool creates = effectDef.Textures != null && effectDef.Textures.Kind == JsonKind.Object && effectDef.Textures.Has("global_xyz");
                return new CoopGroupResource { Group = "particles", Role = creates ? "owner" : "reader-writer", ResourceRole = "read-write" };
            }
            if (texName == "global_accum")
            {
                bool writes = effectDef.Textures != null && effectDef.Textures.Kind == JsonKind.Object && effectDef.Textures.Has("global_accum");
                if (!writes && effectDef.Passes != null && effectDef.Passes.Kind == JsonKind.Array)
                {
                    foreach (JsonValue p in effectDef.Passes.AsArray)
                    {
                        JsonValue outs = p?.Get("outputs");
                        if (outs != null && outs.Kind == JsonKind.Object)
                            foreach (var kv in outs.AsObject)
                                if (kv.Value != null && kv.Value.Kind == JsonKind.String && kv.Value.AsString == "global_accum")
                                    writes = true;
                    }
                }
                return new CoopGroupResource { Group = "loop", Role = writes ? "writer" : "reader", ResourceRole = writes ? "read-write" : "read" };
            }
            if (IsLegacyMeshGlobal(texName))
            {
                bool hostFilled = !string.IsNullOrEmpty(effectDef.ExternalMesh);
                return new CoopGroupResource { Group = "mesh", Role = hostFilled ? "host-filled" : "reader", ResourceRole = hostFilled ? "host-filled" : "read" };
            }
            return null;
        }

        private static bool IsLegacyMeshGlobal(string name)
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith("global_mesh", StringComparison.Ordinal)) return false;
            const int prefixLen = 11;
            if (name.Length <= prefixLen + 1) return false;
            char slot = name[prefixLen];
            if (slot < '0' || slot > '7') return false;
            string suffix = name.Substring(prefixLen + 1);
            return suffix == "_positions" || suffix == "_normals";
        }

        private Dictionary<string, CoopGroupInfo> CollectChainCooperatingGroups(List<Step> chain, string chainScopeId)
        {
            var groups = new Dictionary<string, CoopGroupInfo>();
            foreach (Step step in chain)
            {
                if (step.Builtin) continue;
                ArgValue skip = step.Args.Get("_skip");
                if (skip != null && skip.Kind == ArgKind.Bool && skip.Bool) continue;
                EffectDefinition eff = _reg.GetEffect(step.Op);
                if (eff == null) continue;
                ArgValue idArg = step.Args.Get("_id");
                string identity = (idArg != null && idArg.Kind == ArgKind.String && !string.IsNullOrEmpty(idArg.String) && !step.IdDuplicate)
                    ? idArg.String : null;
                string stateKey = identity != null ? ElementStateKey(identity, step.Op) : null;
                var entries = new List<(string grp, string role)>();
                if (eff.CooperatingGroups != null && eff.CooperatingGroups.Kind == JsonKind.Array)
                {
                    foreach (JsonValue e in eff.CooperatingGroups.AsArray)
                        if (e != null && e.Kind == JsonKind.Object)
                            entries.Add((StrOf(e, "group"), StrOf(e, "role")));
                }
                else
                {
                    if (eff.Namespace == "render" && eff.Func == "loopBegin") entries.Add(("loop", "writer"));
                    else if (eff.Namespace == "render" && eff.Func == "loopEnd") entries.Add(("loop", "reader"));
                    else if (eff.Namespace == "render" && eff.Func == "meshLoader") entries.Add(("mesh", "writer"));
                    else if (eff.Namespace == "render" && eff.Func == "meshRender") entries.Add(("mesh", "reader"));
                }
                foreach (var (grp, role) in entries)
                {
                    if (string.IsNullOrEmpty(grp) || grp == "particles") continue;
                    bool isOwner = role != null && GroupOwnerRoles.Contains(role);
                    if (!groups.TryGetValue(grp, out CoopGroupInfo existing))
                    {
                        groups[grp] = new CoopGroupInfo
                        {
                            ScopeId = (isOwner && stateKey != null) ? stateKey : chainScopeId,
                            OwnerStep = isOwner ? (int?)step.Temp : null
                        };
                    }
                    else if (isOwner && !existing.OwnerStep.HasValue)
                    {
                        if (stateKey != null) existing.ScopeId = stateKey;
                        existing.OwnerStep = step.Temp;
                    }
                }
            }
            return groups;
        }

        private string PrivateGlobalScope(string texName, string chainScopeId)
        {
            if (_stateKey != null) return _stateKey;
            if (_nodePrivateScopes.TryGetValue(texName, out string cached)) return cached;
            string scope;
            if (!_seenPrivateGlobals.TryGetValue(texName, out string claimant) || claimant == _scopeNodeId)
            {
                _seenPrivateGlobals[texName] = _scopeNodeId;
                scope = chainScopeId;
            }
            else
            {
                scope = chainScopeId + "_" + _scopeNodeId;
            }
            _nodePrivateScopes[texName] = scope;
            return scope;
        }

        private string ResolveSurfaceArg(ArgValue arg, string currentInput)
        {
            if (arg == null) return null;
            if (arg.Kind == ArgKind.Surface && arg.Surface != null)
            {
                SurfaceRef s = arg.Surface;
                if (s.Kind == "temp") return _textureMap.TryGetValue("node_" + s.Index + "_out", out string tv) ? tv : null;
                if (s.Kind == "pipeline" && (s.Name == "inputTex" || s.Name == "inputColor")) return currentInput ?? s.Name;
                if (s.Name == "none") return null;
                return "global_" + s.Name;
            }
            if (arg.Kind == ArgKind.String)
                return arg.String == "none" ? null : ResolveGlobalSurfaceRef(arg.String);
            return null;
        }

        private bool IsParticleForwardedFlag(string globalName, string uniformName)
        {
            return _currentParticlePipelineId != null &&
                ((globalName == "heightTex" && uniformName == "fieldActive") ||
                 (globalName == "diffuseTex" && uniformName == "diffuseActive"));
        }

        private bool IsExplicitSurfaceArg(EffectDefinition effectDef, Step step, string paramName)
        {
            if (_inlineBoundInputs.ContainsKey(paramName)) return true;
            if (!step.Args.Has(paramName)) return false;
            if (step.ExplicitSurfaceArgs != null && step.ExplicitSurfaceArgs.Contains(paramName)) return true;
            ArgValue arg = step.Args.Get(paramName);
            JsonValue gdef = (effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object) ? effectDef.Globals.Get(paramName) : null;
            string defVal = StrOf(gdef, "default");
            if (defVal == "none")
                return !((arg != null && arg.Kind == ArgKind.String && arg.String == "none") ||
                         (arg != null && arg.Kind == ArgKind.Surface && arg.Surface != null && arg.Surface.Name == "none"));
            if (defVal == "inputTex" || defVal == "inputColor")
                return !((arg != null && arg.Kind == ArgKind.String && arg.String == defVal) ||
                         (arg != null && arg.Kind == ArgKind.Surface && arg.Surface != null && arg.Surface.Kind == "pipeline" && arg.Surface.Name == defVal));
            return true;
        }

        private bool ShouldInheritParticleSurface(EffectDefinition effectDef, Step step, string paramName)
        {
            return _currentParticlePipelineId != null &&
                !_createsParticleTextures &&
                (paramName == "heightTex" || paramName == "diffuseTex") &&
                effectDef.Globals != null && effectDef.Globals.Kind == JsonKind.Object &&
                StrOf(effectDef.Globals.Get(paramName), "type") == "surface" &&
                !IsExplicitSurfaceArg(effectDef, step, paramName);
        }

        // scopeParticleTex (reference/03 §6.1): a particle texture is scoped by the active
        // particle-pipeline id; if no pipeline is active it is left unchanged (NOT chain-scoped).
        private string ScopeParticleTex(string name)
        {
            if (_currentParticlePipelineId != null && IsParticleTex(name))
                return name + "_" + _currentParticlePipelineId;
            return name;
        }

        private string ScopeChainTex(string texName, string chainScopeId)
        {
            if (_legacy1x)
            {
                if (IsParticleTex(texName)) return ScopeParticleTex(texName);
                if (texName.StartsWith("global_")) return texName + "_" + GlobalScope(texName, chainScopeId);
                return texName;
            }
            if (!texName.StartsWith("global_")) return texName;
            CoopGroupResource groupDecl = FindCooperatingGroupResource(_currentEffectDef, texName);
            if (groupDecl != null)
            {
                if (groupDecl.Group == "particles")
                {
                    string pScope = _currentParticlePipelineId ?? PrivateGlobalScope(texName, chainScopeId);
                    return texName + "_" + pScope;
                }
                string gScope = (_chainCooperatingGroups.TryGetValue(groupDecl.Group, out CoopGroupInfo gi) && gi != null)
                    ? gi.ScopeId : chainScopeId;
                return texName + "_" + gScope;
            }
            return texName + "_" + PrivateGlobalScope(texName, chainScopeId);
        }

        // collectGlobalTextureUsers (noisemaker@cf95f49c): for each global_ texture, the
        // distinct effects of the chain (builtins and skipped steps excluded) that name
        // it as a texture, a 3D texture, a global default, an output declaration or a
        // pass input or output.
        private Dictionary<string, HashSet<EffectDefinition>> CollectGlobalTextureUsers(List<Step> chain)
        {
            var users = new Dictionary<string, HashSet<EffectDefinition>>();
            var effects = new HashSet<EffectDefinition>();
            foreach (Step step in chain)
            {
                if (step.Builtin) continue;
                ArgValue skip = step.Args.Get("_skip");
                if (skip != null && skip.Kind == ArgKind.Bool && skip.Bool) continue;
                EffectDefinition effect = _reg.GetEffect(step.Op);
                if (effect == null || !effects.Add(effect)) continue;
                var refs = new List<string>();
                AddObjectKeys(effect.Textures, refs);
                AddObjectKeys(effect.Textures3d, refs);
                if (effect.Globals != null && effect.Globals.Kind == JsonKind.Object)
                    foreach (var g in effect.Globals.AsObject) refs.Add(StrOf(g.Value, "default"));
                refs.Add(effect.OutputTex);
                refs.Add(effect.OutputTex3d);
                refs.Add(effect.OutputGeo);
                refs.Add(effect.OutputXyz);
                refs.Add(effect.OutputVel);
                refs.Add(effect.OutputRgba);
                if (effect.Passes != null && effect.Passes.Kind == JsonKind.Array)
                    foreach (JsonValue pass in effect.Passes.AsArray)
                    {
                        AddObjectStrings(pass.Get("inputs"), refs);
                        AddObjectStrings(pass.Get("outputs"), refs);
                    }
                foreach (string texRef in refs)
                {
                    if (texRef == null || !texRef.StartsWith("global_")) continue;
                    if (!users.TryGetValue(texRef, out HashSet<EffectDefinition> set))
                        users[texRef] = set = new HashSet<EffectDefinition>();
                    set.Add(effect);
                }
            }
            return users;
        }

        // The textures an effect owns: its declared 2D and 3D textures and every pass output.
        private static HashSet<string> OwnedTextures(EffectDefinition effectDef)
        {
            var refs = new List<string>();
            AddObjectKeys(effectDef.Textures, refs);
            AddObjectKeys(effectDef.Textures3d, refs);
            if (effectDef.Passes != null && effectDef.Passes.Kind == JsonKind.Array)
                foreach (JsonValue pass in effectDef.Passes.AsArray) AddObjectStrings(pass.Get("outputs"), refs);
            var owned = new HashSet<string>();
            foreach (string texRef in refs) if (texRef != null) owned.Add(texRef);
            return owned;
        }

        private static void AddObjectKeys(JsonValue obj, List<string> refs)
        {
            if (obj == null || obj.Kind != JsonKind.Object) return;
            foreach (var kv in obj.AsObject) refs.Add(kv.Key);
        }

        private static void AddObjectStrings(JsonValue obj, List<string> refs)
        {
            if (obj == null || obj.Kind != JsonKind.Object) return;
            foreach (var kv in obj.AsObject)
                if (kv.Value != null && kv.Value.Kind == JsonKind.String) refs.Add(kv.Value.AsString);
        }

        // A global_ texture that only this effect of the chain names, and that it owns,
        // is private state. Read-only globals can be external uploads, whose bindings
        // keep the chain scope.
        private bool IsPrivateGlobal(string texName)
        {
            if (_legacy1x)
            {
                return _ownedTextures != null && _ownedTextures.Contains(texName) &&
                    _globalTextureUsers != null &&
                    _globalTextureUsers.TryGetValue(texName, out HashSet<EffectDefinition> users) && users.Count == 1;
            }
            return FindCooperatingGroupResource(_currentEffectDef, texName) == null;
        }

        private string GlobalScope(string texName, string chainScopeId)
        {
            return IsPrivateGlobal(texName) ? _instanceScopeId : chainScopeId;
        }

        // The first node to size from a chain-scoped param keeps its name; any other node,
        // of the same effect or another, that sizes private state from it gets its own.
        private string ClaimSizeParam(string scopedParam, bool isPrivate)
        {
            bool claimed = _sizeParamOwners.TryGetValue(scopedParam, out string owner);
            if (!claimed) _sizeParamOwners[scopedParam] = _scopeNodeId;
            return isPrivate && claimed && owner != _scopeNodeId ? scopedParam + "_" + _scopeNodeId : scopedParam;
        }

        // §4.10 effect-level agent-state passthrough. `decl` is the effect's
        // outputXyz/Vel/Rgba; `outKey` is `${nodeId}_outXyz` etc. Skips when a pass already
        // produced outKey. `reuseKeyword` (=='inputXyz'...) reuses the live cursor; global_
        // is scope-resolved; else node-local.
        private void ApplyAgentPassthrough(string decl, string outKey, string nodeId, string chainScopeId,
                                           string reuseKeyword, ref string cursor)
        {
            if (decl == null || _textureMap.ContainsKey(outKey)) return;
            string vtid;
            if (decl == reuseKeyword) vtid = cursor;
            else if (decl.StartsWith("global_")) vtid = ScopeChainTex(decl, chainScopeId);
            else vtid = nodeId + "_" + decl;
            if (vtid == null) return;
            _textureMap[outKey] = vtid;
            cursor = vtid;
        }

        private static bool DimReferencesParam(Dim d)
        {
            return d != null && (d.Kind == DimKind.Param || d.Kind == DimKind.ScreenDivide);
        }

        // Rewrite a {param}/{screenDivide} dim to a chain-scoped param name and record it.
        // texName (reference 0ed489ec): a `stateSize` dim on a NON-global texture prefers the
        // originating particle-pipeline id over the ordinary scope suffix when one is active —
        // e.g. pointsBillboardRender's depthOrderA/depthOrderB sort buffers aren't themselves
        // particle-state textures (IsParticleTex is false, so CollectTextures's own
        // particleScoped/scopeSuffix computation falls back to the chain scope), but their
        // `{stateSize}` dim still needs to resolve to the SAME stateSize the upstream
        // pointsEmit established, not a same-named-but-different chain-scoped default. Pass
        // null (viewport dims) to skip this override; it never applies to volumeSize dims
        // (scoped separately by the caller before this function sees them).
        // chainSizeParam (texture dims only) maps the scoped name of every other param
        // dim, volumeSize excepted, to the name of the node that claims it.
        private Dim ScopeDimSpec(Dim d, string scopeSuffix, OrderedMap<string, string> scopedParamMap, string texName = null,
                                 Func<string, string> chainSizeParam = null)
        {
            if (d == null) return null;
            if (d.Kind == DimKind.Param && d.Param != null)
            {
                if (d.Param == "volumeSize")
                {
                    string scopedVol = _stepVolumeSizeParam ?? ("volumeSize_" + scopeSuffix);
                    if (!d.Inherit) scopedParamMap.Add("volumeSize", scopedVol);
                    return Dim.FromParam(scopedVol, d.ParamDefault, d.Multiply, d.Power, d.DefaultValue, d.Inherit);
                }
                bool inheritsEmitterStateSize = d.Param == "stateSize" && _currentParticlePipelineId != null && !_createsParticleTextures && texName != null;
                string dimensionScope = inheritsEmitterStateSize ? _currentParticlePipelineId : scopeSuffix;
                string scoped = d.Param + "_" + dimensionScope;
                if (!inheritsEmitterStateSize && chainSizeParam != null)
                    scoped = chainSizeParam(scoped);
                if (!inheritsEmitterStateSize) scopedParamMap.Add(d.Param, scoped);
                return Dim.FromParam(scoped, d.ParamDefault, d.Multiply, d.Power, d.DefaultValue, d.Inherit);
            }
            if (d.Kind == DimKind.ScreenDivide && d.ScreenDivide != null)
            {
                string scoped = d.ScreenDivide + "_" + scopeSuffix;
                if (chainSizeParam != null) scoped = chainSizeParam(scoped);
                scopedParamMap.Add(d.ScreenDivide, scoped);
                return Dim.FromScreenDivide(scoped, d.DefaultValue);
            }
            return d;
        }

        private static TextureSpec CloneTextureSpec(TextureSpec s)
        {
            if (s == null) return null;
            return new TextureSpec
            {
                Width = s.Width,
                Height = s.Height,
                Depth = s.Depth,
                Is3D = s.Is3D,
                Format = s.Format,
                Filter = s.Filter,
                Mipmaps = s.Mipmaps,
                Persistent = s.Persistent
            };
        }

        private static Dim RewriteVolumeDim(Dim d, Dictionary<string, VolumeSource> resolvedVolumes)
        {
            if (d == null || d.Kind != DimKind.Param || d.Param == null) return d;
            if (resolvedVolumes.TryGetValue(d.Param, out VolumeSource src))
                return Dim.FromParam(src.Param, d.ParamDefault, d.Multiply, d.Power, d.DefaultValue, d.Inherit);
            return d;
        }

        private VolumeSource ResolveVolumeSource(string param, HashSet<string> visited)
        {
            if (param == null || !visited.Add(param)) return null;
            _readVolumes.TryGetValue(param, out VolumeRead read);
            VolumeSource writer = read != null ? read.Writer : null;
            if (writer == null && read != null && read.Surface != null)
                _writtenVolumes.TryGetValue(read.Surface, out writer);
            if (writer == null || writer.Param == param) return null;
            return ResolveVolumeSource(writer.Param, visited) ?? writer;
        }

        private TextureSpec ResolveExportedTextureSpec(string id, HashSet<string> visited)
        {
            if (!visited.Add(id))
                return _result.TextureSpecs.TryGetValue(id, out TextureSpec existing) ? existing : null;
            if (!_exportedTextures.TryGetValue(id, out string source) || string.IsNullOrEmpty(source) || source == id)
                return _result.TextureSpecs.TryGetValue(id, out TextureSpec own) ? own : null;
            TextureSpec spec = ResolveExportedTextureSpec(source, visited);
            if (spec != null)
                _result.TextureSpecs.Add(id, CloneTextureSpec(spec));
            return _result.TextureSpecs.TryGetValue(id, out TextureSpec resolved) ? resolved : null;
        }

        private void ResolveVolumeHandoffs()
        {
            if (_readVolumes.Count == 0 && _exportedTextures.Count == 0) return;

            var resolvedVolumes = new Dictionary<string, VolumeSource>();
            foreach (string param in _readVolumes.Keys)
            {
                VolumeSource src = ResolveVolumeSource(param, new HashSet<string>());
                if (src != null) resolvedVolumes[param] = src;
            }

            foreach (string id in _exportedTextures.Keys)
                ResolveExportedTextureSpec(id, new HashSet<string>());

            if (resolvedVolumes.Count == 0) return;

            foreach (var kv in _result.TextureSpecs)
            {
                TextureSpec spec = kv.Value;
                if (spec == null) continue;
                spec.Width = RewriteVolumeDim(spec.Width, resolvedVolumes);
                spec.Height = RewriteVolumeDim(spec.Height, resolvedVolumes);
                spec.Depth = RewriteVolumeDim(spec.Depth, resolvedVolumes);
            }

            foreach (Pass pass in _result.Passes)
            {
                pass.ViewportX = RewriteVolumeDim(pass.ViewportX, resolvedVolumes);
                pass.ViewportY = RewriteVolumeDim(pass.ViewportY, resolvedVolumes);
                pass.ViewportWidth = RewriteVolumeDim(pass.ViewportWidth, resolvedVolumes);
                pass.ViewportHeight = RewriteVolumeDim(pass.ViewportHeight, resolvedVolumes);

                foreach (var kv in resolvedVolumes)
                {
                    if (!pass.Uniforms.ContainsKey(kv.Key)) continue;
                    pass.Uniforms.Remove(kv.Key);
                    pass.Uniforms.Add(kv.Value.Param, kv.Value.Value);
                    pass.Uniforms.Add("volumeSize", kv.Value.Value);
                    if (pass.ScopedParams != null &&
                        pass.ScopedParams.TryGetValue("volumeSize", out string sp) && sp == kv.Key)
                    {
                        pass.ScopedParams.Add("volumeSize", kv.Value.Param);
                    }
                }
            }
        }

        private static bool HasAny(JsonValue obj)
        {
            if (obj == null || obj.Kind != JsonKind.Object) return false;
            foreach (var _ in obj.AsObject) return true;
            return false;
        }

        private static bool IntPrefixOk(string texRef)
        {
            // mirrors !isNaN(parseInt(texRef.slice(1))) — at least one leading digit.
            if (texRef.Length < 2) return false;
            char c = texRef[1];
            return c >= '0' && c <= '9';
        }

        // --- JSON dim / texture parsing (delegates to GraphLoader semantics) ---

        private static TextureSpec ParseTextureSpec(JsonValue s, bool is3d)
        {
            var spec = new TextureSpec
            {
                Width = GraphLoader.ParseDim(s.Get("width")),
                Height = GraphLoader.ParseDim(s.Get("height")),
                Is3D = s.Has("is3D") && s.Get("is3D").Kind == JsonKind.Bool && s.Get("is3D").AsBool,
                Format = StrOf(s, "format")
            };
            JsonValue depth = s.Get("depth");
            if (depth != null && depth.Kind != JsonKind.Null) spec.Depth = GraphLoader.ParseDim(depth);
            // GAP-004 texture policies (noisemaker@2f47612c2904): definition-level data
            // contract. Branch on the EFFECTIVE is3D (container flag or authored
            // spec.is3D), mirroring compiler.js extractTextureSpecs which keys on
            // effectSpec.is3D — the per-texture-spec flag carried through the
            // expander (3D-container entries arrive as {...spec, is3D:true}; 2D
            // entries verbatim, so an authored spec-level is3D behaves the same):
            // `filter` is a 3D policy ("nearest"/"linear");
            // `mipmaps`/`persistent` are 2D-only allocation policies. Upstream
            // enforces placement at authoring time (effect-validator.js rejects
            // filter outside textures3d), so converted effect JSON never reaches
            // this compiler with an out-of-place field; the edge case below only
            // exercises extractTextureSpecs's own is3D-keyed branch, which the
            // C# Expander mirrors exactly. The converter (convert-definitions.mjs)
            // branches on the same (container || spec.is3D) condition.
            bool effective3d = is3d || spec.Is3D;
            // Upstream constrains values at authoring time (effect-validator.js
            // TEXTURE_FILTERS = 'nearest'|'linear'); the C# carry-through keeps
            // the same whitelist so hand-authored graphs cannot smuggle other
            // values past the loader.
            JsonValue filter = s.Get("filter");
            if (effective3d && filter != null && filter.Kind == JsonKind.String &&
                (filter.AsString == "nearest" || filter.AsString == "linear"))
                spec.Filter = filter.AsString;
            if (!effective3d)
            {
                JsonValue mipmaps = s.Get("mipmaps");
                if (mipmaps != null && mipmaps.Kind == JsonKind.Bool)
                    spec.Mipmaps = mipmaps.AsBool;
                JsonValue persistent = s.Get("persistent");
                if (persistent != null && persistent.Kind == JsonKind.Bool)
                    spec.Persistent = persistent.AsBool;
            }
            // default 'screen' when width/height absent (compiler.js extractTextureSpecs).
            if (spec.Width == null) spec.Width = Dim.FromScreen();
            if (spec.Height == null) spec.Height = Dim.FromScreen();
            return spec;
        }

        // conditions (runIf/skipIf, reference 0ed489ec §4.9): { runIf: [{uniform, equals}],
        // skipIf: [...] } -> PassConditions. Returns null when the pass declares neither
        // list (matches the reference's `pass.conditions = passDef.conditions`, which is
        // undefined for a pass with no `conditions` key).
        private static PassConditions ParseConditions(JsonValue conditions)
        {
            if (conditions == null || conditions.Kind != JsonKind.Object) return null;
            List<PassCondition> runIf = ParseConditionList(conditions.Get("runIf"));
            List<PassCondition> skipIf = ParseConditionList(conditions.Get("skipIf"));
            if (runIf == null && skipIf == null) return null;
            return new PassConditions { RunIf = runIf, SkipIf = skipIf };
        }

        private static List<PassCondition> ParseConditionList(JsonValue arr)
        {
            if (arr == null || arr.Kind != JsonKind.Array) return null;
            var list = new List<PassCondition>();
            foreach (JsonValue entry in arr.AsArray)
            {
                string uniform = StrOf(entry, "uniform");
                JsonValue eq = entry.Get("equals");
                if (uniform == null || eq == null || eq.Kind != JsonKind.Number) continue;
                list.Add(new PassCondition { Uniform = uniform, EqualsValue = eq.AsNumber });
            }
            return list;
        }

        private static string StrOf(JsonValue obj, string key)
        {
            if (obj == null) return null;
            JsonValue v = obj.Get(key);
            return (v != null && v.Kind == JsonKind.String) ? v.AsString : null;
        }
        private static double NumOr(JsonValue obj, string key, double fallback)
        {
            JsonValue v = obj.Get(key);
            return (v != null && v.Kind == JsonKind.Number) ? v.AsNumber : fallback;
        }
        private static double? NumDefault(JsonValue def)
        {
            JsonValue d = def.Get("default");
            if (d == null) return null;
            if (d.Kind == JsonKind.Number) return d.AsNumber;
            if (d.Kind == JsonKind.Bool) return d.AsBool ? 1 : 0;
            return null;
        }
        private static int? NullableInt(JsonValue obj, string key)
        {
            JsonValue v = obj.Get(key);
            if (v == null || v.Kind != JsonKind.Number) return null;
            return (int)v.AsNumber;
        }

        // JS String(number): integer-valued doubles print without ".0".
        private static string JsNumberString(double v)
        {
            if (v == Math.Floor(v) && !double.IsInfinity(v))
                return ((long)v).ToString(CultureInfo.InvariantCulture);
            return v.ToString("R", CultureInfo.InvariantCulture);
        }

        private static double[] Vec3Components(JsonValue def, string key)
        {
            JsonValue v = def.Get(key);
            if (v == null) return null;
            if (v.Kind == JsonKind.Number) { double n = v.AsNumber; return new[] { n, n, n }; }
            if (v.Kind == JsonKind.Array) {
                List<JsonValue> items = v.AsArray;
                if (items.Count != 3) return null;
                double[] outv = new double[3];
                for (int i = 0; i < 3; i++) {
                    if (items[i].Kind != JsonKind.Number) return null;
                    outv[i] = items[i].AsNumber;
                }
                return outv;
            }
            return null;
        }
    }
}
