# Render Graph JSON Schema (the C# ↔ exporter contract)

This is the **normalized** graph format that both producers emit and the C# runtime
consumes. It is the reference `compileGraph` output (`reference/03`, `reference/04`)
with Maps serialized as objects and a few convenience fields added so the HLSL
loader never has to re-derive them from program-id string encodings.

```jsonc
{
  "id": "abc123",                  // hashSource(dsl)
  "source": "search synth\nnoise().write(o0)\nrender(o0)",
  "renderSurface": "o0",           // surface presented to screen / output RT (or null)

  "passes": [ /* Pass[] in execution order */ ],

  // allocations: virtual pooled texId -> physical slot id. globals are NOT here.
  "allocations": { "node_0_outputTex": "phys_0" },

  // textures: texId -> TextureSpec (pooled + effect-declared + global_ overrides)
  "textures": {
    "global_o0": { "width": "screen", "height": "screen", "format": "rgba16f" },
    "node_0_outputTex": { "width": "screen", "height": "screen", "format": "rgba16f" }
  },

  // programs: optional, raw reference program specs (glsl/wgsl/uniformLayout/defines).
  // The HLSL loader does NOT need shader source from here — it resolves a Unity
  // Shader by (namespace, func) and pass name. Kept for traceability / golden diff.
  "programs": { "node_0_noise": { "uniformLayout": { /*...*/ }, "defines": {} } },

  // camera: optional, emitted when the program declares a camera(...) statement.
  // Each field is a literal number / 3-number array or an Oscillator/Midi/Audio descriptor.
  "camera": {
    "source": "statement",
    "fields": { "pos": [0, 0, 5], "target": [0, 0, 0], "up": [0, 1, 0], "fov": 60, "height": 2, "near": 0.1, "far": 1000 },
    "bound": []
  }
}
```

## Pass (normalized)

```jsonc
{
  "id": "node_0_pass_0",
  "passType": "effect",            // "effect" | "blit"  (added; reference uses absence/type:"render")

  // --- shader resolution (added convenience fields) ---
  "namespace": "synth",            // = pass.effectNamespace
  "func": "noise",                 // = pass.effectFunc        -> Unity Shader "Noisemaker/synth/noise"
  "progName": "noise",             // bare program basename     -> Unity pass name within that shader
  "defines": { "NOISE_TYPE": 10, "LOOP_OFFSET": 300 },  // compile-time consts -> bound as int uniforms

  // --- pass wiring (from reference Pass) ---
  "inputs":  { "inputTex": "node_0_outputTex" },   // samplerName -> texId | "none"
  "outputs": { "color": "global_o0" },             // attachment  -> texId  (MRT: color,color1,...)
  "uniforms":     { "scaleX": 75, "seed": 1 },     // name -> literal value
  "uniformSpecs": { "scaleX": { "min": 1, "max": 100 } },

  // --- optional execution modifiers ---
  "drawMode": "points",            // scatter pass -> DrawProcedural(Points, count)
  "count": 4096,                   // or
  "countUniform": "stateSize",     // dynamic count from a uniform (count = value*value for points)
  "drawBuffers": 2,                // MRT attachment count
  "blend": true,                   // additive deposit -> Blend One One
  "repeat": "iterations",          // int or uniform-name: run pass N times/frame
  "clear": null,
  "viewport": { "width": { "param": "volumeSize_chain_0", "default": 64 }, "height": { "param": "volumeSize_chain_0", "power": 2, "default": 4096 } },

  // --- metadata ---
  "effectKey": "noise",
  "nodeId": "node_0",
  "stepIndex": 0,
  "inheritsVolumeSize": false,
  "scopedParams": null             // { origParam: scopedParam } when present
}
```

Blit passes use `"passType":"blit"`, `"func":"blit"`, `inputs:{src:...}`,
`outputs:{color:...}`, empty uniforms.

## TextureSpec & dimensions (`reference/04 §9`)

