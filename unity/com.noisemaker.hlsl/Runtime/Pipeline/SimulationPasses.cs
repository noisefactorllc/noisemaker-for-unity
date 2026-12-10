using System;
using System.Collections.Generic;
using Noisemaker.Hlsl.Compiler;
using Noisemaker.Hlsl.Compiler.Graph;

namespace Noisemaker.Hlsl
{
    // Ports analyzeSimulation() from pipeline.js. A step holds feedback and the
    // passes whose texture dependencies require them to execute with the feedback.
    internal sealed class SimulationPasses
    {
        internal readonly bool[] Step;
        internal readonly HashSet<string> HeldTextures = new HashSet<string>();
        internal readonly HashSet<string> TrackedTextures;
        internal readonly HashSet<string> StepSurfaces = new HashSet<string>();
        internal readonly HashSet<string> DrawSurfaces = new HashSet<string>();

        private SimulationPasses(bool[] step, HashSet<string> state)
        {
            Step = step;
            TrackedTextures = state;
        }

        internal static SimulationPasses Analyze(RenderGraph graph, int width, int height,
            Func<string, double?> uniforms, HashSet<string> nonnumericUniforms)
        {
            if (graph.IsLegacy1x) return null;
            int count = graph.Passes.Count;
            var reads = new HashSet<string>[count];
            var writes = new HashSet<string>[count];
            var allWrites = new HashSet<string>();
            var definitelyWritten = new HashSet<string>();
            var readBeforeWrite = new Dictionary<string, List<int>>();

            for (int i = 0; i < count; i++)
            {
                Pass pass = graph.Passes[i];
                var inputs = TextureIds(pass.Inputs);
                var outputs = TextureIds(pass.Outputs ?? pass.StorageTextures);
                bool partial = !string.IsNullOrEmpty(pass.DrawMode) || pass.Blend ||
                    (TexturePoolability.HasViewport(pass) && !GraphLoader.IsTruthy(pass.Clear) &&
                        !CoversOutputs(pass, outputs, graph, width, height, uniforms, nonnumericUniforms));
                if (partial) inputs.UnionWith(outputs);
                reads[i] = inputs;
                writes[i] = outputs;

                foreach (string id in inputs)
                {
                    if (definitelyWritten.Contains(id)) continue;
                    if (!readBeforeWrite.TryGetValue(id, out List<int> readers))
                        readBeforeWrite.Add(id, readers = new List<int>());
                    readers.Add(i);
                }
                allWrites.UnionWith(outputs);
                if (pass.Conditions == null && !partial) definitelyWritten.UnionWith(outputs);
            }

            var state = new HashSet<string>(readBeforeWrite.Keys);
            state.IntersectWith(allWrites);
            if (state.Count == 0) return null;
            var step = new bool[count];
            for (int i = 0; i < count; i++) step[i] = writes[i].Overlaps(state);
            foreach (string id in state)
                foreach (int reader in readBeforeWrite[id])
                    step[reader] = true;

            bool changed;
            do
            {
                changed = false;
                for (int member = count - 1; member >= 0; member--)
                {
                    if (!step[member]) continue;
                    int group = graph.Passes[member].LoopGroupId;
                    for (int i = 0; i < member; i++)
                    {
                        if (step[i]) continue;
                        if (writes[i].Overlaps(reads[member]) || writes[i].Overlaps(writes[member]) ||
                            reads[i].Overlaps(writes[member]))
                        {
                            step[i] = true;
                            changed = true;
                        }
                    }
                    // Unity represents an iterated subchain as a bracket of passes.
                    // Keep that bracket intact when any member executes on a step.
                    if (group == 0) continue;
                    for (int i = member; i >= 0 && graph.Passes[i].LoopGroupId == group; i--)
                    {
                        if (step[i]) continue;
                        step[i] = true;
                        changed = true;
                    }
                    for (int i = member + 1; i < count && graph.Passes[i].LoopGroupId == group; i++)
                    {
                        if (step[i]) continue;
                        step[i] = true;
                        changed = true;
                    }
                }
            } while (changed);

            var plan = new SimulationPasses(step, new HashSet<string>(state));
            for (int i = 0; i < count; i++)
            {
                if (step[i])
                {
                    foreach (string input in reads[i])
                        if (graph.Textures.TryGetValue(input, out TextureSpec spec) && spec?.Mipmaps == true)
                            throw new InvalidOperationException(
                                "Simulation step " + graph.Passes[i].Id + " samples mipmapped texture " + input);
                    plan.TrackedTextures.UnionWith(writes[i]);
                }
                foreach (string output in writes[i])
                {
                    string surface = SurfaceManager.ParseGlobalName(output);
                    if (surface == null)
                    {
                        if (step[i]) plan.HeldTextures.Add(output);
                    }
                    else if (!state.Contains(output))
                    {
                        (step[i] ? plan.StepSurfaces : plan.DrawSurfaces).Add(surface);
                    }
                }
            }
            plan.DrawSurfaces.ExceptWith(plan.StepSurfaces);
            return plan;
        }

        private static HashSet<string> TextureIds(OrderedMap<string, string> textures)
        {
            var ids = new HashSet<string>();
            if (textures == null) return ids;
            foreach (string id in textures.Values)
                if (!string.IsNullOrEmpty(id) && !SurfaceManager.IsMeshData(SurfaceManager.ParseGlobalName(id)))
                    ids.Add(id);
            return ids;
        }

        private static bool CoversOutputs(Pass pass, HashSet<string> outputs, RenderGraph graph,
            int width, int height, Func<string, double?> uniforms, HashSet<string> nonnumericUniforms)
        {
            if (!IsZero(pass.ViewportX) || !IsZero(pass.ViewportY) ||
                pass.ViewportWidth == null || pass.ViewportHeight == null || outputs.Count == 0)
                return false;

            double? ScopedUniform(string name)
            {
                if (pass.Uniforms.TryGetValue(name, out UniformValue value))
                {
                    if (value.Kind == UniformValueKind.Number) return value.Number;
                    if (value.Kind == UniformValueKind.Bool) return value.Bool ? 1 : 0;
                }
                return uniforms(name);
            }

            int viewWidth = TextureStore.ResolveDimension(pass.ViewportWidth, width,
                ScopedUniform, nonnumericUniforms);
            int viewHeight = TextureStore.ResolveDimension(pass.ViewportHeight, height,
                ScopedUniform, nonnumericUniforms);
            foreach (string id in outputs)
            {
                if (!graph.Textures.TryGetValue(id, out TextureSpec spec) || spec == null ||
                    TextureStore.ResolveDimension(spec.Width, width, uniforms, nonnumericUniforms) != viewWidth ||
                    TextureStore.ResolveDimension(spec.Height, height, uniforms, nonnumericUniforms) != viewHeight)
                    return false;
            }
            return true;
        }

        private static bool IsZero(Dim value)
        {
            return value == null || (value.Kind == DimKind.Number && value.Number == 0);
        }
    }
}
