// NMPipeline.cs — execute the graph and present its selected surface.
// Feedback graphs run fixed simulation steps before the render-time passes.
// Stateless and legacy graphs execute their passes in graph order.
//
// "Compile programs" is a no-op in Unity (shaders are precompiled assets); init
// instead validates that the registry resolves a Shader for every pass.
//
// Texture resolution (ITextureResolver): graph texIds map to RenderTextures as:
//   * "global_<name>_read"/"_write" handled implicitly: a pass input "global_<name>"
//     resolves to the surface's CURRENT FRAME-READ texture; a pass output
//     "global_<name>" resolves to the surface's CURRENT FRAME-WRITE texture.
//   * "none"/null -> handled by the backend (black).
//   * other texIds -> the pooled phys_N RT via graph.allocations (else the texId RT).

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using Noisemaker.Hlsl.Compiler;
using Noisemaker.Hlsl.Compiler.Graph;

namespace Noisemaker.Hlsl
{
    public sealed class NMPipeline : ITextureResolver
    {
        // Normalized wrap delta: one 60fps frame mapped onto a 10s loop (reference §10.2).
        private const float WrapDelta = 1f / 60f / 10f;

        public RenderGraph Graph { get; private set; }

        private readonly TextureStore _store;
        private readonly SurfaceManager _surfaces;
        private readonly NMShaderRegistry _registry;
        private readonly UniformBinder _binder;
        private readonly NMRenderBackend _backend;
        private readonly NMMeshData _meshData; // uploadMeshData path (mesh surfaces)
        private readonly NMSinkManager _sinkManager;
        private readonly EffectRegistry _effectRegistry;
        private readonly Dictionary<string, OverlayJob> _overlayJobs =
            new Dictionary<string, OverlayJob>();
        private System.Exception _overlayFailure;

        private sealed class OverlayJob
        {
            public string NodeId, TextureId, EffectKey;
            public int Width, Height;
            public double Density, Seed;
            public long DueTicks;
            public CancellationTokenSource Cancellation;
            public Task<Color32[]> Task;
        }

        private int _width, _height;
        public int Width { get { return _width; } }
        public int Height { get { return _height; } }

        public int FrameIndex { get; private set; }
        private float _lastTime;
        private readonly SimulationClock _clock = new SimulationClock();
        private SimulationPasses _simulation;
        private double _loopDuration = 10.0;
        private bool _loopRunning;
        private int _phaseFrame;
        private float _phaseDeltaTime;

        // Tile / scale state (tiled hi-res export). Defaults: no tiling.
        private Vector2? _tileOffset;
        private Vector2? _fullResolution;
        private float _renderScale = 1f;

        // Live global uniform values (mutable host-set + engine). Used for repeat
        // count resolution, conditions, and dimension param lookups.
        private readonly Dictionary<string, double> _globalUniforms =
            new Dictionary<string, double>();

        // Reused command buffer.
        private readonly CommandBuffer _cmd;

        // Cached uniform-lookup delegate (avoids a per-frame method-group allocation).
        private readonly System.Func<string, double?> _uniformLookup;
        private readonly HashSet<string> _warnedVolumeClamps = new HashSet<string>();
        // GAP-006 poolability set (noisemaker@6113da00 + 95743621): virtual texIds
        // that may share their graph.allocations phys slot. Recomputed whenever
        // surfaces/pool are recreated (after MRT format demotion, matching the
        // reference's "after applyMrtFormatBudget()" ordering).
        private HashSet<string> _poolable;

        // Names whose pass-uniform value exists but is nonnumeric in the JS
        // sense (Number(value) is NaN): automation/Func configs and arrays the
        // runtime never evaluates. The reference resolveDimension
        // (noisemaker@247f452b) falls back to the texture spec's numeric
        // default for these so backends never allocate a NaN size; this port's
        // numeric uniform lookup never sees them, so their presence is tracked
        // here and consulted by TextureStore.ResolveDimension.
        private readonly HashSet<string> _nonnumericUniforms = new HashSet<string>();

        private int _maxTextureSize;
        private bool _disposed;

        public NMPipeline(RenderGraph graph, EffectRegistry effectRegistry = null, Legacy1xStore legacyStore = null)
        {
            Graph = graph;
            _effectRegistry = effectRegistry;
            _store = new TextureStore();
            _surfaces = new SurfaceManager(_store);
            _registry = NMShaderRegistry.ForGraph(graph, effectRegistry, legacyStore);
            _binder = new UniformBinder { Legacy1x = graph != null && graph.IsLegacy1x };
            _backend = new NMRenderBackend(_registry, this, _binder);
            _meshData = new NMMeshData(_store, _surfaces);
            _sinkManager = new NMSinkManager(ReportSinkError);
            _cmd = new CommandBuffer { name = "Noisemaker" };
            _uniformLookup = UniformLookup;
        }

        // Pass an isolated sink failure to the sink that threw it. A sink opts in
        // by overriding OnError. NMSinkManager already counts the failure and
        // keeps rendering; the reporter never interrupts it either.
        private static void ReportSinkError(System.Exception error, INMOutputSink sink)
        {
            sink.OnError(error);
        }

        public System.Action AddSink(INMOutputSink sink)
        {
            return _sinkManager.Add(sink);
        }

        public bool ShouldDeferRender()
        {
            return _sinkManager.ShouldDeferRender();
        }

        public void SetMidiState(MidiState state)
        {
            _binder.MidiState = state;
        }

        public void SetAudioState(AudioState state)
        {
            _binder.AudioState = state;
        }

        public AudioInputRequirements GetAudioInputRequirements()
        {
            return Automation.GetAudioInputRequirements(Graph.Passes,
                EffectNeedsLegacyAudio);
        }

        private bool EffectNeedsLegacyAudio(Pass pass)
        {
            if (_effectRegistry == null || pass == null) return false;
            if (_effectRegistry.EffectHasTag(pass.EffectKey, "audio")) return true;
            string qualified = !string.IsNullOrEmpty(pass.Namespace) &&
                !string.IsNullOrEmpty(pass.Func)
                ? pass.Namespace + "." + pass.Func : null;
            return _effectRegistry.EffectHasTag(qualified, "audio") ||
                _effectRegistry.EffectHasTag(pass.Func, "audio");
        }

        public NMFrameExportQueue CreateFrameExportQueue(int slots = 3,
            System.Action<System.Exception> onError = null, Shader resolveShader = null)
        {
            return new NMFrameExportQueue(new NMUnityFrameExportAdapter(resolveShader),
                slots, onError);
        }

        // ---- init / resize -------------------------------------------------
        public void Init(int width, int height)
        {
            ApplyDeviceLimits(SystemInfo.maxTextureSize, DetectMrtFormatBudget());
            ValidatePrograms();
            SeedScopedUniforms();
            Resize(width, height);
        }

        // GAP-016 (noisemaker@12b4d74f) — upstream Pipeline.preflight(): a
        // static, read-only report of the device-limit format changes this
        // pipeline's Init will perform (predicted MRT demotions + volumeSize
        // clamps), before anything is applied. No per-backend authorability in
        // this port (single HLSL backend — see GraphPreflight.cs).
        public GraphPreflightReport Preflight()
        {
            return GraphPreflight.Preflight(Graph, SystemInfo.maxTextureSize,
                DetectMrtFormatBudget());
        }

