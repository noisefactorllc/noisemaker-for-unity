// SeededDraw.cs — the seeded draws the program seed derives (reference/02 §6,
// shaders/src/lang/draws.js). A draw is a function of a uint32 seed and a string
// key; every hash is computed in uint32 so every implementation reproduces the
// same values.
//
// PARITY-CRITICAL:
//  - mix32 is the splitmix32-style finalizer in uint32 arithmetic.
//  - fnv1a32 hashes the UTF-8 bytes of the key.
//  - drawU32(seed, key) = mix32(mix32(seed) ^ fnv1a32(key)).
//  - randIntFrom(u, min, max) = ceil(min) + (u % (floor(max) - ceil(min) + 1)),
//    with swapped bounds put in order, evaluated in double like the reference.
//
// Pure C#, no UnityEngine.

using System;
using System.Collections.Generic;

namespace Noisemaker.Hlsl.Compiler
{
    public static class SeededDraw
    {
        private readonly struct RenameEntry
        {
            public readonly string From;
            public readonly string To;
            public RenameEntry(string from, string to) { From = from; To = to; }
        }

        private readonly struct ParamRenameEntry
        {
            public readonly string Op;
            public readonly string From;
            public readonly string To;
            public ParamRenameEntry(string op, string from, string to) { Op = op; From = from; To = to; }
        }

        // Recorded renameEffect and mergeEffect entries from pinned reference
        // shaders/src/lang/migration-entries.js. Where two entries lead to one
        // op (merged effects), Only() returns null so the op stays its own first name.
        private static readonly RenameEntry[] EffectRenames =
        {
            new RenameEntry("classicNoisedeck.cellRefract", "filter.cellRefract"),
            new RenameEntry("classicNoisedeck.coalesce", "mixer.coalesce"),
            new RenameEntry("classicNoisedeck.composite", "mixer.composite"),
            new RenameEntry("classicNoisedeck.kaleido", "filter.kaleido"),
            new RenameEntry("classicNoisedeck.refract", "filter.refract"),
            new RenameEntry("classicNoisedeck.noise", "synth.noise"),
            new RenameEntry("synth.noise", "synth.noise"),
            new RenameEntry("classicNoisedeck.shapes", "synth.shape"),
            new RenameEntry("synth.shape", "synth.shape"),
            new RenameEntry("classicNoisedeck.cellNoise", "synth.cell"),
            new RenameEntry("synth.cell", "synth.cell")
        };

        // Recorded renameParam entries from pinned reference
        // shaders/src/lang/migration-entries.js.
        private static readonly ParamRenameEntry[] ParamRenames =
        {
            new ParamRenameEntry("filter.lighting", "heightMap", "heightTex"),
            new ParamRenameEntry("filter.parallax", "heightMap", "heightTex"),
            new ParamRenameEntry("mixer.alphaMask", "tex", "blendTex"),
            new ParamRenameEntry("mixer.applyMode", "tex", "blendTex"),
            new ParamRenameEntry("mixer.blendMode", "tex", "blendTex"),
            new ParamRenameEntry("mixer.cellSplit", "tex", "blendTex"),
            new ParamRenameEntry("mixer.centerMask", "tex", "blendTex"),
            new ParamRenameEntry("mixer.coalesce", "tex", "blendTex"),
            new ParamRenameEntry("mixer.composite", "tex", "blendTex"),
            new ParamRenameEntry("mixer.distortion", "tex", "displacementTex"),
            new ParamRenameEntry("mixer.focusBlur", "tex", "depthTex"),
            new ParamRenameEntry("mixer.mashup", "source", "baseTex"),
            new ParamRenameEntry("mixer.mashup", "layer0_tex", "layer0Tex"),
            new ParamRenameEntry("mixer.mashup", "layer1_tex", "layer1Tex"),
            new ParamRenameEntry("mixer.mashup", "layer2_tex", "layer2Tex"),
            new ParamRenameEntry("mixer.mashup", "layer3_tex", "layer3Tex"),
            new ParamRenameEntry("mixer.mashup", "layer4_tex", "layer4Tex"),
            new ParamRenameEntry("mixer.mashup", "layer5_tex", "layer5Tex"),
            new ParamRenameEntry("mixer.mashup", "layer6_tex", "layer6Tex"),
            new ParamRenameEntry("mixer.mashup", "layer7_tex", "layer7Tex"),
            new ParamRenameEntry("mixer.patternMix", "tex", "blendTex"),
            new ParamRenameEntry("mixer.shadow", "tex", "blendTex"),
            new ParamRenameEntry("mixer.shapeMask", "tex", "blendTex"),
            new ParamRenameEntry("mixer.split", "tex", "blendTex"),
            new ParamRenameEntry("mixer.thresholdMix", "tex", "blendTex"),
            new ParamRenameEntry("mixer.uvRemap", "tex", "uvTex"),
            new ParamRenameEntry("render.pointsBillboardRender", "tex", "spriteTex"),
            new ParamRenameEntry("synth.cellularAutomata", "tex", "seedTex"),
            new ParamRenameEntry("synth.mnca", "tex", "seedTex"),
            new ParamRenameEntry("synth.navierStokes", "tex", "forceTex"),
            new ParamRenameEntry("synth.reactionDiffusion", "tex", "seedTex"),
            new ParamRenameEntry("synth.remap", "zone0_tex", "zone0Tex"),
            new ParamRenameEntry("synth.remap", "zone1_tex", "zone1Tex"),
            new ParamRenameEntry("synth.remap", "zone2_tex", "zone2Tex"),
            new ParamRenameEntry("synth.remap", "zone3_tex", "zone3Tex"),
            new ParamRenameEntry("synth.remap", "zone4_tex", "zone4Tex"),
            new ParamRenameEntry("synth.remap", "zone5_tex", "zone5Tex"),
            new ParamRenameEntry("synth.remap", "zone6_tex", "zone6Tex"),
            new ParamRenameEntry("synth.remap", "zone7_tex", "zone7Tex"),
            new ParamRenameEntry("synth.subdivide", "tex", "colorTex"),
            new ParamRenameEntry("synth3d.cellularAutomata3d", "source", "seedVol"),
            new ParamRenameEntry("synth3d.cellularAutomata3d", "geoSource", "seedGeo"),
            new ParamRenameEntry("synth3d.heightmap3d", "tex", "colorTex"),
            new ParamRenameEntry("synth3d.reactionDiffusion3d", "source", "seedVol"),
            new ParamRenameEntry("synth3d.reactionDiffusion3d", "geoSource", "seedGeo"),
            new ParamRenameEntry("classicNoisedeck.noise", "xScale", "scaleX"),
            new ParamRenameEntry("classicNoisedeck.noise", "yScale", "scaleY"),
            new ParamRenameEntry("classicNoisedeck.cellNoise", "smooth", "cellSmooth")
        };

