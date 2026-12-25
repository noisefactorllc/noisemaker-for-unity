#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using Noisemaker.Hlsl.Compiler.Graph;
using UnityEditor;
using UnityEngine;

namespace Noisemaker.Hlsl.Editor
{
    public static class NMOutputRuntimeTests
    {
        private sealed class RecordingSink : INMOutputSink
        {
            public NMOutputDescriptor Descriptor;
            public int Submissions;
            public int Closes;
            public double LastTimestamp;
            public RenderTexture LastTexture;
            public NMOutputCloseOptions CloseOptions;
            public Action OnConfigure;
            public Action OnSubmit;
            public bool Accept = true;
            public bool ThrowOnClose;
            public bool Defer;
            public bool ThrowOnDefer;
            public bool Failing;
            public Exception ThrowOnConfigure;
            public Exception ThrowOnDeferError;
            public Exception ThrowOnSubmit;
            public bool ThrowOnReport;
            public int ReporterCalls;
            public readonly List<Exception> ReportedErrors = new List<Exception>();

            public bool DeferRender()
            {
                if (Failing && ThrowOnDeferError != null) throw ThrowOnDeferError;
                if (ThrowOnDefer) throw new InvalidOperationException("defer failure");
                return Defer;
            }

            public void Configure(NMOutputDescriptor descriptor)
            {
                if (Failing && ThrowOnConfigure != null) throw ThrowOnConfigure;
                Descriptor = descriptor;
                OnConfigure?.Invoke();
            }

            public bool Submit(RenderTexture texture, double timestampMilliseconds)
            {
                if (Failing && ThrowOnSubmit != null) throw ThrowOnSubmit;
                Check(texture != null, "sink received a null texture");
                Check(timestampMilliseconds >= 0.0, "sink received a negative timestamp");
                Submissions++;
                LastTimestamp = timestampMilliseconds;
                LastTexture = texture;
                OnSubmit?.Invoke();
                return Accept;
            }

            public void Close(NMOutputCloseOptions options = null)
            {
                Closes++;
                CloseOptions = options;
                if (ThrowOnClose) throw new InvalidOperationException("close failure");
            }

            public void OnError(Exception error)
            {
                ReporterCalls++;
                if (ThrowOnReport) throw new InvalidOperationException("reporter failure");
                ReportedErrors.Add(error);
            }
        }

        // A sink without its own OnError: the interface's default handler is a
        // no-op, so its failures stay counted and isolated as before.
        private sealed class SilentFailingSink : INMOutputSink
        {
            public bool Failing;

            public void Configure(NMOutputDescriptor descriptor)
            {
                if (Failing) throw new InvalidOperationException("silent configure failed");
            }

            public bool Submit(RenderTexture texture, double timestampMilliseconds)
            {
                if (Failing) throw new InvalidOperationException("silent submit failed");
                return true;
            }

            public void Close(NMOutputCloseOptions options = null) { }
        }

        private sealed class DefaultInterfaceSink : INMOutputSink
        {
            public void Configure(NMOutputDescriptor descriptor) { }
            public bool Submit(RenderTexture texture, double timestampMilliseconds) => true;
            public void Close(NMOutputCloseOptions options = null) { }
        }

        private sealed class FakeFrameExportAdapter : INMFrameExportAdapter
        {
            internal sealed class Slot
            {
                public bool Pending;
                public bool Ready;
                public bool Destroyed;
                public readonly NMFrameExportFrame Frame =
                    new NMFrameExportFrame(1, 1, 4, new byte[] { 1, 2, 3, 4 });
            }

            public readonly List<Slot> Slots = new List<Slot>();
            public int DestroyCalls;
            public bool ThrowOnBegin;
            public int ThrowOnCreateIndex = -1;

            public object CreateSlot(int index, NMOutputDescriptor descriptor)
            {
                if (index == ThrowOnCreateIndex) throw new InvalidOperationException("create failure");
                var slot = new Slot();
                Slots.Add(slot);
                return slot;
            }

            public void Begin(object adapterSlot, RenderTexture texture, double timestampMilliseconds)
            {
                if (ThrowOnBegin) throw new InvalidOperationException("begin failure");
                ((Slot)adapterSlot).Pending = true;
            }

            public bool Poll(object adapterSlot)
            {
                var slot = (Slot)adapterSlot;
                if (!slot.Pending) throw new InvalidOperationException("slot is not pending");
                return slot.Ready;
            }

            public NMFrameExportFrame Read(object adapterSlot)
            {
                var slot = (Slot)adapterSlot;
                slot.Pending = false;
                slot.Ready = false;
                return slot.Frame;
            }

            public void DestroySlot(object adapterSlot)
            {
                var slot = (Slot)adapterSlot;
                if (slot.Destroyed) return;
                slot.Destroyed = true;
                DestroyCalls++;
            }
        }

        private static readonly List<NMFrameExportQueue> GpuQueues =
            new List<NMFrameExportQueue>();
        private static RenderTexture _gpuSource;
        private static Texture2D _gpuSourceTexture;
        private static double _gpuDeadline;
        private static Exception _gpuFailure;
        private static bool _gpuCompleted;
        private static bool _gpuReuseEnqueued;
        private static int _gpuCallbacks;

        public static void VerifyFromCommandLine()
        {
            try
            {
                _suiteClock = System.Diagnostics.Stopwatch.StartNew();
                _testsPassed = 0;
                RunTest(nameof(TestVerticalProgramCameraView), TestVerticalProgramCameraView);
                RunTest(nameof(TestPrecompiledGraphCameraAndVolumeParity), TestPrecompiledGraphCameraAndVolumeParity);
                RunTest(nameof(TestParticleTrailSimulationClock), TestParticleTrailSimulationClock);
                RunTest(nameof(TestConditionalSimulationWriter), TestConditionalSimulationWriter);
                RunTest(nameof(TestResourcePlanResolvedTextures), TestResourcePlanResolvedTextures);
                RunTest(nameof(TestSinkManager), TestSinkManager);
                RunTest(nameof(TestFrameExportQueue), TestFrameExportQueue);
                RunTest(nameof(TestDeviceLimitPolicy), TestDeviceLimitPolicy);
                RunTest(nameof(TestNoiseTypeMaterialVariants), TestNoiseTypeMaterialVariants);
                RunTest(nameof(TestPipelineSinkIntegration), TestPipelineSinkIntegration);
                RunTest(nameof(TestPipelineSinkErrorReporting), TestPipelineSinkErrorReporting);
                RunTest(nameof(TestMeshChainScopeResolution), TestMeshChainScopeResolution);
                RunTest(nameof(TestMeshRenderShadedOutput), TestMeshRenderShadedOutput);
                RunTest(nameof(TestCpuOverlayCanvasPrimitives), TestCpuOverlayCanvasPrimitives);
                RunTest(nameof(TestRollingOverlayShaders), TestRollingOverlayShaders);
                RunTest(nameof(TestCpuOverlayLifecycle), TestCpuOverlayLifecycle);
                RunTest(nameof(TestLargeCpuOverlayExplicitRender), TestLargeCpuOverlayExplicitRender);
                RunTest(nameof(TestLargeRendererExplicitFrame), TestLargeRendererExplicitFrame);
                RunTest(nameof(TestRendererRejectedRebuild), TestRendererRejectedRebuild);
                RunTest(nameof(TestPipelineUnresolvedShaderInitFails),
                    TestPipelineUnresolvedShaderInitFails);
                RunTest(nameof(TestRendererUnresolvedShaderRebuild),
                    TestRendererUnresolvedShaderRebuild);
                StartGpuExportTest();
            }
            catch (Exception error)
            {
                FailAndExit(error);
            }
        }

        // Per-test progress and total duration in the editor log, so a host run
        // log shows which tests ran, that they passed, and how long they took.
        private static System.Diagnostics.Stopwatch _suiteClock;
        private static int _testsPassed;

        private static void RunTest(string name, Action test)
        {
            test();
            _testsPassed++;
            Debug.Log("[NMOutputRuntimeTests] PASS " + name +
                " (" + _suiteClock.ElapsedMilliseconds + " ms total)");
        }

        private static void TestVerticalProgramCameraView()
        {
            PreloadPackageShaders();
            var graph = CreateSolidGraph();
            graph.Camera = new ProgramCameraSpec { Pos = new double[] { 0, 5, 0 } };
            var pipeline = new NMPipeline(graph);
            try
            {
                pipeline.Init(2, 2);
                pipeline.Render(0f);
                Vector4 right = Shader.GetGlobalMatrix("_NM_ViewMatrix").GetRow(0);
                Check(right == new Vector4(1f, 0f, 0f, 0f),
                    "a camera looking straight down keeps world +X on the right");

                graph.Camera.Pos = new double[] { 5, 0, 0 };
                graph.Camera.Up = new double[] { 1, 0, 0 };
                pipeline.Render(0.25f);
                right = Shader.GetGlobalMatrix("_NM_ViewMatrix").GetRow(0);
                Check(right == new Vector4(0f, -1f, 0f, 0f),
                    "a camera with a parallel custom up vector preserves the reference orientation");
            }
            finally
            {
                pipeline.Dispose();
            }
        }