        private static int DetectMrtFormatBudget()
        {
            // Apple2/Apple3 mobile GPUs permit only 32 bytes per sample across
            // color attachments. Unity does not expose the Metal GPU family, so
            // use the supported-family floor on iOS/tvOS and leave other APIs
            // untouched rather than reducing precision without a device limit.
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal &&
                (Application.platform == RuntimePlatform.IPhonePlayer ||
                 Application.platform == RuntimePlatform.tvOS))
                return 32;
            return 0;
        }

        private void ApplyDeviceLimits(int maxTextureSize, int maxColorBytesPerSample)
        {
            _maxTextureSize = maxTextureSize;
            ClampGraphVolumeSizes();
            ApplyMrtFormatBudget(maxColorBytesPerSample);
        }

        private static bool IsVolumeSizeUniform(string name)
        {
            return name == "volumeSize" ||
                name.StartsWith("volumeSize_chain_", System.StringComparison.Ordinal) ||
                name.StartsWith("volumeSize_node_", System.StringComparison.Ordinal) ||
                name.StartsWith("volumeSize_id_", System.StringComparison.Ordinal);
        }

        private double ClampVolumeSize(double value)
        {
            // Numeric core shared with the static preflight (GAP-016
            // noisemaker@12b4d74f) so prediction and runtime stay in lockstep.
            double clamped = GraphPreflight.ClampVolumeSizeValue(
                _maxTextureSize, value);
            if (clamped != value && _warnedVolumeClamps.Add(value + "->" + clamped))
            {
                Debug.LogWarning("[Noisemaker] Capping volumeSize from " + value +
                    " to " + clamped + ": the " + value + "x" + (value * value) +
                    " volume atlas exceeds this device's max texture size (" +
                    _maxTextureSize + ").");
            }
            return clamped;
        }

        private void ClampGraphVolumeSizes()
        {
            foreach (Pass pass in Graph.Passes)
            {
                int count = pass.Uniforms.Count;
                for (int i = 0; i < count; i++)
                {
                    var kv = pass.Uniforms.EntryAt(i);
                    if (!IsVolumeSizeUniform(kv.Key) ||
                        kv.Value.Kind != UniformValueKind.Number)
                        continue;
                    double clamped = ClampVolumeSize(kv.Value.Number);
                    if (clamped != kv.Value.Number)
                        pass.Uniforms[kv.Key] = UniformValue.Of(clamped);
                }
            }
        }

        // GAP-016 (noisemaker@12b4d74f): the byte table and the demotion walk
        // live in GraphPreflight so prediction and runtime stay in lockstep by
        // construction (upstream shares mrtFormatBytes() the same way).
        private static int MrtFormatBytes(string format)
        {
            return GraphPreflight.MrtFormatBytes(format);
        }

        private void ApplyMrtFormatBudget(int budget)
        {
            if (budget <= 0) return;
            // The demotion walk itself is GraphPreflight.PredictMrtDemotions
            // (shared with the static preflight); this applies its predictions
            // to the graph and reports them.
            var demotions = new List<GraphPreflightFormatChange>();
            GraphPreflight.PredictMrtDemotions(Graph, budget, demotions);
            foreach (GraphPreflightFormatChange demotion in demotions)
            {
                TextureSpec spec;
                Graph.Textures.TryGetValue(demotion.Texture, out spec);
                if (spec == null) continue;
                Debug.LogWarning("[Noisemaker] Demoting MRT attachment " + demotion.Texture +
                    " from " + spec.Format + " to rgba16f: pass " + demotion.Pass +
                    " needs " + demotion.Total + " bytes/sample, device allows " +
                    demotion.Budget + ".");
                spec.Format = demotion.To;
            }
        }

        // Reference §13 setUniform fans scoped (_node_/_chain_) uniform variants into
        // the global uniform set. The Unity port binds per-pass uniforms for shaders but
        // does NOT fan out scoped variants to _globalUniforms, so chain-scoped SIZING
        // params (e.g. stateSize_node_2 sizing pointsEmit's xyz/vel/rgba state textures)
        // are unresolvable at surface-creation time and ResolveDimension falls back to a
        // wrong default (the agent state collapsed to 64x64 instead of stateSize=128).
        // Seed them from the graph's pass uniforms. ApplyStepBroadcasts then applies the
        // reference renderer's step-parameter broadcast for particle state sizes.
        //
        // The same scan records every pass uniform whose value is present but
        // nonnumeric (an automation/Func config or array the runtime never
        // evaluates — reference collectDefaultUniforms merges those into the
        // dimension lookups, where noisemaker@247f452b now falls back to the
        // texture spec's numeric default). Bool pass values are numeric in the
        // JS sense (Number(true) == 1) but are not seeded here: treating them
        // as absent is this port's pre-range behavior.
        private void SeedScopedUniforms()
        {
            var hostSet = new HashSet<string>(_globalUniforms.Keys);
            foreach (Pass pass in Graph.Passes)
            {
                int n = pass.Uniforms.Count;
                for (int i = 0; i < n; i++)
                {
                    var kv = pass.Uniforms.EntryAt(i);
                    string name = kv.Key;
                    UniformValue v = kv.Value;
                    if (name.IndexOf("_node_", System.StringComparison.Ordinal) < 0 &&
                        name.IndexOf("_chain_", System.StringComparison.Ordinal) < 0 &&
                        name.IndexOf("_id_", System.StringComparison.Ordinal) < 0)
                    {
                        if (IsNonnumericUniform(v)) _nonnumericUniforms.Add(name);
                        continue;
                    }
                    if (_globalUniforms.ContainsKey(name)) continue;
                    if (v.Kind == UniformValueKind.Number)
                        _globalUniforms[name] = v.Number;
                    else if (IsNonnumericUniform(v))
                        _nonnumericUniforms.Add(name);
                }
            }
            ApplyStepBroadcasts(hostSet);
        }

        // Reference renderer applyStepParameterValues (renderer/canvas.js): after the
        // program compiles, each step's declared parameter values are written to its
        // passes, and a pass that also owns a texture sized by that parameter
        // (pass.scopedParams) broadcasts the value to every pass sharing the scoped
        // name, in pass order. collectDefaultUniforms then sizes the shared textures
        // from the LAST broadcast. So pointsEmit(stateSize: x64).life() sizes the
        // particle state from life's own stateSize (256), while
        // pointsEmit(stateSize: x64).physical().pointsBillboardRender() keeps 64:
        // physical owns no state-sized texture and pointsBillboardRender does not
        // declare stateSize. Limited to stateSize: volumeSize keeps its explicit
        // inheritance handling and chain zoom has a single owner per chain. Needs the
        // effect definitions; without them the first pass's value stands.
        private void ApplyStepBroadcasts(HashSet<string> hostSet)
        {
            EffectRegistry registry = _effectRegistry ?? FallbackEffectRegistry;
            if (registry == null) return;
            foreach (Pass pass in Graph.Passes)
            {
                if (pass.ScopedParams == null || pass.StepIndex == null) continue;
                if (pass.InheritsStateSize) continue;
                string scopedName;
                if (!pass.ScopedParams.TryGetValue("stateSize", out scopedName)) continue;
                if (hostSet.Contains(scopedName)) continue;
                if (!DeclaresUniform(registry, pass, "stateSize")) continue;
                UniformValue value;
                if (!pass.Uniforms.TryGetValue("stateSize", out value) ||
                    value.Kind != UniformValueKind.Number) continue;
                _globalUniforms[scopedName] = value.Number;
            }
        }

