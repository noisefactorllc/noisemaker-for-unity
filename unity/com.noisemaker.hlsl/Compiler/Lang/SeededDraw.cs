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

namespace Noisemaker.Hlsl.Compiler
{
    public static class SeededDraw
    {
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