        private static List<string> OpChain(string op)
        {
            var chain = new List<string> { op };
            while (true)
            {
                string current = chain[chain.Count - 1];
                string match = null;
                int count = 0;
                for (int i = 0; i < EffectRenames.Length; i++)
                {
                    if (EffectRenames[i].To == current)
                    {
                        match = EffectRenames[i].From;
                        count++;
                        if (count > 1) break;
                    }
                }
                if (count != 1 || chain.Contains(match)) return chain;
                chain.Add(match);
            }
        }

        // First name of an op through rename/merge migration entries (migration-entries.js drawKeyEffectName).
        public static string DrawKeyEffectName(string op)
        {
            if (string.IsNullOrEmpty(op)) return op;
            List<string> chain = OpChain(op);
            return chain[chain.Count - 1];
        }

        // First name of a parameter through renameParam entries on its op chain (migration-entries.js drawKeyParamName).
        public static string DrawKeyParamName(string op, string param)
        {
            if (string.IsNullOrEmpty(op) || string.IsNullOrEmpty(param)) return param;
            var ops = new HashSet<string>(OpChain(op));
            string name = param;
            var seen = new HashSet<string> { name };
            while (true)
            {
                string match = null;
                int count = 0;
                for (int i = 0; i < ParamRenames.Length; i++)
                {
                    if (ops.Contains(ParamRenames[i].Op) && ParamRenames[i].To == name)
                    {
                        match = ParamRenames[i].From;
                        count++;
                        if (count > 1) break;
                    }
                }
                if (count != 1 || !seen.Add(match)) return name;
                name = match;
            }
        }

        public static uint Mix32(uint x)
        {
            unchecked
            {
                uint z = x + 0x9E3779B9u;
                z = (z ^ (z >> 16)) * 0x21F0AAADu;
                z = (z ^ (z >> 15)) * 0x735A2D97u;
                return z ^ (z >> 15);
            }
        }

        public static uint Fnv1a32(string text)
        {
            unchecked
            {
                uint h = 0x811C9DC5u;
                foreach (byte b in System.Text.Encoding.UTF8.GetBytes(text))
                {
                    h ^= b;
                    h *= 0x01000193u;
                }
                return h;
            }
        }

        public static uint DrawU32(uint seed, string key)
        {
            unchecked
            {
                return Mix32(Mix32(seed) ^ Fnv1a32(key));
            }
        }

        // randIntFrom(u, min, max): the reference passes Math.ceil(min) and
        // Math.floor(max); swapped bounds are put in order.
        public static double RandIntFrom(uint u, double min, double max)
        {
            double lo = Math.Ceiling(min);
            double hi = Math.Floor(max);
            if (hi < lo) { double swap = lo; lo = hi; hi = swap; }
            double range = hi - lo + 1.0;
            return lo + ((double)u % range);
        }
    }
}