        private static bool DeclaresUniform(EffectRegistry registry, Pass pass, string uniform)
        {
            EffectDefinition def = registry.GetEffect(pass.EffectKey);
            if (def == null && !string.IsNullOrEmpty(pass.Namespace) && !string.IsNullOrEmpty(pass.Func))
                def = registry.GetEffect(pass.Namespace + "." + pass.Func);
            if (def == null || def.Globals == null || def.Globals.Kind != JsonKind.Object) return false;
            foreach (var kv in def.Globals.AsObject)
            {
                JsonValue u = kv.Value != null && kv.Value.Kind == JsonKind.Object ? kv.Value.Get("uniform") : null;
                string name = u != null && u.Kind == JsonKind.String ? u.AsString : kv.Key;
                if (name == uniform) return true;
            }
            return false;
        }

        // Effect definitions for hosts that build pipelines from compiled graphs without
        // passing a registry (the editor parity runner sets this once it loads them).
        public static EffectRegistry FallbackEffectRegistry { get; set; }

        // True when the JS-side Number(value) for this uniform value is NaN:
        // objects (automation/Func configs), number arrays, and strings that
        // do not parse as a number. Null is absent (?? paramDefault), and
        // booleans are numeric (1/0).
        private static bool IsNonnumericUniform(UniformValue v)
        {
            switch (v.Kind)
            {
                case UniformValueKind.Object:
                case UniformValueKind.NumberArray:
                    return true;
                case UniformValueKind.String:
                    return !double.TryParse(v.String,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out _);
                default:
                    return false;
            }
        }

        // "compilePrograms" analog: Unity shaders are precompiled, so the only
        // program failure the backend can report is an unresolvable shader.
        // Like the reference's compilePrograms, a failed program throws: init
        // refuses the graph, so a rejected candidate never replaces a pipeline
        // that still renders (reference §7 dedupe).
        private void ValidatePrograms()
        {
            var seen = new HashSet<string>();
            foreach (Pass pass in Graph.Passes)
            {
                string name = _registry.ResolveShaderName(pass);
                if (!seen.Add(name)) continue;
                Shader sh = _registry.ResolveShader(pass);
                if (sh == null)
                    throw new System.InvalidOperationException(
                        "[Noisemaker] Shader not found: " + name +
                        " (pass " + pass.Id + "). Ensure it is in a Resources/Always-" +
                        "Included list so Shader.Find resolves it at runtime.");
            }
        }

        public void Resize(int width, int height)
        {
            _width = Mathf.Max(1, width);
            _height = Mathf.Max(1, height);
            _sinkManager.Configure(new NMOutputDescriptor(_width, _height,
                NMOutputAlphaMode.Premultiplied));
            RecreateTextures();
            InitCpuOverlays(false);
        }

        private void RecreateTextures()
        {
            SimulationPasses plan = SimulationPasses.Analyze(Graph, _width, _height,
                UniformLookup, _nonnumericUniforms);
            var before = new Dictionary<string, RenderTexture>();
            if (_simulation != null && plan != null)
                foreach (string id in plan.TrackedTextures)
                    before.Add(id, TrackedTexture(id));

            _simulation = plan;
            _poolable = TexturePoolability.ComputePoolable(Graph);
            if (plan != null) _poolable.ExceptWith(plan.HeldTextures);
            _store.SetScreenSize(_width, _height);
            _surfaces.CreateSurfaces(Graph, _width, _height, UniformLookup, _nonnumericUniforms);
            _store.AllocatePooled(Graph, UniformLookup, _poolable, _nonnumericUniforms);
            if (plan == null) return;

            bool recreated = before.Count == 0;
            foreach (string id in plan.TrackedTextures)
            {
                if (SurfaceManager.ParseGlobalName(id) == null) ResolvePhysical(id);
                recreated |= !before.TryGetValue(id, out RenderTexture previous) ||
                    !ReferenceEquals(previous, TrackedTexture(id));
            }
            if (recreated)
            {
                _clock.Reset();
                _surfaces.ResetSimulationBindings();
            }
        }

        private RenderTexture TrackedTexture(string id)
        {
            return _store.Get(SurfaceManager.ParseGlobalName(id) == null ? id : id + "_read");
        }

        private void InitCpuOverlays(bool debounce)
        {
            CancelCpuOverlayJobs();
            _overlayFailure = null;
            var seen = new HashSet<string>();
            foreach (Pass pass in Graph.Passes)
            {
                if (string.IsNullOrEmpty(pass.NodeId) ||
                    !NMWormOverlay.Supports(pass.EffectKey) ||
                    !pass.Inputs.TryGetValue("overlayTex", out string texId) ||
                    !seen.Add(pass.NodeId))
                    continue;
                RenderTexture target = ResolvePhysical(texId);
                if (target == null)
                    throw new System.InvalidOperationException("CPU overlay texture missing: " + texId);

                double densityDefault = pass.EffectKey == "filter.scratches" ? 0.3 : 0.5;
                double density = OverlayParameter(pass, "density", densityDefault);
                double seed = OverlayParameter(pass, "seed", 1.0);
                // Small parity/export rasters finish in place. For large live
                // rasters, compute away from the Unity thread and coalesce
                // successive parameter changes until the next render.
                if ((long)target.width * target.height >= 1024L * 1024L)
                {
                    _overlayJobs[pass.NodeId] = new OverlayJob {
                        NodeId = pass.NodeId, TextureId = texId,
                        EffectKey = pass.EffectKey,
                        Width = target.width, Height = target.height,
                        Density = density, Seed = seed,
                        DueTicks = System.Diagnostics.Stopwatch.GetTimestamp() +
                            (debounce ? System.Diagnostics.Stopwatch.Frequency / 10 : 0),
                        Cancellation = new CancellationTokenSource()
                    };
                }
                else
                {
                    try
                    {
                        UploadCpuOverlay(pass.NodeId, target,
                            NMWormOverlay.Render(pass.EffectKey,
                                target.width, target.height, density, seed));
                    }
                    catch (System.Exception error)
                    {
                        _overlayFailure = error;
                        throw;
                    }
                }
            }
        }

        private void UploadCpuOverlay(string nodeId, RenderTexture target, Color32[] pixels)
        {
            var source = new Texture2D(target.width, target.height,
                TextureFormat.RGBA32, false, true) {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                name = "Noisemaker " + nodeId + " overlay"
            };
            try
            {
                source.SetPixels32(pixels);
                source.Apply(false, true);
                RenderTexture previousActive = RenderTexture.active;
                try { Graphics.Blit(source, target); }
                finally { RenderTexture.active = previousActive; }
            }
            finally { DestroyOverlayUpload(source); }
        }

        private void CancelCpuOverlayJobs()
        {
            foreach (OverlayJob job in _overlayJobs.Values)
            {
                job.Cancellation.Cancel();
                job.Cancellation.Dispose();
            }
            _overlayJobs.Clear();
        }