        private static void TestPrecompiledGraphCameraAndVolumeParity()
        {
            PreloadPackageShaders();
            string effectsDir = System.IO.Path.GetFullPath("Packages/com.noisemaker.hlsl/Effects");
            var registry = LoadEffectRegistry();

            ulong RenderWithRenderer(string dsl, string graphJson, float normalizedTime, out int nonzeroAlpha, out RenderGraph loadedGraph)
            {
                var go = new GameObject("NM precompiled graph parity test");
                go.SetActive(false);
                try
                {
                    var renderer = go.AddComponent<NMRenderer>();
                    renderer.Dsl = dsl;
                    renderer.GraphJson = graphJson != null ? TextAssetFromJson(graphJson) : null;
                    renderer.EffectsDirectory = dsl != null ? effectsDir : null;
                    renderer.RenderWidth = renderer.RenderHeight = 64;
                    renderer.Animate = false;
                    go.SetActive(true);
                    renderer.Rebuild();
                    Check(renderer.Pipeline != null && renderer.Graph != null, "renderer failed to build pipeline");
                    loadedGraph = renderer.Graph;
                    renderer.RenderFrame(normalizedTime);
                    return TextureFingerprint(renderer.Output, out nonzeroAlpha);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }

            // 1. Non-default literal camera(...) program: NMRenderer.GraphJson matches NMRenderer.Dsl
            // pixel-identically and differs from the same program with DefaultCamera.
            const string cameraDsl =
                "search synth, synth3d, render\n" +
                "camera(pos: [0, 0, 2], target: [0, 0, 0], up: [0, 1, 0], fov: 35, height: 2)\n" +
                "heightmap3d(heightTex: testPattern(pattern: gradient), colorTex: testPattern(pattern: colorBars), " +
                "volumeSize: x32, heightScale: 0.6, baseHeight: 0.1)" +
                ".renderLandscape3d(filtering: isosurface, viewMode: perspective, " +
                "rotation: vec3(35.523383, 28.64789, 0), translation: vec3(0, 0.3, 0), zoom: 0.8, " +
                "lightDirection: vec3(-0.4, 0.85, 0.6)).write(o0)\n" +
                "render(o0)";
            const string defaultCameraDsl =
                "search synth, synth3d, render\n" +
                "heightmap3d(heightTex: testPattern(pattern: gradient), colorTex: testPattern(pattern: colorBars), " +
                "volumeSize: x32, heightScale: 0.6, baseHeight: 0.1)" +
                ".renderLandscape3d(filtering: isosurface, viewMode: perspective, " +
                "rotation: vec3(35.523383, 28.64789, 0), translation: vec3(0, 0.3, 0), zoom: 0.8, " +
                "lightDirection: vec3(-0.4, 0.85, 0.6)).write(o0)\n" +
                "render(o0)";
            RenderGraph liveCameraGraph = Noisemaker.Hlsl.Compiler.DslCompiler.Compile(cameraDsl, registry);
            string cameraGraphJson = Noisemaker.Hlsl.Compiler.DslCompiler.ToNormalizedJson(liveCameraGraph);

            ulong dslCamFp = RenderWithRenderer(cameraDsl, null, 0.25f, out int dslCamAlpha, out _);
            ulong jsonCamFp = RenderWithRenderer(null, cameraGraphJson, 0.25f, out int jsonCamAlpha, out RenderGraph jsonCamGraph);
            ulong defaultCamFp = RenderWithRenderer(defaultCameraDsl, null, 0.25f, out _, out _);
            Check(dslCamAlpha > 0 && jsonCamAlpha == dslCamAlpha, "camera program rendered empty output");
            Check(jsonCamGraph.Camera != null && jsonCamGraph.Camera.Fov == 35.0 && jsonCamGraph.Camera.Pos[2] == 2.0,
                "NMRenderer.GraphJson did not populate RenderGraph.Camera");
            Check(jsonCamFp == dslCamFp, "NMRenderer.GraphJson output diverged from NMRenderer.Dsl for camera(...) program");
            Check(jsonCamFp != defaultCamFp, "camera(...) test scene did not distinguish declared camera from DefaultCamera");

            // 2. Animated bound camera(...) program: NMRenderer.GraphJson matches NMRenderer.Dsl across frames.
            const string boundCameraDsl =
                "search synth, synth3d, render\n" +
                "camera(pos: [osc(min: 0.49, max: 0.51, speed: 1), 0, 2], fov: 45)\n" +
                "heightmap3d(heightTex: testPattern(pattern: gradient), colorTex: testPattern(pattern: colorBars), " +
                "volumeSize: x32, heightScale: 0.6, baseHeight: 0.1)" +
                ".renderLandscape3d(filtering: isosurface, viewMode: perspective, " +
                "rotation: vec3(35.523383, 28.64789, 0), translation: vec3(0, 0.3, 0), zoom: 0.8, " +
                "lightDirection: vec3(-0.4, 0.85, 0.6)).write(o0)\n" +
                "render(o0)";
            string boundCameraJson = Noisemaker.Hlsl.Compiler.DslCompiler.ToNormalizedJson(
                Noisemaker.Hlsl.Compiler.DslCompiler.Compile(boundCameraDsl, registry));
            ulong dslBoundFp = RenderWithRenderer(boundCameraDsl, null, 0.25f, out int dslBoundAlpha, out _);
            ulong jsonBoundFp = RenderWithRenderer(null, boundCameraJson, 0.25f, out int jsonBoundAlpha, out RenderGraph jsonBoundGraph);
            Check(dslBoundAlpha > 0 && jsonBoundAlpha == dslBoundAlpha, "bound camera program rendered empty output");
            Check(jsonBoundGraph.Camera != null && jsonBoundGraph.Camera.Bindings.ContainsKey("pos"),
                "NMRenderer.GraphJson did not restore camera binding");
            Check(jsonBoundFp == dslBoundFp, "NMRenderer.GraphJson diverged from NMRenderer.Dsl for bound camera(...)");

            // 3. synth3d/noise3d().render3d() volume program: pass.viewport round-trips and matches live DSL.
            const string volumeDsl =
                "search synth3d, render\n" +
                "noise3d(volumeSize: x32).render3d().write(o0)\n" +
                "render(o0)";
            RenderGraph liveVolumeGraph = Noisemaker.Hlsl.Compiler.DslCompiler.Compile(volumeDsl, registry);
            string volumeGraphJson = Noisemaker.Hlsl.Compiler.DslCompiler.ToNormalizedJson(liveVolumeGraph);
            ulong dslVolFp = RenderWithRenderer(volumeDsl, null, 0.25f, out int dslVolAlpha, out _);
            ulong jsonVolFp = RenderWithRenderer(null, volumeGraphJson, 0.25f, out int jsonVolAlpha, out RenderGraph jsonVolGraph);
            Check(dslVolAlpha > 0 && jsonVolAlpha == dslVolAlpha, "volume program rendered empty output");
            Check(jsonVolGraph.Passes.Count > 0 && jsonVolGraph.Passes[0].ViewportWidth != null &&
                  jsonVolGraph.Passes[0].ViewportHeight != null,
                "NMRenderer.GraphJson did not restore synth3d pass.viewport");
            Check(jsonVolFp == dslVolFp, "NMRenderer.GraphJson diverged from NMRenderer.Dsl for noise3d().render3d()");
        }

        private static void TestParticleTrailSimulationClock()
        {
            PreloadPackageShaders();
            RenderGraph graph = Noisemaker.Hlsl.Compiler.DslCompiler.Compile(
                "search points, render, synth\n" +
                "camera(pos: [0, 0, 2], target: [0, 0, 0], up: [0, 1, 0], fov: 70, height: 2)\n" +
                "perlin(scale: 35, colorMode: rgb).write(o1)\n" +
                "perlin(scale: 22, octaves: 4, colorMode: mono).write(o2)\n" +
                "solid().pointsEmit(stateSize: x256)" +
                ".heightGrid(heightTex: read(o2), diffuseTex: read(o1), heightScale: 25)" +
                ".pointsRender(viewMode: perspective, rotation: vec3(31.512679, 0, 0), " +
                "translation: vec3(0, -0.3, 0.55), zoom: 0.8).write(o0)\nrender(o0)",
                LoadEffectRegistry());
            var pipeline = new NMPipeline(graph);
            try
            {
                pipeline.Init(256, 256);
                pipeline.Render(0.25f);
                ulong initial = TextureFingerprint(pipeline.GetOutput(), out _);
                pipeline.Render(0.25f);
                Check(TextureFingerprint(pipeline.GetOutput(), out _) == initial &&
                    pipeline.FrameIndex == 2,
                    "redrawing at the same loop time advanced the particle trail");

                pipeline.Render(0.252f);
                Check(TextureFingerprint(pipeline.GetOutput(), out _) != initial,
                    "the next simulation grid step did not advance the particle trail");
            }
            finally { pipeline.Dispose(); }
        }

        private static void TestConditionalSimulationWriter()
        {
            PreloadPackageShaders();
            RenderGraph graph = CreateSolidGraph();
            graph.Passes[0].Outputs["color"] = "global_memory";
            graph.Passes[0].Conditions = new PassConditions
            {
                RunIf = new List<PassCondition> { new PassCondition { Uniform = "frame", EqualsValue = 0 } }
            };
            graph.Passes[1].Inputs["src"] = "global_memory";

            var pipeline = new NMPipeline(graph);
            try
            {
                pipeline.Init(2, 2);
                pipeline.Render(0.25f);
                ulong initial = TextureFingerprint(pipeline.GetOutput(), out int nonzeroAlpha);
                Check(nonzeroAlpha != 0, "the conditional writer did not run on the first simulation step");

                graph.Passes[0].Uniforms["color"] = UniformValue.Of(new double[] { 1, 0, 0 });
                pipeline.Render(0.252f);
                Check(TextureFingerprint(pipeline.GetOutput(), out _) == initial,
                    "a skipped simulation writer did not preserve the last write");
            }
            finally { pipeline.Dispose(); }
        }

        private static void TestResourcePlanResolvedTextures()
        {
            PreloadPackageShaders();
            var graph = CreateResourcePlanGraph();
            var pipeline = new NMPipeline(graph);
            try
            {
                pipeline.Init(2, 2);
                var pooled = pipeline.ResolveRead("solid_out");
                Check(ReferenceEquals(pooled, pipeline.ResolveRead("pooled_other")),
                    "resource-plan fixture did not pool its compatible textures");
                var refused = pipeline.ResolveRead("refused");
                Check(!ReferenceEquals(pooled, refused),
                    "first-read fixture did not receive a dedicated texture");

                var plan = ReadResourcePlanWithoutAllocation(pipeline);
                Check(plan.Textures.Count == 2 && plan.SharedTextures.Count == 1,
                    "resource plan grouped a refused texture with its pooled slot");
                Check(plan.SharedTextures[0].Count == 2 &&
                    plan.SharedTextures[0].Contains("solid_out") &&
                    plan.SharedTextures[0].Contains("pooled_other"),
                    "resource plan reported the wrong pooled members");
                CheckResourcePlanRecord(plan, "refused", refused);

                graph.Textures.Add("not_created", new TextureSpec
                {
                    Width = Dim.FromScreen(), Height = Dim.FromScreen(), Format = "rgba16f"
                });
                graph.Allocations.Add("not_created", "phys_0");
                plan = ReadResourcePlanWithoutAllocation(pipeline);
                foreach (var record in plan.Textures)
                    Check(!record.VirtualTextures.Contains("not_created"),
                        "resource plan included an unmaterialized dedicated texture");
            }
            finally { pipeline.Dispose(); }

            foreach (string mismatch in new[] { "width", "height", "format", "is3D" })
            {
                graph = CreateResourcePlanGraph();
                pipeline = new NMPipeline(graph);
                try
                {
                    pipeline.Init(2, 2);
                    TextureSpec spec = graph.Textures["solid_out"];
                    switch (mismatch)
                    {
                        case "width": spec.Width = Dim.FromNumber(1); break;
                        case "height": spec.Height = Dim.FromNumber(1); break;
                        case "format": spec.Format = "rgba32f"; break;
                        case "is3D": spec.Is3D = true; break;
                    }

                    var plan = ReadResourcePlanWithoutAllocation(pipeline);
                    foreach (var record in plan.Textures)
                        Check(!record.VirtualTextures.Contains("solid_out"),
                            "resource plan included an unmaterialized " + mismatch + " fallback");
                    Check(pipeline.GetStoredTexture("solid_out") == null,
                        "resource query created a " + mismatch + " fallback");

                    var dedicated = pipeline.ResolveRead("solid_out");
                    var pooled = pipeline.ResolveRead("pooled_other");
                    Check(!ReferenceEquals(dedicated, pooled),
                        mismatch + " fixture did not receive a dedicated texture");
                    plan = ReadResourcePlanWithoutAllocation(pipeline);
                    Check(plan.Textures.Count == 2 && plan.SharedTextures.Count == 0,
                        "resource plan grouped a " + mismatch + " fallback with its pooled slot");
                    CheckResourcePlanRecord(plan, "solid_out", dedicated);
                    CheckResourcePlanRecord(plan, "pooled_other", pooled);
                }
                finally { pipeline.Dispose(); }
            }
        }

        private static RenderGraph CreateResourcePlanGraph()
        {
            var graph = CreateSolidGraph();
            foreach (string id in new[] { "pooled_other", "refused" })
            {
                graph.Textures.Add(id, new TextureSpec
                {
                    Width = Dim.FromScreen(), Height = Dim.FromScreen(), Format = "rgba16f"
                });
                graph.Allocations.Add(id, "phys_0");
            }
            var readFirst = new Pass
            {
                Id = "read-first", PassType = PassType.Blit, Func = "blit", ProgName = "blit"
            };
            readFirst.Inputs.Add("src", "refused");
            readFirst.Outputs.Add("color", "pooled_other");
            graph.Passes.Add(readFirst);
            return graph;
        }

        private static ResourcePlan ReadResourcePlanWithoutAllocation(NMPipeline pipeline)
        {
            var field = typeof(NMPipeline).GetField("_store",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Check(field != null, "pipeline texture store was not found");
            var store = (TextureStore)field.GetValue(pipeline);
            var before = new Dictionary<string, RenderTexture>();
            foreach (string id in store.Keys) before.Add(id, store.Get(id));
            var plan = pipeline.GetResourcePlan();
            var after = new HashSet<string>(store.Keys);
            Check(after.SetEquals(before.Keys), "resource query changed allocated texture keys");
            foreach (var entry in before)
                Check(ReferenceEquals(entry.Value, store.Get(entry.Key)) && entry.Value.IsCreated(),
                    "resource query replaced or released a texture");
            return plan;
        }

        private static void CheckResourcePlanRecord(ResourcePlan plan, string id,
            RenderTexture actual)
        {
            ResourcePlanRecord match = null;
            foreach (var record in plan.Textures)
                if (record.VirtualTextures.Contains(id))
                {
                    Check(match == null, "resource plan duplicated " + id);
                    match = record;
                }
            Check(match != null && match.VirtualTextures.Count == 1,
                "resource plan did not keep " + id + " on its own record");
            string format = actual.format == RenderTextureFormat.ARGBFloat ? "rgba32f" : "rgba16f";
            Check(match.Width == actual.width && match.Height == actual.height &&
                match.Format == format, "resource plan reported the wrong specification for " + id);
        }

        private static void TestNoiseTypeMaterialVariants()
        {
            PreloadPackageShaders();
            var registry = new NMShaderRegistry();
            try
            {
                var simplex = new Pass { Namespace = "synth", Func = "noise", ProgName = "noise" };
                simplex.Defines.Add("NOISE_TYPE", 10);
                var sine = new Pass { Namespace = "synth", Func = "noise", ProgName = "noise" };
                sine.Defines.Add("NOISE_TYPE", 11);

                Material simplexMaterial = registry.ResolveMaterial(simplex);
                Material sineMaterial = registry.ResolveMaterial(sine);
                Check(simplexMaterial != null && sineMaterial != null,
                    "noise type materials must resolve");
                Check(!ReferenceEquals(simplexMaterial, sineMaterial),
                    "different noise types must retain distinct materials for deferred draws");
                Check(ReferenceEquals(simplexMaterial, registry.ResolveMaterial(simplex)),
                    "noise type material must be cached");
                Check(simplexMaterial.IsKeywordEnabled("NM_NOISE_TYPE_10") &&
                      !simplexMaterial.IsKeywordEnabled("NM_NOISE_TYPE_11"),
                    "simplex material must select only the simplex variant");
                Check(sineMaterial.IsKeywordEnabled("NM_NOISE_TYPE_11") &&
                      !sineMaterial.IsKeywordEnabled("NM_NOISE_TYPE_10"),
                    "sine material must select only the sine variant");
            }
            finally
            {
                registry.Dispose();
            }
        }

        private static void TestSinkManager()
        {
            int reported = 0;
            var manager = new NMSinkManager((error, sink) => reported++);
            var descriptor = new NMOutputDescriptor(4, 3, NMOutputAlphaMode.Premultiplied);
            manager.Configure(descriptor);

            var first = new RecordingSink();
            var second = new RecordingSink();
            manager.Add(first);
            Action removeSecond = manager.Add(second);
            first.OnSubmit = removeSecond;

            Check(ReferenceEquals(first.Descriptor, descriptor), "late sink was not configured");
            Check(ReferenceEquals(second.Descriptor, descriptor), "late sink descriptor changed");
            Throws<InvalidOperationException>(() => manager.Add(first), "duplicate sink accepted");

            var source = new RenderTexture(1, 1, 0);
            try
            {
                manager.Submit(source, 10.0);
                Check(first.Submissions == 1, "active sink missed submission");
                Check(second.Submissions == 0, "removed sink ran during reentrant submit");
                Check(second.Closes == 1, "removed sink was not closed exactly once");
                removeSecond();
                Check(second.Closes == 1, "removal callback was not idempotent");
                Check(manager.Stats[first].Accepted == 1, "accepted sink stat is wrong");

                first.OnConfigure = () => throw new InvalidOperationException("configure failure");
                manager.Configure(descriptor);
                Check(manager.Stats[first].Failed == 1, "configure failure stat is wrong");
                Check(reported == 1, "configure failure was not isolated and reported");

                Check(!manager.ShouldDeferRender(), "non-deferring sink should not defer render");
                first.Defer = true;
                Check(manager.ShouldDeferRender(), "active deferring sink did not defer render");
                first.Defer = false;
                Check(!manager.ShouldDeferRender(), "restored non-deferring sink deferred render");

                first.ThrowOnDefer = true;
                Check(!manager.ShouldDeferRender(), "throwing defer sink should not defer render");
                Check(manager.Stats[first].Failed == 2, "throwing defer stat was not incremented");
                Check(reported == 2, "throwing defer error was not isolated and reported");
                first.ThrowOnDefer = false;
            }
            finally
            {
                source.Release();
                UnityEngine.Object.DestroyImmediate(source);
            }

            first.ThrowOnClose = true;
            var closeOptions = new NMOutputCloseOptions(true);
            Throws<InvalidOperationException>(() => manager.Close(closeOptions),
                "sink close failure was swallowed");
            Check(first.Closes == 1, "manager did not close its sink");
            Check(ReferenceEquals(first.CloseOptions, closeOptions), "close options were not forwarded");
            Check(!manager.ShouldDeferRender(), "closed manager reported deferral");
            manager.Close();
            Check(!manager.ShouldDeferRender(), "double-closed manager reported deferral");

            var multiMgr = new NMSinkManager((error, sink) => reported++);
            var sinkA = new RecordingSink();
            var sinkB = new RecordingSink();
            var defaultSink = new DefaultInterfaceSink();
            multiMgr.Add(sinkA);
            multiMgr.Add(sinkB);
            multiMgr.Add(defaultSink);
            Check(!multiMgr.ShouldDeferRender(), "multi-sink manager with non-deferring sinks deferred render");

            sinkB.Defer = true;
            Check(multiMgr.ShouldDeferRender(), "second sink deferral was not honoured");

            sinkA.ThrowOnDefer = true;
            Check(multiMgr.ShouldDeferRender(), "throwing sink prevented subsequent sink deferral");
            Check(multiMgr.Stats[sinkA].Failed == 1, "throwing sink stat in multi-mgr not incremented");
            sinkA.ThrowOnDefer = false;
            sinkB.Defer = false;
            Check(!multiMgr.ShouldDeferRender(), "reset multi-sink manager deferred render");
            multiMgr.Close();

            var closingManager = new NMSinkManager();
            closingManager.Configure(descriptor);
            var closesDuringConfigure = new RecordingSink();
            closesDuringConfigure.OnConfigure = () => closingManager.Close();
            Throws<InvalidOperationException>(() => closingManager.Add(closesDuringConfigure),
                "add accepted a sink after its configure callback closed the manager");
            Check(closingManager.Stats.Count == 0,
                "closed manager retained a sink added during configure");
            Check(closesDuringConfigure.Closes == 1,
                "sink added during reentrant close was not closed exactly once");

            var readdingManager = new NMSinkManager();
            readdingManager.Configure(descriptor);
            var readdingSink = new RecordingSink();
            bool reentered = false;
            readdingSink.OnConfigure = () =>
            {
                if (reentered) return;
                reentered = true;
                readdingManager.Add(readdingSink);
            };
            Throws<InvalidOperationException>(() => readdingManager.Add(readdingSink),
                "reentrant add accepted a duplicate sink");
            Check(readdingManager.Stats.Count == 1,
                "reentrant add changed the registered sink count");
            readdingManager.Close();
            Check(readdingSink.Closes == 1,
                "reentrant add left an orphaned duplicate registration");
        }

        private static void TestFrameExportQueue()
        {
            int errors = 0;
            var adapter = new FakeFrameExportAdapter();
            var queue = new NMFrameExportQueue(adapter, 2, error => errors++);
            var descriptor = new NMOutputDescriptor(1, 1, NMOutputAlphaMode.Straight);
            queue.Configure(descriptor);
            Check(queue.Available, "configured queue should be available");

            var source = new RenderTexture(1, 1, 0);
            object firstContext = new object();
            bool firstCalled = false;
            try
            {
                Check(queue.Enqueue(source, 11.0, (frame, timestamp, context) =>
                {
                    Check(frame.Data[2] == 3, "frame payload changed");
                    Check(timestamp == 11.0, "frame timestamp changed");
                    Check(ReferenceEquals(context, firstContext), "frame context changed");
                    firstCalled = true;
                }, firstContext), "first frame was not accepted");

                Check(queue.Enqueue(source, 12.0, (frame, timestamp, context) =>
                {
                    throw new InvalidOperationException("callback failure");
                }), "second frame was not accepted");
                Check(!queue.Available, "saturated queue reported availability");
                Check(!queue.Enqueue(source, 13.0, (frame, timestamp, context) => { }),
                    "saturated queue accepted a frame");

                adapter.Slots[0].Ready = true;
                adapter.Slots[1].Ready = true;
                queue.Poll();
                Check(firstCalled, "ready frame callback did not run");
                Check(queue.Stats.Accepted == 2 && queue.Stats.Dropped == 1,
                    "queue accepted/dropped stats are wrong");
                Check(queue.Stats.Completed == 1 && queue.Stats.Failed == 1,
                    "queue completed/failed stats are wrong");
                Check(errors == 1, "callback failure was not isolated and reported");
                Check(queue.Available, "completed slots were not released");

                adapter.ThrowOnBegin = true;
                Check(!queue.Enqueue(source, 14.0, (frame, timestamp, context) => { }),
                    "begin failure was reported as accepted");
                Check(queue.Stats.Failed == 2 && errors == 2,
                    "begin failure stats are wrong");
            }
            finally
            {
                source.Release();
                UnityEngine.Object.DestroyImmediate(source);
            }

            queue.Close(new NMOutputCloseOptions(true));
            Check(adapter.DestroyCalls == 0, "backend-lost close touched adapter slots");
            queue.Close();

            adapter = new FakeFrameExportAdapter { ThrowOnCreateIndex = 1 };
            queue = new NMFrameExportQueue(adapter, 2);
            Throws<InvalidOperationException>(() => queue.Configure(descriptor),
                "partial slot allocation failure was swallowed");
            Check(adapter.DestroyCalls == 1, "partial slot allocation was not rolled back");
            Check(!queue.Available, "failed configuration left queue available");
            queue.Close();
        }

        private static void TestDeviceLimitPolicy()
        {
            RenderGraph graph = CreateDeviceLimitGraph();
            var pipeline = new NMPipeline(graph);
            try
            {
                ApplyDeviceLimits(pipeline, 8192, 32);

                Pass pass = graph.Passes[0];
                Check(pass.Uniforms["volumeSize"].Number == 64.0,
                    "unscoped volumeSize was not clamped to the texture limit");
                Check(pass.Uniforms["volumeSize_chain_0"].Number == 64.0,
                    "chain-scoped volumeSize was not clamped to the texture limit");
                Check(pass.Uniforms["volumeSize_node_0"].Number == 64.0,
                    "node-scoped volumeSize was not clamped to the texture limit");
                Check(pass.Uniforms["volumeSizeExtra"].Number == 128.0,
                    "an unrelated uniform was modified by volumeSize clamping");

                Check(graph.Textures["xyz"].Format == "rgba32f",
                    "the leading high-precision MRT attachment was demoted");
                Check(graph.Textures["vel"].Format == "rgba16f",
                    "the trailing high-precision MRT attachment was not demoted");
                Check(graph.Textures["rgba"].Format == "rgba8",
                    "the low-precision MRT attachment was modified");

                pipeline.SetUniform("volumeSize", 128.0);
                Check(pass.Uniforms["volumeSize"].Number == 64.0 &&
                    pass.Uniforms["volumeSize_chain_0"].Number == 64.0 &&
                    pass.Uniforms["volumeSize_node_0"].Number == 64.0,
                    "runtime volumeSize update bypassed the device clamp or scoped fan-out");
            }
            finally
            {
                pipeline.Dispose();
            }

            graph = CreateDeviceLimitGraph();
            pipeline = new NMPipeline(graph);
            try
            {
                ApplyDeviceLimits(pipeline, 16384, 64);
                Check(graph.Passes[0].Uniforms["volumeSize"].Number == 128.0,
                    "an admissible volumeSize was clamped");
                Check(graph.Textures["xyz"].Format == "rgba32f" &&
                    graph.Textures["vel"].Format == "rgba32f",
                    "an admissible MRT group was demoted");
            }
            finally
            {
                pipeline.Dispose();
            }

            graph = CreateDeviceLimitGraph();
            pipeline = new NMPipeline(graph);
            try
            {
                ApplyDeviceLimits(pipeline, 2048, 0);
                Check(graph.Passes[0].Uniforms["volumeSize"].Number == 32.0,
                    "volumeSize did not snap down again for a smaller texture limit");
                Check(graph.Textures["vel"].Format == "rgba32f",
                    "a missing MRT budget modified attachment formats");
            }
            finally
            {
                pipeline.Dispose();
            }
        }

        private static RenderGraph CreateDeviceLimitGraph()
        {
            var graph = new RenderGraph();
            var pass = new Pass { Id = "device-limits" };
            pass.Uniforms.Add("volumeSize", UniformValue.Of(128.0));
            pass.Uniforms.Add("volumeSize_chain_0", UniformValue.Of(128.0));
            pass.Uniforms.Add("volumeSize_node_0", UniformValue.Of(128.0));
            pass.Uniforms.Add("volumeSizeExtra", UniformValue.Of(128.0));
            pass.Outputs.Add("color", "xyz");
            pass.Outputs.Add("color1", "vel");
            pass.Outputs.Add("color2", "rgba");
            graph.Passes.Add(pass);
            graph.Textures.Add("xyz", new TextureSpec { Format = "rgba32f" });
            graph.Textures.Add("vel", new TextureSpec { Format = "rgba32f" });
            graph.Textures.Add("rgba", new TextureSpec { Format = "rgba8" });
            return graph;
        }

        private static void ApplyDeviceLimits(NMPipeline pipeline, int maxTextureSize,
            int maxColorBytesPerSample)
        {
            MethodInfo apply = typeof(NMPipeline).GetMethod("ApplyDeviceLimits",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Check(apply != null, "NMPipeline device-limit policy is missing");
            apply.Invoke(pipeline, new object[] { maxTextureSize, maxColorBytesPerSample });
        }

        // Shared mesh fixture for the mesh certification tests: a tiny closed
        // tetrahedron with explicit per-vertex normals (OBJ v//vn form, the same
        // shape the parity corpus exercises via share/meshes/sphere.obj).
        private const string MeshTestObj =
            "# parity tetra\n" +
            "v 0 1 0\n" +
            "v -1 -1 1\n" +
            "v 1 -1 1\n" +
            "v 0 -1 -1\n" +
            "vn 0 1 0\n" +
            "vn -0.5 -0.5 0.5\n" +
            "vn 0.5 -0.5 0.5\n" +
            "vn 0 -0.5 -0.5\n" +
            "f 1//1 2//2 3//3\n" +
            "f 1//1 3//3 4//4\n";

        // Certifies the chain-scoped mesh-binding fix: the compiled graph binds
        // global_mesh0_<attr>_chain_<n> aliases, which MUST resolve to the static
        // mesh-data triplet. Regression: the resolver treated the chain suffix as
        // part of the attribute name, fell through to a zeroed pooled RT, and
        // every mesh vertex read position (0,0,0,w=0) — nothing rasterized.
        private static void TestMeshChainScopeResolution()
        {
            PreloadPackageShaders();
            RenderGraph graph = Noisemaker.Hlsl.Compiler.DslCompiler.Compile(
                "search render\n\nmeshLoader()\n.meshRender()\n.write(o0)\n\nrender(o0)",
                LoadEffectRegistry());
            var pipeline = new NMPipeline(graph);
            try
            {
                pipeline.Init(64, 64);
                var staticPos = pipeline.GetStoredTexture("global_mesh0_positions");
                var staticNrm = pipeline.GetStoredTexture("global_mesh0_normals");
                Check(staticPos != null, "mesh0 positions RT missing after Init");
                Check(staticNrm != null, "mesh0 normals RT missing after Init");
                Check(ReferenceEquals(pipeline.ResolveRead("global_mesh0_positions_chain_0"), staticPos),
                    "chain-scoped positions binding did not resolve to the static mesh triplet");
                Check(ReferenceEquals(pipeline.ResolveRead("global_mesh0_normals_chain_0"), staticNrm),
                    "chain-scoped normals binding did not resolve to the static mesh triplet");

                int verts = pipeline.LoadMeshObj("mesh0", MeshTestObj);
                Check(verts == 6, "mesh upload vertex count mismatch: got " + verts);
                Check(ReadMeshTexelW(staticPos) == 1.0f,
                    "uploaded position texel lost its valid flag (w != 1)");
            }
            finally
            {
                pipeline.Dispose();
            }
        }

        // Certifies the mesh winding fix end-to-end: with the WGSL-style manual
        // clip-Y flip, Metal/Unity culls the NEAR hemisphere under Cull Back and
        // shades the far one — visible normals point -z, diffuse clamps to zero,
        // and the interior collapses to a flat ambient+rim field (measured
        // 131/255 = 0.514 on the parity sphere).
        [Serializable]
        private sealed class CanvasStrokeCase
        {
            public string name;
            public double x0, y0, x1, y1, width, r, g, b, a, exposure;
            public int repeats;
        }

        [Serializable]
        private sealed class CanvasStrokeCases
        {
            public int width, height;
            public CanvasStrokeCase[] cases;
        }

        private static void TestCpuOverlayCanvasPrimitives()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(
                "Packages/com.noisemaker.hlsl");
            Check(package != null, "CPU stroke fixture package is missing");
            string directory = System.IO.Path.Combine(package.resolvedPath, "Editor/Fixtures/CpuOverlay");
            var fixtures = JsonUtility.FromJson<CanvasStrokeCases>(
                System.IO.File.ReadAllText(System.IO.Path.Combine(directory, "cases.json")));
            var type = typeof(NMPipeline).Assembly.GetType("Noisemaker.Hlsl.NMWormOverlay", true);
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var inkType = type.GetNestedType("Ink", flags);
            var stroke = type.GetMethod("Stroke", flags | System.Reflection.BindingFlags.Static);
            Check(inkType != null && stroke != null, "CPU stroke implementation is missing");
            foreach (var fixture in fixtures.cases)
            {
                var pixels = new Color32[fixtures.width * fixtures.height];
                object ink = Activator.CreateInstance(inkType,
                    flags | System.Reflection.BindingFlags.Instance, null,
                    new object[] { fixture.r, fixture.g, fixture.b, fixture.a }, null);
                for (int repeat = 0; repeat < fixture.repeats; repeat++)
                    stroke.Invoke(null, new object[] { pixels, fixtures.width, fixtures.height,
                        fixture.x0, fixture.y0, fixture.x1, fixture.y1,
                        fixture.width, ink, fixture.exposure });
                byte[] expected = System.IO.File.ReadAllBytes(
                    System.IO.Path.Combine(directory, fixture.name + ".rgba"));
                Check(expected.Length == pixels.Length * 4, "CPU stroke fixture size is invalid");
                int maximum = 0;
                for (int y = 0; y < fixtures.height; y++)
                for (int x = 0; x < fixtures.width; x++)
                {
                    Color32 pixel = pixels[(fixtures.height - 1 - y) * fixtures.width + x];
                    int at = (y * fixtures.width + x) * 4;
                    int alpha = expected[at + 3];
                    int red = (expected[at] * alpha + 127) / 255;
                    int green = (expected[at + 1] * alpha + 127) / 255;
                    int blue = (expected[at + 2] * alpha + 127) / 255;
                    maximum = Math.Max(maximum, Math.Abs(pixel.r - red));
                    maximum = Math.Max(maximum, Math.Abs(pixel.g - green));
                    maximum = Math.Max(maximum, Math.Abs(pixel.b - blue));
                    maximum = Math.Max(maximum, Math.Abs(pixel.a - expected[at + 3]));
                }
                Check(maximum <= 1, "CPU Canvas stroke " + fixture.name + " max byte difference " + maximum);
                Debug.Log("[NMOutputRuntimeTests] CPU Canvas stroke " + fixture.name + " max=" + maximum);
            }
        }

        private static void TestRollingOverlayShaders()
        {
            PreloadPackageShaders();
            var effects = LoadEffectRegistry();
            foreach (string effect in new[] { "fibers", "scratches", "strayHair" })
            {
                RenderGraph graph = Noisemaker.Hlsl.Compiler.DslCompiler.Compile(
                    "search synth, filter\nsolid(color: #2b2b2b)." + effect + "().write(o0)\nrender(o0)",
                    effects);
                var pipeline = new NMPipeline(graph);
                try
                {
                    pipeline.Init(64, 64);
                    pipeline.Render(0.25f);
                    Shader shader = FindShader("Noisemaker/filter/" + effect);
                    Check(shader != null && shader.isSupported && !ShaderUtil.ShaderHasError(shader) &&
                        pipeline.GetOutput() != null && pipeline.CpuOverlaysReady,
                        effect + " did not render through its rolling shader passes");
                }
                finally { pipeline.Dispose(); }
            }
        }

        private static void TestCpuOverlayLifecycle()
        {
            PreloadPackageShaders();
            RenderGraph graph = Noisemaker.Hlsl.Compiler.DslCompiler.Compile(
                "search synth, filter\nshaders 1.5.48\n\nsolid(color: #2b2b2b).scratches(density: 0.3, seed: 1).write(o0)\nrender(o0)",
                LoadEffectRegistry(),
                legacyStore: Noisemaker.Hlsl.Compiler.Legacy1xStore.TryLoadDefaultPackageStore());
            string overlayId = null;
            foreach (Pass pass in graph.Passes)
                if (pass.EffectKey == "filter.scratches")
                    pass.Inputs.TryGetValue("overlayTex", out overlayId);
            Check(!string.IsNullOrEmpty(overlayId), "scratches graph has no overlayTex input");

            var pipeline = new NMPipeline(graph);
            try
            {
                pipeline.Init(64, 64);
                int nonzero;
                ulong initial = TextureFingerprint(pipeline.ResolveRead(overlayId), out nonzero);
                Check(nonzero > 0, "CPU overlay is empty after Init");

                pipeline.SetUniform("density", 0.8);
                ulong changedDensity = TextureFingerprint(pipeline.ResolveRead(overlayId), out nonzero);
                Check(nonzero > 0 && changedDensity != initial,
                    "density update did not regenerate CPU overlay");

                pipeline.SetUniform("seed", 2);
                ulong changedSeed = TextureFingerprint(pipeline.ResolveRead(overlayId), out nonzero);
                Check(nonzero > 0 && changedSeed != changedDensity,
                    "seed update did not regenerate CPU overlay");

                pipeline.Resize(128, 128);
                RenderTexture resized = pipeline.ResolveRead(overlayId);
                Check(resized != null && resized.width == 128 && resized.height == 128,
                    "CPU overlay did not resize with the pipeline");
                TextureFingerprint(resized, out nonzero);
                Check(nonzero > 0, "CPU overlay is empty after Resize");
            }
            finally { pipeline.Dispose(); }
        }

        private static void TestLargeCpuOverlayExplicitRender()
        {
            PreloadPackageShaders();
            RenderGraph graph = Noisemaker.Hlsl.Compiler.DslCompiler.Compile(
                "search synth, filter\nshaders 1.5.48\n\nsolid(color: #2b2b2b).strayHair(density: 0.5, seed: 1).write(o0)\nrender(o0)",
                LoadEffectRegistry(),
                legacyStore: Noisemaker.Hlsl.Compiler.Legacy1xStore.TryLoadDefaultPackageStore());
            string overlayId = null;
            foreach (Pass pass in graph.Passes)
                if (pass.EffectKey == "filter.strayHair")
                    pass.Inputs.TryGetValue("overlayTex", out overlayId);
            Check(!string.IsNullOrEmpty(overlayId), "strayHair graph has no overlayTex input");

            var pipeline = new NMPipeline(graph);
            try
            {
                pipeline.Init(1024, 1024);
                Check(!pipeline.CpuOverlaysReady,
                    "large overlay was not scheduled asynchronously");
                pipeline.Render(0.25f);
                Check(pipeline.CpuOverlaysReady,
                    "explicit render returned before large overlay completed");
                int nonzero;
                ulong initial = TextureFingerprint(pipeline.ResolveRead(overlayId), out nonzero);
                Check(nonzero > 0, "large CPU overlay is empty after render");

                pipeline.SetUniform("seed", 2);
                Check(!pipeline.CpuOverlaysReady,
                    "large seed change was not scheduled asynchronously");
                pipeline.Render(0.25f);
                ulong changed = TextureFingerprint(pipeline.ResolveRead(overlayId), out nonzero);
                Check(pipeline.CpuOverlaysReady && nonzero > 0 && changed != initial,
                    "large seed change was not ready for explicit render");
            }
            finally { pipeline.Dispose(); }
        }

        private static void TestLargeRendererExplicitFrame()
        {
            PreloadPackageShaders();
            var gameObject = new GameObject("NM explicit overlay test");
            gameObject.SetActive(false);
            try
            {
                var renderer = gameObject.AddComponent<NMRenderer>();
                renderer.Dsl = "search synth, filter\nshaders 1.5.48\n\nsolid(color: #2b2b2b).strayHair(density: 0.5, seed: 1).write(o0)\nrender(o0)";
                renderer.EffectsDirectory = System.IO.Path.GetFullPath(
                    "Packages/com.noisemaker.hlsl/Effects");
                renderer.RenderWidth = renderer.RenderHeight = 1024;
                renderer.Animate = false;
                gameObject.SetActive(true);
                renderer.Rebuild();
                Check(renderer.Pipeline != null && !renderer.Pipeline.CpuOverlaysReady,
                    "large renderer overlay was not scheduled");
                var sink = new RecordingSink();
                renderer.Pipeline.AddSink(sink);

                renderer.RenderFrame(0.25f);
                Check(renderer.Output != null && renderer.Pipeline.CpuOverlaysReady &&
                    renderer.Pipeline.FrameIndex == 1,
                    "explicit RenderFrame returned before its output was ready");
                renderer.RenderFrame(0.5f, 4321.5);
                Check(renderer.Output != null && renderer.Pipeline.FrameIndex == 2 &&
                    sink.Submissions == 2 && sink.LastTimestamp == 4321.5,
                    "explicit frames lost their output or presentation timestamp");

                renderer.Resize(512, 512);
                renderer.RenderFrame(0.75f);
                Check(renderer.Output != null && renderer.Output.width == 512 &&
                    renderer.Output.height == 512,
                    "explicit frame after resize exposed stale output dimensions");
            }
            finally { UnityEngine.Object.DestroyImmediate(gameObject); }
        }

        // A rejected rebuild keeps the accepted program rendering (reference
        // canvas._compile: a rejected compile keeps the previous pipeline).
        // Before the Rebuild ordering fix, the accepted pipeline was disposed
        // before the candidate source compiled, so a rejected DSL killed the
        // output. Mirror of test_rejected_shader_recompile.mjs: program A
        // renders, a rejected rebuild keeps program A's pipeline, output and
        // frame counter, and a later valid rebuild installs program B.
        private static void TestRendererRejectedRebuild()
        {
            PreloadPackageShaders();
            var gameObject = new GameObject("NM rejected rebuild test");
            gameObject.SetActive(false);
            try
            {
                var renderer = gameObject.AddComponent<NMRenderer>();
                renderer.Dsl = "search synth\nsolid(1.0, 0.0, 0.0).write(o0)\nrender(o0)";
                renderer.EffectsDirectory = System.IO.Path.GetFullPath(
                    "Packages/com.noisemaker.hlsl/Effects");
                renderer.RenderWidth = renderer.RenderHeight = 64;
                renderer.Animate = false;
                gameObject.SetActive(true);
                renderer.Rebuild();
                Check(renderer.Pipeline != null, "the accepted program built a pipeline");
                renderer.RenderFrame(0.25f);
                Check(renderer.Output != null, "the accepted program rendered");
                NMPipeline accepted = renderer.Pipeline;
                RenderTexture acceptedOutput = renderer.Output;
                int framesBefore = accepted.FrameIndex;

                renderer.Dsl = "this is not valid noisemaker dsl";
                renderer.Rebuild();
                Check(ReferenceEquals(renderer.Pipeline, accepted),
                    "a rejected rebuild must keep the accepted pipeline");
                Check(ReferenceEquals(renderer.Output, acceptedOutput),
                    "a rejected rebuild must keep the accepted output");
                renderer.RenderFrame(0.5f);
                Check(ReferenceEquals(renderer.Pipeline, accepted) &&
                    accepted.FrameIndex == framesBefore + 1 &&
                    renderer.Output != null,
                    "the accepted program must keep rendering after a rejected rebuild");

                renderer.Dsl = "search synth\nsolid(0.0, 0.0, 1.0).write(o0)\nrender(o0)";
                renderer.Rebuild();
                Check(!ReferenceEquals(renderer.Pipeline, accepted),
                    "a later valid rebuild must install a new pipeline");
                renderer.RenderFrame(0.75f);
                Check(renderer.Output != null,
                    "the later program must render after a valid rebuild");
            }
            finally { UnityEngine.Object.DestroyImmediate(gameObject); }
        }

        // The compilePrograms analog throws when a pass's shader does not
        // resolve, so a candidate with missing shaders fails init and never
        // replaces a pipeline that still renders.
        private static void TestPipelineUnresolvedShaderInitFails()
        {
            PreloadPackageShaders();
            RenderGraph graph = CreateSolidGraph();
            graph.Passes[0].Func = "noSuchEffect";
            graph.Passes[0].ProgName = "no_such_effect";
            var pipeline = new NMPipeline(graph);
            try
            {
                Throws<InvalidOperationException>(() => pipeline.Init(2, 2),
                    "init must reject a pass whose shader does not resolve");
            }
            finally { pipeline.Dispose(); }
        }

        // Mirror of test_rejected_shader_recompile.mjs's init-failure leg, driven
        // through NMRenderer.Rebuild: a candidate whose shader does not resolve
        // fails init (the compilePrograms analog), and Rebuild rethrows after
        // dropping the candidate, so the accepted pipeline, output and frame
        // counter stay usable.
        private static void TestRendererUnresolvedShaderRebuild()
        {
            PreloadPackageShaders();
            var gameObject = new GameObject("NM unresolved shader rebuild test");
            gameObject.SetActive(false);
            try
            {
                var renderer = gameObject.AddComponent<NMRenderer>();
                renderer.Dsl = "search synth\nsolid(1.0, 0.0, 0.0).write(o0)\nrender(o0)";
                renderer.EffectsDirectory = System.IO.Path.GetFullPath(
                    "Packages/com.noisemaker.hlsl/Effects");
                renderer.RenderWidth = renderer.RenderHeight = 64;
                renderer.Animate = false;
                gameObject.SetActive(true);
                renderer.Rebuild();
                Check(renderer.Pipeline != null, "the accepted program built a pipeline");
                renderer.RenderFrame(0.25f);
                Check(renderer.Output != null, "the accepted program rendered");
                NMPipeline accepted = renderer.Pipeline;
                RenderTexture acceptedOutput = renderer.Output;
                int framesBefore = accepted.FrameIndex;

                renderer.GraphJson = TextAssetFromJson(UnresolvedShaderGraphJson());
                Throws<InvalidOperationException>(() => renderer.Rebuild(),
                    "a rebuild whose shader does not resolve must throw");
                Check(ReferenceEquals(renderer.Pipeline, accepted),
                    "a failed rebuild init must keep the accepted pipeline");
                Check(ReferenceEquals(renderer.Output, acceptedOutput),
                    "a failed rebuild init must keep the accepted output");
                renderer.RenderFrame(0.5f);
                Check(ReferenceEquals(renderer.Pipeline, accepted) &&
                    accepted.FrameIndex == framesBefore + 1 &&
                    renderer.Output != null,
                    "the accepted program must keep rendering after a failed rebuild");
            }
            finally { UnityEngine.Object.DestroyImmediate(gameObject); }
        }

        // Graph JSON mirroring CreateSolidGraph, with an effect name no shader
        // resolves; the pipeline source NMRenderer loads as GraphJson.
        private static string UnresolvedShaderGraphJson()
        {
            return "{" +
                "\"id\":\"unresolved-shader-rebuild-test\"," +
                "\"renderSurface\":\"o0\"," +
                "\"passes\":[" +
                "{\"id\":\"solid\",\"passType\":\"effect\",\"namespace\":\"synth\"," +
                "\"func\":\"noSuchEffect\",\"progName\":\"no_such_effect\"," +
                "\"outputs\":{\"color\":\"solid_out\"}," +
                "\"uniforms\":{\"color\":[0.2,0.4,0.6],\"alpha\":1.0}}," +
                "{\"id\":\"write\",\"passType\":\"blit\",\"func\":\"blit\"," +
                "\"progName\":\"blit\",\"inputs\":{\"src\":\"solid_out\"}," +
                "\"outputs\":{\"color\":\"global_o0\"}}]," +
                "\"allocations\":{\"solid_out\":\"phys_0\"}," +
                "\"textures\":{\"solid_out\":{\"width\":\"screen\"," +
                "\"height\":\"screen\",\"format\":\"rgba16f\"}}}";
        }

        // Editor-only TextAsset construction from JSON text (TextAsset(byte[])
        // decodes UTF-8 for its text property).
        private static TextAsset TextAssetFromJson(string json)
        {
            return new TextAsset(System.Text.Encoding.UTF8.GetBytes(json));
        }

        private static ulong TextureFingerprint(RenderTexture source, out int nonzeroAlpha)
        {
            Check(source != null, "texture missing");
            RenderTexture previous = RenderTexture.active;
            var readback = new Texture2D(source.width, source.height,
                TextureFormat.RGBA32, false, true);
            try
            {
                RenderTexture.active = source;
                readback.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                readback.Apply();
                Color32[] pixels = readback.GetPixels32();
                nonzeroAlpha = 0;
                ulong hash = 14695981039346656037UL;
                foreach (Color32 pixel in pixels)
                {
                    if (pixel.a != 0) nonzeroAlpha++;
                    hash = (hash ^ pixel.r) * 1099511628211UL;
                    hash = (hash ^ pixel.g) * 1099511628211UL;
                    hash = (hash ^ pixel.b) * 1099511628211UL;
                    hash = (hash ^ pixel.a) * 1099511628211UL;
                }
                return hash;
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(readback);
            }
        }

        private static void TestMeshRenderShadedOutput()
        {
            PreloadPackageShaders();
            RenderGraph graph = Noisemaker.Hlsl.Compiler.DslCompiler.Compile(
                "search render\n\nmeshLoader()\n.meshRender()\n.write(o0)\n\nrender(o0)",
                LoadEffectRegistry());
            var pipeline = new NMPipeline(graph);
            try
            {
                pipeline.Init(64, 64);
                string sphere = SphereObj(16, 8);
                int verts = pipeline.LoadMeshObj("mesh0", sphere);
                Check(verts > 0, "sphere upload rejected: " + verts);
                pipeline.Render(0.25f);

                RenderTexture output = pipeline.GetOutput();
                Check(output != null, "mesh program produced no output texture");
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = output;
                var tex = new Texture2D(64, 64, TextureFormat.RGBAFloat, false);
                tex.ReadPixels(new Rect(0, 0, 64, 64), 0, 0);
                tex.Apply();
                var px = tex.GetPixelData<UnityEngine.Color>(0);
                // GetPixelData returns a native view over the texture; copy out
                // BEFORE destroying it or every later read throws
                // ObjectDisposedException.
                var pixels = new UnityEngine.Color[64 * 64];
                for (int i = 0; i < 64 * 64; i++) pixels[i] = px[i];
                RenderTexture.active = prev;
                UnityEngine.Object.DestroyImmediate(tex);

                float bg = pixels[2 * 64 + 2].r; // corner = background
                var geometry = new System.Collections.Generic.List<float>();
                for (int i = 0; i < 64 * 64; i++)
                    if (Math.Abs(pixels[i].r - bg) > 0.05f)
                        geometry.Add(pixels[i].r);
                Check(geometry.Count > 400,
                    "mesh program rendered too little geometry: " + geometry.Count + " px");

                // Discriminator: the geometry-center normal is (0,0,+1) on the NEAR
                // hemisphere — color = ambient 0.08 + diffuse 0.41*0.7*0.8 + spec
                // ≈ 0.318 linear → 0.598 after the FS gamma. On the FAR hemisphere
                // (the winding regression) the center normal is (0,0,-1): diffuse
                // and spec clamp to zero, rim = 0.15 → 0.23 linear → 0.514 (the
                // measured flat 131/255). Assert the near-hemisphere value.
                float center = 0f;
                for (int y = 28; y < 36; y++)
                    for (int x = 28; x < 36; x++)
                        center += pixels[y * 64 + x].r;
                center /= 64f;
                Check(center >= 0.56f,
                    $"mesh output center is {center:F3} — the far hemisphere is being " +
                    "shaded (winding regression; near-hemisphere center measures ≈0.598, " +
                    "far-hemisphere flat field measures ≈0.514)");
            }
            finally
            {
                pipeline.Dispose();
            }
        }

        // Unit UV sphere as OBJ text (v and vn share indices; quads fan into two
        // triangles). Smooth shading needs a curved mesh: the flat-face tetrahedron
        // would defeat the dominant-value metric this test relies on.
        private static string SphereObj(int segU, int segV)
        {
            var sb = new System.Text.StringBuilder();
            for (int iv = 0; iv <= segV; iv++)
            {
                double phi = Math.PI * iv / segV;
                for (int iu = 0; iu < segU; iu++)
                {
                    double theta = 2.0 * Math.PI * iu / segU;
                    double x = Math.Sin(phi) * Math.Cos(theta);
                    double y = Math.Cos(phi);
                    double z = Math.Sin(phi) * Math.Sin(theta);
                    sb.AppendLine($"v {x:F6} {y:F6} {z:F6}");
                    sb.AppendLine($"vn {x:F6} {y:F6} {z:F6}");
                }
            }
            for (int iv = 0; iv < segV; iv++)
            {
                for (int iu = 0; iu < segU; iu++)
                {
                    int iu2 = (iu + 1) % segU;
                    int a = iv * segU + iu + 1;
                    int b = iv * segU + iu2 + 1;
                    int c = (iv + 1) * segU + iu2 + 1;
                    int d = (iv + 1) * segU + iu + 1;
                    // Authored CW-outward to match share/meshes/sphere.obj (the
                    // loader reverses every face to CCW; the test asserts the
                    // NEAR hemisphere renders, so the convention must match the
                    // reference-authored meshes).
                    sb.AppendLine($"f {a}//{a} {c}//{c} {b}//{b}");
                    sb.AppendLine($"f {a}//{a} {d}//{d} {c}//{c}");
                }
            }
            return sb.ToString();
        }

        // Read the w component of texel (0,0) of a float mesh-data RT.
        private static float ReadMeshTexelW(RenderTexture rt)
        {
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(1, 1, TextureFormat.RGBAFloat, false);
            tex.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
            tex.Apply();
            float w = tex.GetPixel(0, 0).a;
            RenderTexture.active = prev;
            UnityEngine.Object.DestroyImmediate(tex);
            return w;
        }

        // NMParityRunner.LoadRegistryFromPackage is private; reach it by reflection
        // so the registry path logic lives in exactly one place.
        private static Noisemaker.Hlsl.Compiler.EffectRegistry LoadEffectRegistry()
        {
            var method = typeof(NMParityRunner).GetMethod("LoadRegistryFromPackage",
                BindingFlags.NonPublic | BindingFlags.Static);
            Check(method != null, "NMParityRunner.LoadRegistryFromPackage is not reachable");
            return (Noisemaker.Hlsl.Compiler.EffectRegistry)method.Invoke(null, null);
        }

        private static void TestPipelineSinkIntegration()
        {
            PreloadPackageShaders();
            RenderGraph graph = CreateSolidGraph();
            var pipeline = new NMPipeline(graph);
            var sink = new RecordingSink();
            pipeline.AddSink(sink);
            try
            {
                pipeline.Init(2, 2);
                Check(sink.Descriptor.Width == 2 && sink.Descriptor.Height == 2,
                    "pipeline did not configure sink extent");
                Check(sink.Descriptor.AlphaMode == NMOutputAlphaMode.Premultiplied,
                    "pipeline sink alpha mode differs from reference");
                pipeline.Render(0.25f, 4321.5);
                Check(sink.Submissions == 1, "pipeline did not submit its rendered frame");
                Check(sink.LastTimestamp == 4321.5,
                    "pipeline did not preserve an explicit presentation timestamp");
                Check(ReferenceEquals(sink.LastTexture, pipeline.GetOutput()),
                    "pipeline did not submit its selected pre-swap output texture");

                Check(!pipeline.ShouldDeferRender(), "pipeline should not defer render without deferring sink");
                sink.Defer = true;
                Check(pipeline.ShouldDeferRender(), "pipeline did not forward shouldDeferRender");
                sink.Defer = false;
                Check(!pipeline.ShouldDeferRender(), "pipeline deferred render after sink deferral reset");
            }
            finally
            {
                pipeline.Dispose();
            }
            Check(sink.Closes == 1, "pipeline did not close its sink");
        }

        // Mirrors noisemaker db2173e3: the pipeline gives its sink manager a
        // reporter that passes each isolated failure to the optional OnError of
        // the sink that threw it. Sinks without OnError, and sinks that do not
        // throw, see the same calls, order and counters as before. A throwing
        // reporter stays isolated from rendering and from the other sinks.
        private static void TestPipelineSinkErrorReporting()
        {
            PreloadPackageShaders();
            RenderGraph graph = CreateSolidGraph();
            var pipeline = new NMPipeline(graph);
            string failedStats = null;
            string silentStats = null;
            string reporterStats = null;
            string healthyStats = null;

            var configureError = new InvalidOperationException("configure failed");
            var deferError = new InvalidOperationException("defer probe failed");
            var submitError = new InvalidOperationException("submit failed");
            var failed = new RecordingSink
            {
                ThrowOnConfigure = configureError,
                ThrowOnDeferError = deferError,
                ThrowOnSubmit = submitError
            };
            var silent = new SilentFailingSink();
            var throwingReporter = new RecordingSink
            {
                ThrowOnConfigure = new InvalidOperationException("configure failed again"),
                ThrowOnReport = true
            };
            var healthy = new RecordingSink();
            pipeline.AddSink(failed);
            pipeline.AddSink(silent);
            pipeline.AddSink(throwingReporter);
            pipeline.AddSink(healthy);

            try
            {
                pipeline.Init(2, 2);
                failed.Failing = true;
                silent.Failing = true;
                throwingReporter.Failing = true;
                pipeline.Resize(640, 480);
                Check(!pipeline.ShouldDeferRender(),
                    "a throwing deferRender must not defer the frame");
                pipeline.Render(0f, 7.0);

                // NMSinkManager clears its stats on Close, so capture them while
                // the pipeline is still open.
                FieldInfo sinkManagerField = typeof(NMPipeline).GetField("_sinkManager",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Check(sinkManagerField != null, "pipeline sink manager field was not found");
                var stats = ((NMSinkManager)sinkManagerField.GetValue(pipeline)).Stats;
                failedStats = Describe(stats[failed]);
                silentStats = Describe(stats[silent]);
                reporterStats = Describe(stats[throwingReporter]);
                healthyStats = Describe(stats[healthy]);
            }
            finally
            {
                failed.Failing = false;
                silent.Failing = false;
                throwingReporter.Failing = false;
                pipeline.Dispose();
            }

            Check(failed.ReportedErrors.Count == 3
                && ReferenceEquals(failed.ReportedErrors[0], configureError)
                && ReferenceEquals(failed.ReportedErrors[1], deferError)
                && ReferenceEquals(failed.ReportedErrors[2], submitError),
                $"each error must reach only the sink that threw it, got " +
                $"[{string.Join(", ", failed.ReportedErrors.ConvertAll(e => e.Message))}]");
            Check(healthy.ReportedErrors.Count == 0,
                "a sink that does not fail must receive no report");
            Check(throwingReporter.ReporterCalls == 1,
                $"the throwing reporter must receive its configure error once, " +
                $"got {throwingReporter.ReporterCalls}");
            Check(healthy.Descriptor.Width == 640 && healthy.Descriptor.Height == 480,
                $"a sink that does not fail must see the resized descriptor, got " +
                $"{healthy.Descriptor.Width}x{healthy.Descriptor.Height}");
            Check(healthy.Submissions == 1 && healthy.LastTimestamp == 7.0,
                $"a sink that does not fail must see the same submits, got " +
                $"{healthy.Submissions} at {healthy.LastTimestamp}");
            Check(pipeline.Width == 640 && pipeline.Height == 480,
                "resize did not complete after reported sink errors");

            Check(failedStats == "accepted=0 dropped=0 failed=3",
                $"failing sink counters are wrong: {failedStats}");
            Check(silentStats == "accepted=0 dropped=0 failed=2",
                $"silent sink counters are wrong: {silentStats}");
            Check(reporterStats == "accepted=1 dropped=0 failed=1",
                $"throwing-reporter sink counters are wrong: {reporterStats}");
            Check(healthyStats == "accepted=1 dropped=0 failed=0",
                $"healthy sink counters are wrong: {healthyStats}");
        }

        private static string Describe(NMSinkStats stats)
        {
            return $"accepted={stats.Accepted} dropped={stats.Dropped} failed={stats.Failed}";
        }

        private static RenderGraph CreateSolidGraph()
        {
            var graph = new RenderGraph { Id = "output-test", RenderSurface = "o0" };
            var solid = new Pass
            {
                Id = "solid",
                PassType = PassType.Effect,
                Namespace = "synth",
                Func = "solid",
                ProgName = "solid"
            };
            solid.Outputs.Add("color", "solid_out");
            solid.Uniforms.Add("color", UniformValue.Of(new double[] { 0.2, 0.4, 0.6 }));
            solid.Uniforms.Add("alpha", UniformValue.Of(1.0));
            graph.Passes.Add(solid);

            var blit = new Pass
            {
                Id = "write",
                PassType = PassType.Blit,
                Func = "blit",
                ProgName = "blit"
            };
            blit.Inputs.Add("src", "solid_out");
            blit.Outputs.Add("color", "global_o0");
            graph.Passes.Add(blit);
            graph.Textures.Add("solid_out", new TextureSpec
            {
                Width = Dim.FromScreen(),
                Height = Dim.FromScreen(),
                Format = "rgba16f"
            });
            graph.Allocations.Add("solid_out", "phys_0");
            return graph;
        }

        private static void StartGpuExportTest()
        {
            Shader shader = FindShader(NMUnityFrameExportAdapter.ResolveShaderName);
            Check(shader != null, "frame-export resolve shader was not imported");

            _gpuSourceTexture = new Texture2D(2, 2, TextureFormat.RGBAFloat, false, true)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            _gpuSourceTexture.SetPixels(new[]
            {
                new Color(1f, 0.5f, 0.25f, 0.5f), new Color(0f, 1f, 0f, 1f),
                new Color(0.25f, 0.5f, 0.75f, 0.25f), new Color(2f, -1f, 0.5f, 1f)
            });
            _gpuSourceTexture.Apply(false);

            _gpuSource = new RenderTexture(2, 2, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false
            };
            _gpuSource.Create();
            Graphics.Blit(_gpuSourceTexture, _gpuSource);

            GpuQueues.Clear();
            _gpuCompleted = false;
            _gpuReuseEnqueued = false;
            _gpuCallbacks = 0;
            NMOutputAlphaMode[] modes =
            {
                NMOutputAlphaMode.Straight,
                NMOutputAlphaMode.Opaque,
                NMOutputAlphaMode.Premultiplied
            };
            for (int i = 0; i < modes.Length; i++)
            {
                var queue = new NMFrameExportQueue(new NMUnityFrameExportAdapter(shader), 2,
                    error => _gpuFailure = error);
                queue.Configure(new NMOutputDescriptor(2, 2, modes[i]));
                Check(queue.Enqueue(_gpuSource, 123.5 + i, VerifyGpuFrame, i),
                    "Unity GPU frame was not accepted for " + modes[i]);
                GpuQueues.Add(queue);
            }

            SetGpuSource(new Color(1f, 0f, 0f, 0.5f));
            Check(GpuQueues[2].Enqueue(_gpuSource, 126.5, VerifyGpuFrame, 3),
                "second in-flight Unity GPU frame was not accepted");
            _gpuDeadline = EditorApplication.timeSinceStartup + 15.0;
            EditorApplication.update += PollGpuExport;
        }

        private static void PollGpuExport()
        {
            try
            {
                for (int i = 0; i < GpuQueues.Count; i++) GpuQueues[i].Poll();
                if (_gpuFailure != null) throw _gpuFailure;
                if (_gpuCallbacks == 4 && !_gpuReuseEnqueued)
                {
                    _gpuReuseEnqueued = true;
                    SetGpuSource(new Color(0f, 0f, 1f, 0.25f));
                    Check(GpuQueues[2].Enqueue(_gpuSource, 127.5, VerifyGpuFrame, 4),
                        "reused Unity GPU slot did not accept a frame");
                }
                if (_gpuCompleted)
                {
                    CleanupGpuExport();
                    Debug.Log("[NMOutputRuntimeTests] PASS: " + _testsPassed +
                        " sync tests and the GPU export test in " +
                        _suiteClock.ElapsedMilliseconds + " ms");
                    EditorApplication.Exit(0);
                    return;
                }
                if (EditorApplication.timeSinceStartup > _gpuDeadline)
                    throw new TimeoutException("Unity GPU frame export did not complete asynchronously");
            }
            catch (Exception error)
            {
                CleanupGpuExport();
                FailAndExit(error);
            }
        }

        private static void VerifyGpuFrame(NMFrameExportFrame frame, double timestamp,
            object context)
        {
            Check(frame.Width == 2 && frame.Height == 2 && frame.RowStride == 8,
                "Unity GPU frame layout is wrong");
            int frameKind = (int)context;
            Check(timestamp == 123.5 + frameKind,
                "Unity GPU timestamp changed");
            byte[] expectedTopDown;
            if (frameKind == 0)
            {
                expectedTopDown = new byte[]
                {
                    64, 128, 191, 64, 255, 0, 128, 255,
                    255, 128, 64, 128, 0, 255, 0, 255
                };
            }
            else if (frameKind == 1)
            {
                expectedTopDown = new byte[]
                {
                    64, 128, 191, 255, 255, 0, 128, 255,
                    255, 128, 64, 255, 0, 255, 0, 255
                };
            }
            else if (frameKind == 2)
            {
                expectedTopDown = new byte[]
                {
                    16, 32, 48, 64, 255, 0, 128, 255,
                    128, 64, 32, 128, 0, 255, 0, 255
                };
            }
            else
            {
                byte r = frameKind == 3 ? (byte)128 : (byte)0;
                byte b = frameKind == 4 ? (byte)64 : (byte)0;
                byte a = frameKind == 3 ? (byte)128 : (byte)64;
                expectedTopDown = new byte[16];
                for (int i = 0; i < 4; i++)
                {
                    expectedTopDown[i * 4] = r;
                    expectedTopDown[i * 4 + 2] = b;
                    expectedTopDown[i * 4 + 3] = a;
                }
            }
            Check(frame.Data.Length == expectedTopDown.Length, "Unity GPU byte length is wrong");
            for (int i = 0; i < expectedTopDown.Length; i++)
                Check(frame.Data[i] == expectedTopDown[i],
                    "Unity GPU byte mismatch at " + i + ": got " + frame.Data[i] +
                    ", expected " + expectedTopDown[i]);
            _gpuCallbacks++;
            _gpuCompleted = _gpuCallbacks == 5;
        }

        private static void SetGpuSource(Color color)
        {
            _gpuSourceTexture.SetPixels(new[] { color, color, color, color });
            _gpuSourceTexture.Apply(false);
            Graphics.Blit(_gpuSourceTexture, _gpuSource);
        }

        private static void CleanupGpuExport()
        {
            EditorApplication.update -= PollGpuExport;
            for (int i = 0; i < GpuQueues.Count; i++) GpuQueues[i].Close();
            GpuQueues.Clear();
            if (_gpuSource != null)
            {
                _gpuSource.Release();
                UnityEngine.Object.DestroyImmediate(_gpuSource);
                _gpuSource = null;
            }
            if (_gpuSourceTexture != null)
            {
                UnityEngine.Object.DestroyImmediate(_gpuSourceTexture);
                _gpuSourceTexture = null;
            }
        }

        private static void PreloadPackageShaders()
        {
            var byName = new Dictionary<string, Shader>();
            foreach (string guid in AssetDatabase.FindAssets("t:Shader",
                new[] { "Packages/com.noisemaker.hlsl" }))
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(
                    AssetDatabase.GUIDToAssetPath(guid));
                if (shader != null) byName[shader.name] = shader;
            }
            NMShaderRegistry.ExternalResolver = name =>
            {
                Shader shader;
                return byName.TryGetValue(name, out shader) ? shader : null;
            };
        }

        private static Shader FindShader(string shaderName)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:Shader",
                new[] { "Packages/com.noisemaker.hlsl" }))
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(
                    AssetDatabase.GUIDToAssetPath(guid));
                if (shader != null && shader.name == shaderName) return shader;
            }
            return null;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Throws<T>(Action action, string message) where T : Exception
        {
            try
            {
                action();
            }
            catch (T)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }

        private static void FailAndExit(Exception error)
        {
            Debug.LogError("[NMOutputRuntimeTests] FAIL: " + error);
            EditorApplication.Exit(1);
        }
    }
}
#endif