```jsonc
{ "width": <Dim>, "height": <Dim>, "depth"?: <Dim>, "is3D"?: bool, "format"?: "rgba16f",
  "filter"?: "nearest"|"linear", "mipmaps"?: bool, "persistent"?: bool }
```
`Dim` is one of: a number; `"screen"`/`"auto"`; a percent string `"6.25%"`; or an object
`{param, paramDefault?, multiply?, power?, default?}` | `{screenDivide, default?}` |
`{scale, clamp?}`. Resolve with the exact rounding rules in `reference/04 §9`
(`floor` for param/percent/scale, `round` for screenDivide, always `max(1, …)`).

Texture policies are carried as data — placement is
enforced upstream by `effect-validator.js`: `filter` is authorable on 3D specs
only (`textures3d`), `mipmaps`/`persistent` are 2D-only allocation policies.
Fields are copied only when authored, so unchanged graphs stay byte-stable.
The Unity executor keeps its engine-wide NEAREST sampling, single mip level,
and no content preservation (no shipped effect definition authors these yet).

Pass fields: `expand()` copies `name`, `type`, `clear`,
`viewport`, and `samplerTypes` verbatim onto every expanded pass. Of these,
`clear` and `viewport` are part of the normalized graph — `clear` is emitted
after `repeat` (before `conditions`) whenever authored (including an explicit
`null`), and `viewport` is emitted after `conditions` (before `effectKey`) in
canonical `x`/`y`/`width`/`height` order whenever any component is present,
with param/screenDivide dims scoped through `scopedParams`; `name`/`type`/
`samplerTypes` stay runtime-model-only. The viewport grammar accepts `x`/`y`
offsets (default 0) and `w`/`h` (read as `spec.w ?? spec.width`,
`spec.h ?? spec.height`) with the same `Dim` forms as texture sizes; the
runtime resolves the box per draw from the pass uniforms (the analog of the
reference's per-frame `viewportResolved` cache) and a fully numeric box passes
through unchanged. `name`/`type` remain
queryable labels with no backend consumer (shader-kind dispatch stays
source-derived); `clear` drives the render-target clear (the Unity analog of
the reference WebGPU loadOp); `samplerTypes` selects per-binding samplers in
the reference WebGPU backend only — retained as data, no Unity consumer. Note
that at `8eeb7b5a` the upstream effect validator's PASS_KEYS whitelist does not
admit `clear`/`samplerTypes` on definition passes (upstream consumes `clear`
truthily only — webgpu.js `loadOp: pass.clear ? 'clear' : 'load'` — and the
fields reach the expanded pass only through hand-authored graph passes); the
normalized writer therefore emits whatever JSON literal was authored verbatim
instead of restricting the grammar, matching NMRenderBackend's
bool/number/array clear handling. The normalized `repeat`/`conditions`/`clear`
key order matches the port-local oracle (`export-graph.mjs` `normalizePass`,
untouched by `fa83eeab`); the pre-candidate live writer emitted `conditions`
before `repeat` — a latent oracle mismatch no corpus pass exercised.

## texId conventions

- `global_<name>` — double-buffered global surface (`o0..o7`, `geo*`, `vol*`, dynamic).
  Excluded from pooling/liveness. Maps to a `SurfaceManager` RT pair.
- `phys_N` — a pooled physical slot (from the liveness allocator).
- everything else — a virtual pooled texId mapped via `allocations` to a `phys_N`.

## Formats

`rgba16f`/`rgba16float` → `RenderTextureFormat.ARGBHalf` (linear). `rgba32f` →
`ARGBFloat`. `rgba8`/`rgba8unorm` → `ARGB32` (linear). **Never sRGB.** All RTs created
with `RenderTextureReadWrite.Linear`.

## Producers

- **Golden:** `tools/export-graph.mjs` runs the unchanged reference `compileGraph`,
  then normalizes (Maps→objects, adds `passType/namespace/func/progName/defines`).
- **Live:** the C# `Expander` emits this shape directly.

Both must produce byte-identical normalized JSON for the same DSL (modulo `compiledAt`),
which is the live-path parity test.