        // Called by the driver even when Animate is off. Unity texture uploads
        // remain on its thread; only the CPU tracer runs in the background.
        public void PumpCpuOverlays()
        {
            PumpCpuOverlays(false);
        }

        private void PumpCpuOverlays(bool forceStart)
        {
            if (_overlayJobs.Count == 0 || _disposed) return;
            var finished = new List<string>();
            System.Exception error = null;
            foreach (OverlayJob job in _overlayJobs.Values)
            {
                if (job.Task == null)
                {
                    if (!forceStart &&
                        System.Diagnostics.Stopwatch.GetTimestamp() < job.DueTicks)
                        continue;
                    CancellationToken token = job.Cancellation.Token;
                    job.Task = Task.Run(() => NMWormOverlay.Render(job.EffectKey,
                        job.Width, job.Height, job.Density, job.Seed, token), token);
                }
                if (!job.Task.IsCompleted) continue;
                try
                {
                    Color32[] pixels = job.Task.GetAwaiter().GetResult();
                    RenderTexture target = ResolvePhysical(job.TextureId);
                    if (target == null || target.width != job.Width ||
                        target.height != job.Height)
                        throw new System.InvalidOperationException(
                            "CPU overlay target changed: " + job.TextureId);
                    UploadCpuOverlay(job.NodeId, target, pixels);
                }
                catch (System.Exception e)
                {
                    if (error == null) error = e;
                }
                finally
                {
                    job.Cancellation.Dispose();
                    finished.Add(job.NodeId);
                }
            }
            foreach (string nodeId in finished)
                _overlayJobs.Remove(nodeId);
            if (error != null)
            {
                _overlayFailure = error;
                throw error;
            }
        }

        // Explicit Render and cubemap calls are synchronous. They wait for the
        // overlay so no requested frame is silently dropped or read back blank.
        private void CompleteCpuOverlays()
        {
            if (_overlayFailure != null)
                throw new System.InvalidOperationException(
                    "CPU overlay generation failed", _overlayFailure);
            while (_overlayJobs.Count > 0)
            {
                PumpCpuOverlays(true);
                if (_overlayJobs.Count == 0) break;
                var tasks = new List<Task>(_overlayJobs.Count);
                foreach (OverlayJob job in _overlayJobs.Values)
                    tasks.Add(job.Task);
                try { Task.WaitAll(tasks.ToArray()); }
                catch (System.AggregateException) { /* Pump surfaces the original error. */ }
            }
            PumpCpuOverlays(true);
            if (_overlayFailure != null)
                throw new System.InvalidOperationException(
                    "CPU overlay generation failed", _overlayFailure);
        }

        public bool CpuOverlaysReady
        {
            get { return _overlayJobs.Count == 0 && _overlayFailure == null; }
        }

        public System.Exception CpuOverlayFailure
        {
            get { return _overlayFailure; }
        }

        private static double OverlayParameter(Pass pass, string name, double fallback)
        {
            UniformValue value;
            return pass.Uniforms.TryGetValue(name, out value) &&
                   value.Kind == UniformValueKind.Number ? value.Number : fallback;
        }

        private static void DestroyOverlayUpload(Texture2D texture)
        {
            if (texture == null) return;
#if UNITY_EDITOR
            Object.DestroyImmediate(texture);
#else
            Object.Destroy(texture);
#endif
        }

        // ---- host API: uniforms -------------------------------------------
        public void SetUniform(string name, double value)
        {
            // reference setUniform: cap stateSize to maxStateSize (2048).
            if (name == "stateSize" ||
                name.StartsWith("stateSize_node_", System.StringComparison.Ordinal) ||
                name.StartsWith("stateSize_id_", System.StringComparison.Ordinal))
            {
                if (value > 2048.0)
                {
                    Debug.LogWarning("[Noisemaker] " + name + " capped to maxStateSize 2048.");
                    value = 2048.0;
                }
            }
            if (IsVolumeSizeUniform(name))
                value = ClampVolumeSize(value);
            _globalUniforms[name] = value;

            // CPU overlays consume density and seed during generation, rather
            // than in their blend shader. Match the reference's host uniform
            // path by updating every matching pass before regenerating them.
            bool overlayParamChanged = false;
            if (name == "density" || name == "seed")
            {
                foreach (Pass pass in Graph.Passes)
                {
                    if (!NMWormOverlay.Supports(pass.EffectKey)) continue;
                    UniformValue current;
                    if (!pass.Uniforms.TryGetValue(name, out current) ||
                        current.Kind != UniformValueKind.Number ||
                        current.Number == value) continue;
                    pass.Uniforms[name] = UniformValue.Of(value);
                    overlayParamChanged |= pass.Inputs.ContainsKey("overlayTex");
                }
            }

            bool affectsDimensions = DimensionReferencesParam(name);
            if (IsVolumeSizeUniform(name))
            {
                bool scoped = name.IndexOf("_node_", System.StringComparison.Ordinal) >= 0 ||
                    name.IndexOf("_chain_", System.StringComparison.Ordinal) >= 0 ||
                    name.IndexOf("_id_", System.StringComparison.Ordinal) >= 0;
                foreach (Pass pass in Graph.Passes)
                {
                    int count = pass.Uniforms.Count;
                    for (int i = 0; i < count; i++)
                    {
                        var kv = pass.Uniforms.EntryAt(i);
                        bool target = kv.Key == name || (!scoped &&
                            (kv.Key.StartsWith(name + "_node_", System.StringComparison.Ordinal) ||
                             kv.Key.StartsWith(name + "_chain_", System.StringComparison.Ordinal) ||
                             kv.Key.StartsWith(name + "_id_", System.StringComparison.Ordinal)));
                        if (!target || kv.Value.Kind == UniformValueKind.Object) continue;
                        pass.Uniforms[kv.Key] = UniformValue.Of(value);
                        _globalUniforms[kv.Key] = value;
                        affectsDimensions |= DimensionReferencesParam(kv.Key);
                    }
                }
            }

            // If any texture spec references this param, surfaces/pool must resize.
            if (affectsDimensions)
                RecreateTextures();
            if (_simulation != null) _clock.MarkEdit();
            if (overlayParamChanged && _width > 0 && _height > 0)
                InitCpuOverlays(true);
            // TODO(scope): per-pass uniform fan-out (_node_/_chain_) and palette
            // expansion (reference §13 setUniform) not ported; the named uniform is
            // bound at the pass level from graph.uniforms.
        }

        // ---- host API: mesh loading (reference loadOBJ + uploadMeshData) ----
        // Parse an OBJ string and upload it into the named mesh surface ("mesh0".."mesh7").
        // The surface triplet must already be allocated (a pass references
        // global_<meshName>_positions, so SurfaceManager.CreateSurfaces created it).
        // Returns the uploaded vertex count (0 if the surface is missing). Call after
        // Init/Resize and before Render. Host resolves the OBJ text from the effect's
        // externalMesh / builtinMeshes path (e.g. share/meshes/sphere.obj) — that mapping
        // lives in the effect definition, not the normalized graph, so it is host-driven.
        public int LoadMeshObj(string meshName, string objText)
        {
            return _meshData.UploadObj(meshName, objText);
        }

        // Uploaded vertex count for a mesh surface (drives count:"input" sizing; the draw
        // count is meshPositions.width*height = 65536, with unused texels carrying w=0).
        public int GetMeshVertexCount(string meshName)
        {
            return _meshData.GetVertexCount(meshName);
        }

        // Parity-harness probe: read back a texture by store id (e.g. a mesh data
        // RT) so NMParityRunner can verify uploads landed before debugging draws.
        public RenderTexture GetStoredTexture(string id)
        {
            return _store.Get(id);
        }

        private double? UniformLookup(string name)
        {
            double v;
            return _globalUniforms.TryGetValue(name, out v) ? (double?)v : null;
        }

        private bool DimensionReferencesParam(string name)
        {
            foreach (var kv in Graph.Textures)
            {
                TextureSpec s = kv.Value;
                if (s == null) continue;
                if (DimRefs(s.Width, name) || DimRefs(s.Height, name) ||
                    DimRefs(s.Depth, name)) return true;
            }
            return false;
        }

        private static bool DimRefs(Dim d, string name)
        {
            if (d == null) return false;
            string p = d.Kind == DimKind.Param ? d.Param
                : (d.Kind == DimKind.ScreenDivide ? d.ScreenDivide : null);
            if (p == null) return false;
            if (p == name) return true;
            if (name.IndexOf("_node_", System.StringComparison.Ordinal) < 0 &&
                name.IndexOf("_chain_", System.StringComparison.Ordinal) < 0 &&
                name.IndexOf("_id_", System.StringComparison.Ordinal) < 0)
            {
                return p.StartsWith(name + "_node_", System.StringComparison.Ordinal) ||
                    p.StartsWith(name + "_chain_", System.StringComparison.Ordinal) ||
                    p.StartsWith(name + "_id_", System.StringComparison.Ordinal);
            }
            return false;
        }

        // ---- per-frame render (reference/04 §10) --------------------------
        public void Render(float time, double? presentationTimestampMilliseconds = null)
        {
            double wallTimeMilliseconds =
                (double)System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
            double frameTimestampMilliseconds = presentationTimestampMilliseconds ??
                wallTimeMilliseconds;
            _binder.WallTimeMilliseconds = wallTimeMilliseconds;
            float frX = _fullResolution.HasValue ? _fullResolution.Value.x : _width;
            float frY = _fullResolution.HasValue ? _fullResolution.Value.y : _height;
            float tX = _tileOffset.HasValue ? _tileOffset.Value.x : 0f;
            float tY = _tileOffset.HasValue ? _tileOffset.Value.y : 0f;
            if (!Graph.IsLegacy1x)
                _binder.SetProgramCamera(Graph.Camera, _width, _height, frX, frY, tX, tY, time);
            PumpCpuOverlays();
            if (!CpuOverlaysReady) CompleteCpuOverlays();

            SimulationClock.AdvanceResult advance = _simulation != null
                ? _clock.Advance(time, !_loopRunning) : default;
            float deltaTime = _simulation != null
                ? (float)advance.DeltaTime : (_lastTime > 0f ? time - _lastTime : 0f);
            if (deltaTime < 0f) deltaTime = WrapDelta;
            _lastTime = time;

            // 3. updateGlobalUniforms.
            _binder.SetEngineGlobals(_width, _height, frX, frY, tX, tY,
                time, deltaTime, _renderScale, FrameIndex);
            // Tell the backend the screen resolution so it can RESTORE _NM_Resolution
            // after a volume-write pass overrides it to the atlas dims (NMRenderBackend
            // viewport handling).
            _backend.ScreenWidth = _width;
            _backend.ScreenHeight = _height;
            _surfaces.BeginFrame(_simulation != null);
            _cmd.Clear();
            if (_simulation != null)
            {
                if (advance.Start) _surfaces.ResetSimulationBindings();
                _surfaces.SwapSimulationSurfaces(_simulation.DrawSurfaces, false);
                for (int index = 0; index < advance.Count; index++)
                {
                    float stepTime = (float)_clock.StepTime(advance.FirstStep + index);
                    _surfaces.SwapSimulationSurfaces(_simulation.StepSurfaces, true);
                    ExecutePasses(stepTime, (float)_clock.StepSize,
                        unchecked((int)(advance.FirstFrame + index)), true);
                }
            }
            ExecutePasses(time, deltaTime, FrameIndex, false);

            // execute the queued GPU work.
            Graphics.ExecuteCommandBuffer(_cmd);

            RenderTexture output = GetOutput();
            if (output != null)
            {
                _sinkManager.Submit(output, frameTimestampMilliseconds);
            }

            if (_simulation != null)
                _surfaces.PublishSimulationFrame(FrameIndex);
            else
                _surfaces.SwapBuffers(FrameIndex);
            FrameIndex++;
        }

        private void ExecutePasses(float time, float deltaTime, int frame, bool step)
        {
            _backend.NormalizedTime = time;
            _phaseFrame = frame;
            _phaseDeltaTime = deltaTime;
            if (_simulation != null) _binder.QueueSimulationTime(_cmd, time, deltaTime, frame);
            for (int i = 0; i < Graph.Passes.Count; i++)
            {
                if (_simulation != null && _simulation.Step[i] != step) continue;
                Pass pass = Graph.Passes[i];
                if (pass.LoopGroupId != 0)
                {
                    i = ExecuteLoopBracket(i, time);
                    continue;
                }

                if (ShouldSkipPass(pass)) continue;
                int repeatCount = ResolveRepeatCount(pass, time);
                for (int iter = 0; iter < repeatCount; iter++)
                {
                    _backend.ExecutePass(_cmd, pass, _uniformLookup, _nonnumericUniforms);
                    _surfaces.UpdateFrameSurfaceBindings(pass);
                    if (repeatCount > 1) _surfaces.AdoptIterationBindings(pass);
                }
            }
        }

        // DSL LOOPS: execute one iterated subchain bracket starting at pass index
        // `start`. Returns the LAST pass index of the bracket (the caller's for-loop
        // then increments past it). The bracket is the maximal contiguous run of passes
        // with the same non-zero LoopGroupId; the whole run executes LoopIterations
        // times, adopting its frame-local global bindings between iterations
        // (reference/04 §10.6). Per-pass `repeat` still applies inside each iteration.
        // TODO(verify): no JS reference exists for subchain N-fold expansion (the JS
        // reference loops via loopBegin/loopEnd accumulator effects, not a bracket), so
        // the exact buffer holding the presented result after N iterations must be
        // validated against captured frames once a Unity runtime is available.
        private int ExecuteLoopBracket(int start, float normalizedTime)
        {
            int groupId = Graph.Passes[start].LoopGroupId;
            int end = start;
            while (end + 1 < Graph.Passes.Count && Graph.Passes[end + 1].LoopGroupId == groupId)
                end++;
            int loopIters = Mathf.Max(1, Graph.Passes[start].LoopIterations);

            for (int iter = 0; iter < loopIters; iter++)
            {
                for (int p = start; p <= end; p++)
                {
                    Pass lp = Graph.Passes[p];
                    if (ShouldSkipPass(lp)) continue;
                    int rc = ResolveRepeatCount(lp, normalizedTime);
                    for (int r = 0; r < rc; r++)
                    {
                        _backend.ExecutePass(_cmd, lp, _uniformLookup, _nonnumericUniforms);
                        _surfaces.UpdateFrameSurfaceBindings(lp); // §10.2
                        if (rc > 1)
                            _surfaces.AdoptIterationBindings(lp); // §10.6 (inner repeat)
                    }
                }
                // At each boundary, mirror frame-local bindings for every bracket output
                // into its persistent record. The frame maps already make the next
                // iteration read this iteration's output. Preserve the existing final-
                // iteration skip so post-loop/end-of-frame handling remains unchanged.
                if (iter < loopIters - 1)
                    for (int p = start; p <= end; p++)
                        _surfaces.AdoptIterationBindings(Graph.Passes[p]); // §10.6
            }
            return end;
        }

        // shouldSkipPass — reference §10.3 Pipeline.shouldSkipPass. A pass with no
        // conditions never skips. skipIf: skip if ANY predicate matches. runIf: skip
        // unless ALL predicates match. Each predicate resolves its uniform from the
        // live globals first, then the pass uniforms (same chain as resolveRepeatCount),
        // and compares numerically against `equals` (the JS `=== condition.equals`).
        //
        private bool ShouldSkipPass(Pass pass)
        {
            PassConditions c = pass.Conditions;
            if (c == null) return false;

            // skipIf: skip if ANY condition matches.
            if (c.SkipIf != null)
            {
                for (int i = 0; i < c.SkipIf.Count; i++)
                {
                    PassCondition cond = c.SkipIf[i];
                    double? v = ResolveConditionValue(pass, cond.Uniform);
                    if (v.HasValue && v.Value == cond.EqualsValue) return true;
                }
            }

            // runIf: skip if ANY condition does NOT match (run only when all match).
            if (c.RunIf != null)
            {
                for (int i = 0; i < c.RunIf.Count; i++)
                {
                    PassCondition cond = c.RunIf[i];
                    double? v = ResolveConditionValue(pass, cond.Uniform);
                    if (!v.HasValue || v.Value != cond.EqualsValue) return true;
                }
            }

            return false;
        }

        // Resolve a condition's uniform value: live globals (_globalUniforms) take
        // precedence, then the pass's own numeric uniform literal. Returns null when
        // unresolved (treated as "not equal" by the runIf/skipIf logic, mirroring the
        // reference's `undefined !== equals`).
        private double? ResolveConditionValue(Pass pass, string uniform)
        {
            if (string.IsNullOrEmpty(uniform)) return null;
            double? gu = UniformLookup(uniform);
            if (gu.HasValue) return gu;
            UniformValue uv;
            if (pass.Uniforms.TryGetValue(uniform, out uv) &&
                uv.Kind == UniformValueKind.Number)
                return uv.Number;
            if (!Graph.IsLegacy1x)
            {
                switch (uniform)
                {
                    case "frame": return _phaseFrame;
                    case "time": return _backend.NormalizedTime;
                    case "deltaTime": return _phaseDeltaTime;
                }
            }
            return null;
        }

        // resolveRepeatCount — reference §10.5.
        private int ResolveRepeatCount(Pass pass, float normalizedTime)
        {
            return Automation.ResolveRepeatCount(pass, normalizedTime, UniformLookup,
                _binder.MidiState, _binder.AudioState, _binder.WallTimeMilliseconds,
                _binder.Legacy1x);
        }

        // ---- ITextureResolver ---------------------------------------------
        // A pass input "global_<name>" samples the surface's CURRENT frame-read RT.
        public RenderTexture ResolveRead(string texId)
        {
            string surfName = SurfaceManager.ParseGlobalName(texId);
            if (surfName != null)
            {
                // mesh-data names resolve to the static triplet (read side).
                RenderTexture mesh = ResolveMeshTexture(surfName);
                if (mesh != null) return mesh;
                RenderTexture rt = _surfaces.GetFrameReadTexture(surfName);
                if (rt != null) return rt;
            }
            return ResolvePhysical(texId);
        }

        // A pass output "global_<name>" renders into the surface's CURRENT frame-write RT.
        public RenderTexture ResolveWrite(string texId)
        {
            string surfName = SurfaceManager.ParseGlobalName(texId);
            if (surfName != null)
            {
                RenderTexture mesh = ResolveMeshTexture(surfName);
                if (mesh != null) return mesh;
                string writeId = _surfaces.GetFrameWriteId(surfName);
                if (writeId != null)
                {
                    RenderTexture rt = _store.Get(writeId);
                    if (rt != null) return rt;
                }
            }
            return ResolvePhysical(texId);
        }

        // mesh-data triplet ids: "<meshN>_positions|normals|uvs".
        private RenderTexture ResolveMeshTexture(string surfName)
        {
            // mesh-data global names are like "meshN_positions"; surfName here is the
            // global suffix. Match meshN_ prefix directly.
            int underscore = surfName.IndexOf('_');
            if (underscore <= 0) return null;
            string meshName = surfName.Substring(0, underscore);
            string attr = surfName.Substring(underscore + 1);
            if (!meshName.StartsWith("mesh", System.StringComparison.Ordinal)) return null;
            // Chain-scoped aliases ("positions_chain_0") resolve to the SAME static
            // triplet: the reference copies loadOBJ's static data into per-chain
            // instances on chain compile, which is content-identical to reading the
            // static texture (passes never write mesh surfaces). Without this, the
            // graph's chain-scoped binding resolves to a zeroed pooled RT and every
            // mesh vertex reads position (0,0,0,w=0) — nothing rasterizes.
            // Anchored: only strip when the remainder is exactly "chain" + digits,
            // so a legitimate attribute containing "_chain_" mid-name survives.
            int chain = attr.IndexOf("_chain_", System.StringComparison.Ordinal);
            if (chain > 0)
            {
                string tail = attr.Substring(chain + 7);
                bool digits = tail.Length > 0;
                foreach (char c in tail)
                    if (c < '0' || c > '9') { digits = false; break; }
                if (digits) attr = attr.Substring(0, chain);
            }
            else
            {
                int idIdx = attr.IndexOf("_id_", System.StringComparison.Ordinal);
                if (idIdx > 0 && attr.IndexOf('@', idIdx + 4) > idIdx + 4)
                    attr = attr.Substring(0, idIdx);
            }
            SurfaceRecord rec = _surfaces.GetSurface(meshName);
            if (rec == null || !rec.IsMesh) return null;
            switch (attr)
            {
                case "positions": return _store.Get(rec.Positions);
                case "normals": return _store.Get(rec.Normals);
                case "uvs": return _store.Get(rec.Uvs);
                default: return null;
            }
        }

        // Pooled / non-global texId: map through graph.allocations to phys_N, else
        // use the texId directly (some specs are stored under their own id).
        //
        // POOLING ALIAS GUARD (reference parity): the JS liveness allocator
        // (resources.js) freely reuses a phys_N slot for texIds of DIFFERENT logical
        // sizes, but the JS WebGL2 runtime NEVER actually collapses to phys_N — it
        // allocates one real texture per VIRTUAL id at its own logical size
        // (pipeline.js recreateTextures keys by virtual texId). Our TextureStore pools
        // by phys_N at the MAX size across aliased virtuals. That is safe ONLY when the
        // aliased virtuals share dimensions; it BREAKS volume atlases (e.g.
        // node_0_volumeCache 64x4096 aliased with node_3_out screen 256x256 grows phys
        // to 256x4096): NM_FragCoord then spans the wrong width and fullscreen samplers
        // read by normalized UV across the oversized RT, scrambling the atlas. When this
        // texId's LOGICAL size, mapped format, or logical is3D identity differs from
        // the pooled physical, fall back to the reference behavior: a DEDICATED RT
        // keyed by the virtual texId at its logical specification.
        private RenderTexture ResolvePhysical(string texId)
        {
            if (string.IsNullOrEmpty(texId) || texId == "none") return null;
            string phys;
            // GAP-006 poolability (noisemaker@6113da00 + 95743621): a virtual refused
            // by the poolability analysis must NOT bind its phys slot — it gets a
            // DEDICATED texId-keyed RT, matching the reference's standalone texture
            // semantics (zero-initialized/previous-frame contents, no group-mate
            // bleed from scatter/blend/viewport writes).
            if (Graph.Allocations.TryGetValue(texId, out phys) && phys != null &&
                (_poolable == null || _poolable.Contains(texId)))
            {
                RenderTexture rt = _store.Get(phys);
                if (rt != null)
                {
                    // If this virtual's logical specification differs from the pooled
                    // physical RT, the alias is unsafe — use a dedicated RT instead.
                    TextureSpec s;
                    if (Graph.Textures.TryGetValue(texId, out s) && s != null)
                    {
                        int lw = TextureStore.ResolveDimension(s.Width, _width, UniformLookup, _nonnumericUniforms);
                        int lh = TextureStore.ResolveDimension(s.Height, _height, UniformLookup, _nonnumericUniforms);
                        if (lw != rt.width || lh != rt.height ||
                            rt.format != TextureStore.MapFormat(s.Format) ||
                            !_store.MatchesLogical3D(rt, s.Is3D))
                            return CreateLazyPhysical(texId, texId);
                    }
                    return rt;
                }
                // lazily create from the texId's spec.
                return CreateLazyPhysical(phys, texId);
            }
            RenderTexture direct = _store.Get(texId);
            if (direct != null)
            {
                // First-read CPU overlays are allocated lazily under their
                // virtual id, so AllocatePooled does not resize them. Resolve
                // their current graph dimensions before reusing a direct RT.
                TextureSpec spec;
                if (Graph.Textures.TryGetValue(texId, out spec) && spec != null)
                {
                    int width = TextureStore.ResolveDimension(spec.Width, _width,
                        UniformLookup, _nonnumericUniforms);
                    int height = TextureStore.ResolveDimension(spec.Height, _height,
                        UniformLookup, _nonnumericUniforms);
                    if (direct.width != width || direct.height != height ||
                        direct.format != TextureStore.MapFormat(spec.Format) ||
                        !_store.MatchesLogical3D(direct, spec.Is3D))
                        return CreateLazyPhysical(texId, texId);
                }
                return direct;
            }
            return CreateLazyPhysical(texId, texId);
        }

        private RenderTexture CreateLazyPhysical(string physId, string specTexId)
        {
            TextureSpec spec;
            if (!Graph.Textures.TryGetValue(specTexId, out spec) || spec == null)
                return null;
            int w = TextureStore.ResolveDimension(spec.Width, _width, UniformLookup, _nonnumericUniforms);
            int h = TextureStore.ResolveDimension(spec.Height, _height, UniformLookup, _nonnumericUniforms);
            int d = 1;
            if (spec.Is3D && spec.Depth != null)
                d = TextureStore.ResolveDimension(spec.Depth, _height, UniformLookup, _nonnumericUniforms);
            return _store.CreateOrReuse(physId, w, h, spec.Format, spec.Is3D, d);
        }

        // ---- resource plan (reference Pipeline.getResourcePlan, GAP-006) --------
        // Query the actual runtime texture allocation/reuse plan. Reports the
        // analyzer's physical allocation map (graph.allocations) and the sharing the
        // renderer actually materialized: non-global graph textures grouped by
        // identical physical RenderTexture record. Unlike the reference — where
        // pooling is an explicit `texturePooling: true` opt-in — this port ALWAYS
        // materializes the allocation plan (pooling == true); the poolability
        // refusals (TexturePoolability) keep refused virtuals on dedicated records,
        // so `sharedTextures` lists only the groups actually sharing one RT.
        // Read-only: no texture is created or destroyed by this query.
        public ResourcePlan GetResourcePlan()
        {
            var plan = new ResourcePlan { Pooling = true, Allocations = Graph.Allocations };
            if (Graph.Textures == null) return plan;

            var records = new Dictionary<RenderTexture, ResourcePlanRecord>();
            foreach (var kv in Graph.Textures)
            {
                string texId = kv.Key;
                if (string.IsNullOrEmpty(texId) || texId.StartsWith("global_")) continue;
                RenderTexture rt = null;
                string phys;
                if (Graph.Allocations != null &&
                    Graph.Allocations.TryGetValue(texId, out phys) && !string.IsNullOrEmpty(phys) &&
                    (_poolable == null || _poolable.Contains(texId)))
                {
                    rt = _store.Get(phys);
                    TextureSpec spec = kv.Value;
                    if (rt != null && spec != null)
                    {
                        int width = TextureStore.ResolveDimension(spec.Width, _width,
                            UniformLookup, _nonnumericUniforms);
                        int height = TextureStore.ResolveDimension(spec.Height, _height,
                            UniformLookup, _nonnumericUniforms);
                        if (width != rt.width || height != rt.height ||
                            rt.format != TextureStore.MapFormat(spec.Format) ||
                            !_store.MatchesLogical3D(rt, spec.Is3D))
                            rt = null;
                    }
                }
                if (rt == null) rt = _store.Get(texId); // dedicated texId-keyed record
                if (rt == null) continue; // not yet created — lazily allocated on use
                if (!records.TryGetValue(rt, out var rec))
                {
                    rec = new ResourcePlanRecord
                    {
                        Id = texId,
                        Width = rt.width,
                        Height = rt.height,
                        Format = FormatName(rt.format),
                        VirtualTextures = new List<string>()
                    };
                    records[rt] = rec;
                    plan.Textures.Add(rec);
                }
                rec.VirtualTextures.Add(texId);
            }
            foreach (var rec in plan.Textures)
                if (rec.VirtualTextures.Count > 1) plan.SharedTextures.Add(rec.VirtualTextures);
            return plan;
        }

        private static string FormatName(RenderTextureFormat format)
        {
            switch (format)
            {
                case RenderTextureFormat.ARGBHalf: return "rgba16f";
                case RenderTextureFormat.ARGBFloat: return "rgba32f";
                case RenderTextureFormat.ARGB32: return "rgba8";
                default: return format.ToString();
            }
        }

        // ---- presentation / output ----------------------------------------
        // Output RT = the frame-read texture of renderSurface (freshest written
        // content), matching reference §10 step 8 presentId.
        public RenderTexture GetOutput()
        {
            if (string.IsNullOrEmpty(Graph.RenderSurface)) return null;
            return _surfaces.GetFrameReadTexture(Graph.RenderSurface);
        }

        public RenderTexture GetOutput(string surfaceName)
        {
            string name = string.IsNullOrEmpty(surfaceName) ? Graph.RenderSurface : surfaceName;
            if (string.IsNullOrEmpty(name)) return null;
            return _surfaces.GetFrameReadTexture(name);
        }

        // Blit the current renderSurface output into an external destination RT.
        // Used by NMParityRunner and host present paths. This is a STRAIGHT copy —
        // the single Y-flip reconciliation lives in NMBlit / NM_FLIP_Y (see
        // ARCHITECTURE.md), not here. Call after Render() for the freshest content.
        public void PresentTo(RenderTexture dst)
        {
            if (dst == null) return;
            RenderTexture src = GetOutput();
            if (src == null) return;
            Graphics.Blit(src, dst);
        }

        // ---- seamless cubemap rendering (reference pipeline.renderCubemap) ------
        // Render the full graph 6 times — once per cube face — and assemble a Unity
        // TextureCube (a RenderTexture with dimension=Cube). Mirrors the reference
        // pipeline.renderCubemap (cubeCamera.js CUBE_FACE_BASES): per face, set the
        // cubeBasis mat3 on every pass that declares it, render at faceSize, then copy
        // the chosen surface's output into that cube face. GL face order +X,-X,+Y,-Y,
        // +Z,-Z == UnityEngine.CubemapFace indices. The caller owns the returned RT.
        //
        // Each face re-renders the WHOLE graph (volume generation included) with only
        // cubeBasis changed — exactly as the reference does. Only the cube effects
        // (renderCubemap3d/Surface) declare a cubeBasis uniform; for any other graph
        // this simply renders identical content into all 6 faces.
        public RenderTexture RenderCubemap(int faceSize, string surfaceName, float time,
            bool flipU = true, bool flipV = true)
        {
            int prevW = _width, prevH = _height;
            if (_width != faceSize || _height != faceSize) Resize(faceSize, faceSize);

            string surf = string.IsNullOrEmpty(surfaceName) ? Graph.RenderSurface : surfaceName;

            var cube = new RenderTexture(faceSize, faceSize, 0,
                RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = "NMCubemap",
                dimension = UnityEngine.Rendering.TextureDimension.Cube,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            cube.Create();

            // Reference faces are rendered with cubeCamera's (right,up,forward) basis and
            // stored top-down; Unity samples cube faces with the D3D (sc,tc) convention,
            // whose in-face axes run opposite the reference's on every face (derived from
            // the per-face sc/tc table vs cubeCamera). Reconcile with a uniform per-face
            // flip (flipU/flipV) applied via a Blit before the face copy, so the assembled
            // TextureCube samples seamlessly under Unity's hardware cube sampler.
            RenderTexture flipTmp = (flipU || flipV)
                ? RenderTexture.GetTemporary(faceSize, faceSize, 0,
                    RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                : null;
            Vector2 scale = new Vector2(flipU ? -1f : 1f, flipV ? -1f : 1f);
            Vector2 offset = new Vector2(flipU ? 1f : 0f, flipV ? 1f : 0f);

            for (int face = 0; face < NMCubeCamera.FaceCount; face++)
            {
                SetCubeBasis(NMCubeCamera.FaceBases[face]);
                Render(time);
                RenderTexture faceRT = GetOutput(surf);
                if (faceRT == null) continue;
                if (flipTmp != null)
                {
                    Graphics.Blit(faceRT, flipTmp, scale, offset);
                    Graphics.CopyTexture(flipTmp, 0, 0, cube, face, 0);
                }
                else
                {
                    Graphics.CopyTexture(faceRT, 0, 0, cube, face, 0);
                }
            }

            if (flipTmp != null) RenderTexture.ReleaseTemporary(flipTmp);
            if (prevW != faceSize || prevH != faceSize) Resize(prevW, prevH);
            return cube;
        }

        // Override the cubeBasis mat3 (9 floats, column-major [right|up|forward]) on
        // every pass that declares it — mirrors the reference setUniform writing
        // pass.uniforms['cubeBasis'] each face. The 9-array binds via UniformBinder
        // (BindMatrix3 -> float4x4). No-op for graphs without a cubeBasis uniform.
        private void SetCubeBasis(double[] basis9)
        {
            for (int i = 0; i < Graph.Passes.Count; i++)
            {
                Pass p = Graph.Passes[i];
                if (p.Uniforms != null && p.Uniforms.ContainsKey("cubeBasis"))
                    p.Uniforms["cubeBasis"] = UniformValue.Of(basis9);
            }
        }

        // ---- tiled export (data path present; logic TODO) -----------------
        public void SetTileRegion(Vector2 offset, Vector2 fullResolution, float renderScale)
        {
            _tileOffset = offset;
            _fullResolution = fullResolution;
            _renderScale = renderScale;
            // TODO(scope): tiled hi-res export full control flow not ported.
        }

        public void ClearTileRegion()
        {
            _tileOffset = null;
            _fullResolution = null;
            _renderScale = 1f;
        }

        internal void SetLoopTiming(double duration, bool running)
        {
            if (_loopRunning != running)
            {
                _loopRunning = running;
                _clock.ClearEdit();
            }
            if (_loopDuration.Equals(duration)) return;
            _loopDuration = duration;
            _clock.SetLoopDuration(duration);
        }

        public void SyncTime(float t)
        {
            _lastTime = t;
            _clock.Seek(t);
        }

        // ---- teardown ------------------------------------------------------
        public void Dispose(bool backendLost = false)
        {
            if (_disposed) return;
            _disposed = true;
            CancelCpuOverlayJobs();
            System.Exception firstError = null;
            System.Action<System.Action> cleanup = action =>
            {
                try { action(); }
                catch (System.Exception error) { if (firstError == null) firstError = error; }
            };

            cleanup(() => _sinkManager.Close(backendLost
                ? new NMOutputCloseOptions(true) : null));
            cleanup(() => _meshData.Dispose());
            cleanup(() => _surfaces.DestroyAll());
            cleanup(() => _store.DestroyAll());
            cleanup(() => _backend.Dispose());
            cleanup(() => _registry.Dispose());
            cleanup(() => { if (_cmd != null) _cmd.Release(); });
            _globalUniforms.Clear();
            if (firstError != null) throw firstError;
        }
    }

    // ResourcePlan — the queryable runtime allocation/reuse plan returned by
    // NMPipeline.GetResourcePlan(). Mirrors the reference getResourcePlan() shape
    // ({ pooling, allocations, sharedTextures, textures } with per-record
    // virtualTextures); C#-typed instead of JSON.
    public sealed class ResourcePlan
    {
        // This port always materializes the analyzer's allocation plan (the
        // reference gates consumption behind `texturePooling: true`).
        public bool Pooling { get; set; }
        // virtual texId -> phys_N (the analyzer's map, verbatim; may be null).
        public OrderedMap<string, string> Allocations { get; set; }
        // Groups of virtual texIds actually served by ONE physical RT.
        public List<List<string>> SharedTextures { get; } = new List<List<string>>();
        // One record per distinct physical RT currently materialized.
        public List<ResourcePlanRecord> Textures { get; } = new List<ResourcePlanRecord>();
    }

    public sealed class ResourcePlanRecord
    {
        public string Id { get; set; }              // first virtual texId on the record
        public int Width { get; set; }
        public int Height { get; set; }
        public string Format { get; set; }          // normalized spec-format name
        public List<string> VirtualTextures { get; set; }
    }
}
