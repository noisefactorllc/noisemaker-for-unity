#!/usr/bin/env node
// batch-golden.mjs — render MANY golden frames in ONE browser session.
//
// Like export-and-render.mjs but loops over a manifest, reusing a single
// BrowserSession (avoids a ~10s Chromium launch per program). For each program it
// exports the normalized graph.json (via tools/export-graph.mjs) and renders the
// reference GPU output to <name>.golden.png at a fixed size/time.
//
// Usage:
//   node batch-golden.mjs <manifest> <outDir> [--size 256] [--time 0.25] [--backend webgl2]
//     [--tile-x 0 --tile-y 0 --full-width W --full-height H --render-scale 1]
// manifest: each non-empty line is "<name>\t<dslPath>" (\t or whitespace).
//
// See parity/export-and-render.mjs for the per-program driving rationale.

import { existsSync, readFileSync, writeFileSync, mkdirSync } from 'node:fs'
import { execFileSync } from 'node:child_process'
import { dirname, resolve, join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { deflateSync } from 'node:zlib'
import { openBrowserSession } from './viewer-port.mjs'

const __dirname = dirname(fileURLToPath(import.meta.url))
// Reference (golden) engine lives in the sibling `noisemaker` repo. Override
// with NM_REFERENCE_ROOT if it's elsewhere. (This repo was split out of
// noisemaker/noisemaker-for-unity/, where the default was just `../..`.)
const REFERENCE_ROOT = process.env.NM_REFERENCE_ROOT
  ? resolve(process.env.NM_REFERENCE_ROOT) : resolve(__dirname, '..', '..', 'noisemaker')
const HARNESS = join(REFERENCE_ROOT, 'vendor', 'shade-mcp', 'harness', 'index.js')
const EXPORT_GRAPH = join(__dirname, '..', 'tools', 'export-graph.mjs')
const STATUS_TIMEOUT = 300000

function crc32 (buf) { let c = 0xffffffff; for (let i = 0; i < buf.length; i++) { c ^= buf[i]; for (let k = 0; k < 8; k++) c = (c & 1) ? (0xedb88320 ^ (c >>> 1)) : (c >>> 1) } return (c ^ 0xffffffff) >>> 0 }
function pngChunk (type, data) { const len = Buffer.alloc(4); len.writeUInt32BE(data.length, 0); const body = Buffer.concat([Buffer.from(type, 'ascii'), data]); const crc = Buffer.alloc(4); crc.writeUInt32BE(crc32(body), 0); return Buffer.concat([len, body, crc]) }
function encodePng (w, h, rgba) { const sig = Buffer.from([0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a]); const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(w,0); ihdr.writeUInt32BE(h,4); ihdr[8]=8; ihdr[9]=6; const raw = Buffer.alloc(h*(1+w*4)); for (let y=0;y<h;y++){ const di=y*(1+w*4); raw[di]=0; rgba.copy(raw, di+1, y*w*4, (y+1)*w*4) } return Buffer.concat([sig, pngChunk('IHDR', ihdr), pngChunk('IDAT', deflateSync(raw)), pngChunk('IEND', Buffer.alloc(0))]) }

function parseArgs (argv) {
  const o = { size: 256, time: 0.25, backend: 'webgl2', frames: 8, timestep: 0, tileX: 0, tileY: 0, fullWidth: 0, fullHeight: 0, renderScale: 1 }; const pos = []
  for (let i = 0; i < argv.length; i++) { const a = argv[i]
    if (a === '--size') o.size = parseInt(argv[++i], 10)
    else if (a === '--time') o.time = parseFloat(argv[++i])
    else if (a === '--backend') o.backend = argv[++i]
    else if (a === '--frames') o.frames = parseInt(argv[++i], 10)
    else if (a === '--timestep') o.timestep = parseFloat(argv[++i])
    else if (a === '--tile-x') o.tileX = parseFloat(argv[++i])
    else if (a === '--tile-y') o.tileY = parseFloat(argv[++i])
    else if (a === '--full-width') o.fullWidth = parseInt(argv[++i], 10)
    else if (a === '--full-height') o.fullHeight = parseInt(argv[++i], 10)
    else if (a === '--render-scale') o.renderScale = parseFloat(argv[++i])
    else if (a === '--veltex') o.veltex = argv[++i]   // read this surface's raw float32 (velocity .rg) instead of comparing the display
    else if (a === '--mesh') o.meshPath = argv[++i]   // OBJ text loaded into mesh0 before rendering (mesh fixtures)
    else if (a === '--veldump') o.veldump = argv[++i] // path to write the raw float32 rgba
    else pos.push(a) }
  o.manifest = pos[0]; o.outDir = pos[1]; return o
}

// Drive the demo to load one DSL and read back o0 as linear-quantised RGBA8 top-down.
export async function renderOne (page, dsl, size, time, lastId, frames = 8, timestep = 0, veltex = null, region = null, meshText = null, expectedBackend = 'webgl2', textures = null, compiledPasses = null, midiInputs = null) {
  if (veltex && expectedBackend !== 'webgl2') throw new Error('raw velocity readback requires WebGL2')
  const baselineId = lastId
  await page.evaluate((src) => {
    const ed = document.getElementById('dsl-editor'); const run = document.getElementById('dsl-run-btn')
    ed.value = src; ed.dispatchEvent(new Event('input', { bubbles: true })); run.click()
  }, dsl)
  // Wait until OUR DSL has actually compiled and SETTLED. A bare `graph.id !==
  // base` check races: on load the demo runs its own default DSL and recompiles
  // it, which bumps graph.id BEFORE our reactionDiffusion/etc. graph lands — so a
  // naive id-change check returns while the live pipeline still holds the default
  // graph (and its RAF-warmed sim). We therefore wait for: (a) no error in
  // status, (b) the status reports a successful "compiled" of the new effect,
  // (c) compilation finished (isCompiling===false), and (d) the graph id is
  // stable across two consecutive polls (no recompile in flight). Together these
  // guarantee the graph we then clear+render is OUR DSL, not the default.
  await page.waitForFunction((base) => {
    const s = (document.getElementById('status')?.textContent || '').toLowerCase()
    if (s.includes('error') || s.includes('failed')) throw new Error('DSL compile failed: ' + document.getElementById('status')?.textContent)
    const p = window.__noisemakerRenderingPipeline
    if (!(p && p.graph && p.graph.id !== base && p.isCompiling === false)) return false
    if (!s.includes('compiled')) return false
    // Require the graph id to hold steady across two polls so we don't capture a
    // transient default graph mid-recompile.
    if (window.__nmStableId === p.graph.id) { window.__nmStableCount = (window.__nmStableCount || 0) + 1 }
    else { window.__nmStableId = p.graph.id; window.__nmStableCount = 0 }
    return window.__nmStableCount >= 1
  }, baselineId, { timeout: STATUS_TIMEOUT })
  // DETERMINISM STEP 1 — STOP the free-running RAF loop. The demo starts an
  // animation loop on load and on every recompile; while it runs it advances the
  // pipeline (frameIndex/lastTime + every state/feedback surface) an unknown
  // number of times before we get control. setPaused(true) calls renderer.stop(),
  // cancelling the RAF so nothing can advance the sim behind our back.
  await page.evaluate(() => { if (window.__noisemakerSetPaused) window.__noisemakerSetPaused(true) })
  await page.evaluate((sz) => {
    const r = window.__noisemakerCanvasRenderer; const p = window.__noisemakerRenderingPipeline
    if (r && r.canvas) { r.canvas.width = sz; r.canvas.height = sz; if (r.canvas.style){ r.canvas.style.width = sz+'px'; r.canvas.style.height = sz+'px' } }
    if (p && typeof p.resize === 'function') p.resize(sz, sz)
  }, size)
  // DETERMINISM STEP 2 — render EXACTLY `frames` from a CLEAN, ZEROED state,
  // matching the Unity side (NMParityRunner.BuildAndRender: fresh NMPipeline,
  // Init, then exactly 8 Render(0.25) from a zeroed pipeline). We cannot create a
  // fresh JS pipeline per effect cheaply, so we reproduce the same starting
  // conditions on the existing pipeline:
  //   (a) zero EVERY surface (read AND write) — o0-o7, feedback, and the state/
  //       trail surfaces sims & agents persist across frames (navierStokes,
  //       reactionDiffusion, convolutionFeedback, feedback, points/flow trails).
  //       After resize the demo may already have rendered the new graph once
  //       (recompile path reuses the pipeline and its surfaces), so the surfaces
  //       are NOT guaranteed zero — clear them explicitly.
  //   (b) reset frameIndex/lastTime so `frame` and deltaTime start identical
  //       to a freshly-Init'd pipeline (frame N is then reproducible).
  // Together these make the golden the SAME clean N-frames-from-zero render the
  // Unity side does, and removes the warm-up pollution + cross-effect leakage that
  // made stateful goldens bimodal.
  const result = await page.evaluate(async ({ t, frames, ts, region, meshText, textures, compiledPasses, midiInputs, expectedBackend }) => {
    const p = window.__noisemakerRenderingPipeline
    const r = window.__noisemakerCanvasRenderer
    if (region) {
      if (r && typeof r.setTileRegion === 'function') r.setTileRegion(region)
      else if (p && typeof p.setTileRegion === 'function') p.setTileRegion(region)
      else throw new Error('reference renderer has no tiled-region API')
    } else if (r && typeof r.clearTileRegion === 'function') r.clearTileRegion()
    else if (p && typeof p.clearTileRegion === 'function') p.clearTileRegion()
    if (window.__noisemakerSetPausedTime) window.__noisemakerSetPausedTime(t)
    if (p) {
      // Zero EVERY GPU texture, not just the double-buffered surfaces. Iterative
      // sims keep their state in a graph texture that is NOT a pipeline surface:
      // reactionDiffusion's field lives in `global_rd_state` / `node_*` textures
      // (created by recreateTextures, absent from p.surfaces). The free-running
      // RAF warms that texture ~40 frames before we get control, and clearing
      // only p.surfaces left it polluted — so the "clean" render actually
      // continued from a partially-converged field whose exact frame count
      // varied run-to-run, bifurcating the chaotic Gray-Scott pattern (the
      // bimodal golden). A freshly-Init'd Unity pipeline starts with every
      // texture zeroed; reproduce that by clearing the whole backend registry.
      const backend = p.backend
      if (backend?.textures && typeof backend.clearTexture === 'function') {
        for (const texId of backend.textures.keys()) backend.clearTexture(texId)
      }
      // Restore the canonical ping-pong orientation for double-buffered surfaces.
      // clearSurface/clearTexture zero the physical buffers, but the read/write
      // POINTERS may be swapped from prior rendering. A freshly-Init'd pipeline
      // always has read=global_<name>_read / write=global_<name>_write; restore
      // that exact orientation so frame 0 is byte-reproducible.
      if (p.surfaces) {
        for (const [name, surface] of p.surfaces.entries()) {
          const readId = `global_${name}_read`
          const writeId = `global_${name}_write`
          // Only normalize double-buffered surfaces (o0-o7, state, feedback).
          // Mesh surfaces have no read/write pair; leave them untouched.
          if (backend?.textures?.get?.(readId) && backend?.textures?.get?.(writeId)) {
            surface.read = readId
            surface.write = writeId
          }
        }
      }
      // Reset the frame/time accumulators to a freshly-Init'd state. A fresh
      // pipeline has no prior time reference, so its first render has zero delta.
      p.frameIndex = 0
      p.lastTime = 0
      p._hasTimeReference = false

      // Async CPU overlays are textures too. Clearing the backend above erases
      // any upload that began during compile/resize, while an in-flight trace
      // can race the readback. Restart after the clear with each step's compiled
      // parameters, then wait for the final upload before rendering frame 0.
      p.initAsyncEffects()
      for (const pass of p.graph?.passes || []) {
        if (pass.nodeId && pass.effectKey) {
          p.checkAsyncRegen(pass.nodeId, pass.effectKey, pass.uniforms || {})
        }
      }
      await p.whenAsyncInitsSettled()
    }
    // MESH FIXTURES — load the shared OBJ into the mesh surface AFTER the
    // zeroing (so the upload is the last write, exactly like the Unity side's
    // Init(Zeroed) -> LoadMeshObj order) and BEFORE the frame loop. The
    // reference demo drives this from the host UI (canvas.loadOBJFromURL);
    // the harness passes the same OBJ text the Unity runner reads from disk.
    if (meshText) {
      const rr = window.__noisemakerCanvasRenderer
      if (!rr || typeof rr.loadOBJFromString !== 'function') throw new Error('reference renderer has no loadOBJFromString')
      const res = await rr.loadOBJFromString(meshText, 'mesh0')
      if (!res || !res.success) throw new Error('mesh0 load failed: ' + (res && res.error))
    }
    // TEXTURE FIXTURES — an authority parity case may declare textureInputs: raw
    // RGBA8 texels for an effect's external texture (synth/media imageTex,
    // filter/text textTex). Upload them AFTER the zeroing, like the mesh, through
    // the reference's updateTextureFromSource with flipY false, as the authority's
    // attestation does. An ImageBitmap with premultiplyAlpha 'none' carries the
    // bytes unchanged; the Unity runner binds the same bytes from the same file.
    const bound = []
    for (const texture of textures || []) {
      if (p?.backend?.getName?.().toLowerCase() !== 'webgl2') throw new Error('texture fixtures require the WebGL2 backend')
      const slash = texture.effect.indexOf('/')
      const namespace = texture.effect.slice(0, slash)
      const func = texture.effect.slice(slash + 1)
      const passes = (p.graph?.passes || []).filter(pass =>
        (pass.effectFunc === func || pass.effectKey === func || pass.effectKey === texture.effect) &&
        (pass.effectNamespace == null || pass.effectNamespace === namespace))
      if (!passes.length) throw new Error('texture fixture has no executing effect: ' + texture.effect)
      const bitmap = await createImageBitmap(new ImageData(new Uint8ClampedArray(texture.data), texture.width, texture.height),
        { premultiplyAlpha: 'none', colorSpaceConversion: 'none' })
      for (const pass of passes) {
        const id = pass.inputs?.[texture.uniform]
        if (typeof id !== 'string') throw new Error('texture fixture uniform is not bound: ' + texture.uniform)
        const uploaded = r.updateTextureFromSource(id, bitmap, { flipY: false })
        if (uploaded?.width !== texture.width || uploaded?.height !== texture.height) throw new Error('texture fixture upload dimensions differ: ' + id)
        bound.push({ id, texture })
        // The demo's ProgramState does not carry an effect's hidden globals (ui
        // control false, e.g. synth/media imageSize). It pushes their defaults over
        // the compiled DSL values, and its own media upload then sets imageSize.
        // This upload replaces that path, so restore those uniforms from the
        // reference compiler's graph for this DSL, the values the attestation's
        // direct compile and the Unity runner use.
        const compiled = (compiledPasses || []).find(c => c.id === pass.id)
        if (!compiled) throw new Error('texture fixture pass is missing from the compiled graph: ' + pass.id)
        const getEffect = window.__noisemakerRegistry?.getEffect
        const def = getEffect?.(texture.effect) || getEffect?.(namespace + '.' + func) || getEffect?.(func)
        if (!def) throw new Error('texture fixture effect definition not found: ' + texture.effect)
        for (const spec of Object.values(def.globals || {})) {
          if (spec?.ui?.control !== false || !spec.uniform || compiled.uniforms?.[spec.uniform] === undefined) continue
          const value = compiled.uniforms[spec.uniform]
          pass.uniforms[spec.uniform] = Array.isArray(value) ? value.slice() : value
        }
      }
    }
    // The renderer retains MIDI state when swapping graphs between cases.
    const midi = (midiInputs?.length || r?._midiState) ? r.setMidiState() : null
    if (midiInputs?.length) {
      const now = Date.now
      Date.now = () => 0
      try {
        for (const input of midiInputs) {
          const effectKey = input.effect.replace('/', '.')
          if (!p.graph.passes.some(pass => pass.effectKey === effectKey &&
              Object.values(pass.inputs || {}).includes('midiNoteGrid'))) {
            throw new Error('MIDI fixture has no executing effect: ' + input.effect)
          }
          for (const note of input.notes) {
            midi.handleMessage(new Uint8Array([0x90 | (note.channel - 1), note.key, note.velocity]))
          }
        }
      } finally {
        Date.now = now
      }
    }
    // ts>0 ADVANCES time per frame (animated input — reproduces the live demo's
    // normalized=(Time.time/dur)%1); ts=0 keeps the fixed-time deterministic render.
    for (let i = 0; i < frames; i++) { const tt = ts > 0 ? (t + i * ts) % 1 : t; if (p && p.render) p.render(tt); else if (r && r.render) r.render(tt) }
    // Each fixture texture must still hold the fixture bytes after the frames.
    // readPixels returns rows top-down; GL row 0 holds data row 0 (flipY false).
    for (const { id, texture } of bound) {
      const { data } = await p.backend.readPixels(id)
      const row = texture.width * 4
      for (let y = 0; y < texture.height; y++) {
        const actual = Array.from(data.subarray((texture.height - 1 - y) * row, (texture.height - y) * row))
        if (actual.join() !== texture.data.slice(y * row, (y + 1) * row).join()) throw new Error('texture fixture texels differ after rendering: ' + id)
      }
    }
    // Capture the validated frame before returning control to the demo's UI timers.
    // Paused controls can still upload textures and render between evaluations.
    const pipeline = p
    const backend = pipeline?.backend
    const actual = backend?.getName?.().toLowerCase()
    if (actual !== expectedBackend) throw new Error(`requested ${expectedBackend}, active ${actual || 'unknown'}`)
    if (actual === 'webgpu') {
      const surface = pipeline.surfaces?.get(pipeline.graph?.renderSurface || 'o0')
      if (!surface) throw new Error('no WebGPU surface')
      await backend.device.queue.onSubmittedWorkDone()
      const { width, height, data } = await backend.readPixels(surface.read)
      return { width, height, pixels: Array.from(data), graphId: pipeline.graph.id }
    }
    const gl = backend?.gl
    const surface = pipeline?.surfaces?.get(pipeline?.graph?.renderSurface || 'o0')
    if (!gl || !surface) return { error: 'no GL surface' }
    const info = pipeline.backend.textures?.get(surface.read)
    if (!info?.handle) return { error: 'no texture handle' }
    const { handle, width, height, glFormat } = info
    const fbo = gl.createFramebuffer(); gl.bindFramebuffer(gl.FRAMEBUFFER, fbo)
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, handle, 0)
    if (gl.checkFramebufferStatus(gl.FRAMEBUFFER) !== gl.FRAMEBUFFER_COMPLETE) { gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.deleteFramebuffer(fbo); return { error: 'FBO incomplete' } }
    const canFloat = !!(gl.getExtension('EXT_color_buffer_float') || gl.getExtension('WEBGL_color_buffer_float'))
    const isFloat = glFormat?.type === gl.HALF_FLOAT || glFormat?.type === gl.FLOAT
    gl.finish(); let rgba8
    if (isFloat && canFloat) { const buf = new Float32Array(width*height*4); gl.readPixels(0,0,width,height,gl.RGBA,gl.FLOAT,buf); rgba8 = new Array(width*height*4); for (let i=0;i<buf.length;i++) rgba8[i]=Math.max(0,Math.min(255,Math.round(buf[i]*255))) }
    else { const buf = new Uint8Array(width*height*4); gl.readPixels(0,0,width,height,gl.RGBA,gl.UNSIGNED_BYTE,buf); rgba8 = Array.from(buf) }
    gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.deleteFramebuffer(fbo)
    return { width, height, pixels: rgba8, graphId: pipeline.graph.id }
  }, { t: time, frames, ts: timestep, region, meshText, textures, compiledPasses, midiInputs, expectedBackend })
  if (result.error) throw new Error('readback: ' + result.error)
  const { width, height, pixels } = result
  const topDown = Buffer.alloc(width*height*4)
  for (let y=0;y<height;y++) for (let x=0;x<width;x++) { const s=((height-1-y)*width+x)*4, d=(y*width+x)*4; topDown[d]=pixels[s]; topDown[d+1]=pixels[s+1]; topDown[d+2]=pixels[s+2]; topDown[d+3]=pixels[s+3] }

  // VELOCITY READBACK: read a named state surface's RAW float32 (.rg = velocity) for
  // frame-by-frame comparison vs the C# port (the dye display hides the velocity field).
  let vel = null
  if (veltex) {
    vel = await page.evaluate((name) => {
      const pipeline = window.__noisemakerRenderingPipeline
      const gl = pipeline?.backend?.gl
      const surface = pipeline?.surfaces?.get(name)
      if (!gl || !surface) return { error: 'no surface ' + name }
      const info = pipeline.backend.textures?.get(surface.read)
      if (!info?.handle) return { error: 'no handle for ' + surface.read }
      const { handle, width, height } = info
      const fbo = gl.createFramebuffer(); gl.bindFramebuffer(gl.FRAMEBUFFER, fbo)
      gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, handle, 0)
      if (gl.checkFramebufferStatus(gl.FRAMEBUFFER) !== gl.FRAMEBUFFER_COMPLETE) { gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.deleteFramebuffer(fbo); return { error: 'FBO incomplete' } }
      const buf = new Float32Array(width*height*4)
      gl.finish(); gl.readPixels(0,0,width,height,gl.RGBA,gl.FLOAT,buf)
      gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.deleteFramebuffer(fbo)
      let maxMag=0, sumMag=0
      for (let i=0;i<width*height;i++){ const m=Math.hypot(buf[i*4],buf[i*4+1]); if(m>maxMag)maxMag=m; sumMag+=m }
      return { width, height, floats: Array.from(buf), maxMag, meanMag: sumMag/(width*height) }
    }, veltex)
  }
  return { png: encodePng(width, height, topDown), graphId: result.graphId, vel }
}

export async function prepareReferencePage (session, options, reload = false) {
  const page = session.page
  if (reload) await page.reload({ waitUntil: 'load' })
  await page.waitForFunction(() => !!window.__noisemakerRenderingPipeline && !!document.getElementById('dsl-editor'), null, { timeout: STATUS_TIMEOUT })
  await session.setBackend(options.backend)
  await page.setViewportSize({ width: options.size, height: options.size })
  return page.evaluate(() => window.__noisemakerRenderingPipeline?.graph?.id ?? null)
}

async function main () {
  const o = parseArgs(process.argv.slice(2))
  if (!o.manifest || !o.outDir) { process.stderr.write('usage: node batch-golden.mjs <manifest> <outDir> [--size N] [--time T]\n'); process.exit(2) }
  if (!['webgl2', 'webgpu'].includes(o.backend)) throw new Error('--backend must be webgl2 or webgpu')
  if ((o.fullWidth > 0) !== (o.fullHeight > 0)) throw new Error('--full-width and --full-height must be provided together')
  if (o.renderScale <= 0) throw new Error('--render-scale must be positive')
  const region = o.fullWidth > 0
    ? { offset: [o.tileX, o.tileY], fullResolution: [o.fullWidth, o.fullHeight], renderScale: o.renderScale }
    : null
  mkdirSync(o.outDir, { recursive: true })
  const items = readFileSync(o.manifest, 'utf8').split('\n').map(l => l.trim()).filter(l => l && !l.startsWith('#'))
    .map(l => { const p = l.split(/\s+/); return { name: p[0], dslPath: p[1] } })

  const { exportGraph } = await import(pathToFileURL(EXPORT_GRAPH).href)

  process.env.SHADE_VIEWER_ROOT = REFERENCE_ROOT
  process.env.SHADE_VIEWER_PATH = '/demo/shaders/'
  process.env.SHADE_EFFECTS_DIR = join(REFERENCE_ROOT, 'shaders', 'effects')
  process.env.SHADE_GLOBALS_PREFIX = '__noisemaker'
  process.env.SHADE_HEADLESS = process.env.SHADE_HEADLESS ?? '1'
  const harness = await import(pathToFileURL(HARNESS).href)
  // A short first attempt keeps a network-broken setup cheap; a healthy
  // environment initializes the viewer well inside the limit.
  let session
  try {
    session = await openBrowserSession({ harness, options: { backend: o.backend, timeoutMs: 30000 } })
  } catch (setupError) {
    // The viewer page imports its UI modules from the handfish CDN. A sandbox
    // that denies the browser direct outbound access turns that import into a
    // page error, so the renderer global never appears and setup times out.
    // Retry through a blank page, route the page's CDN requests to a local
    // cache filled with the real CDN bytes, and navigate to the same viewer
    // page. The reference renderer itself is unchanged.
    session = await openBrowserSession({ harness, options: { backend: o.backend, blankPage: true } })
    const cdnBase = 'https://handfish.noisefactor.io'
    const cdnCache = join(dirname(o.outDir), 'cdn-cache')
    await session.page.route(`${cdnBase}/**`, (route) => {
      const url = new URL(route.request().url())
      const dest = join(cdnCache, url.pathname)
      if (!existsSync(dest)) {
        mkdirSync(dirname(dest), { recursive: true })
        execFileSync('curl', ['-fsS', '--max-time', '60', url.href, '-o', dest], { stdio: 'ignore' })
      }
      const contentType = url.pathname.endsWith('.css') ? 'text/css' : 'application/javascript'
      route.fulfill({
        status: 200,
        contentType,
        headers: { 'access-control-allow-origin': '*' },
        body: readFileSync(dest, 'utf8'),
      })
    })
    await session.page.goto(`${session.baseUrl}${session.viewerPath}`, { waitUntil: 'networkidle' })
  }
  let ok = 0, fail = 0
  try {
    const page = session.page
    let lastId = await prepareReferencePage(session, o)
    let firstItem = true
    for (const it of items) {
      try {
        // DETERMINISM: a reused browser session leaks uninitialized GPU texture
        // content from the previous effect into the next. Stateless effects that
        // sample an uncleared internal/feedback buffer (e.g. moodscape, fractal,
        // shape, kaleido) then render ORDER-DEPENDENT output — the golden depends
        // on what was drawn before it, not just the effect. Reloading the page
        // between effects drops the WebGL context so every effect renders from a
        // clean (zero-initialized) texture state, matching the port's per-effect
        // isolation (NMParityRunner renders each graph fresh). The first effect
        // already starts clean from session.setup, so only reload thereafter.
        if (!firstItem) {
          lastId = await prepareReferencePage(session, o, true)
        }
        firstItem = false
        const dsl = readFileSync(it.dslPath, 'utf8')
        const meshText = o.meshPath ? readFileSync(o.meshPath, 'utf8') : null
        // An authority case's textureInputs live beside its DSL (<name>.textures.json).
        const texturesPath = it.dslPath.replace(/\.dsl$/, '.textures.json')
        const textures = texturesPath !== it.dslPath && existsSync(texturesPath)
          ? JSON.parse(readFileSync(texturesPath, 'utf8')) : null
        const midiPath = it.dslPath.replace(/\.dsl$/, '.midi.json')
        const midiInputs = midiPath !== it.dslPath && existsSync(midiPath)
          ? JSON.parse(readFileSync(midiPath, 'utf8')) : null
        // graph.json (no browser needed; uses the reference compiler).
        let g
        try { g = await exportGraph(dsl); writeFileSync(join(o.outDir, `${it.name}.graph.json`), JSON.stringify(g, null, 2) + '\n') }
        catch (e) { process.stderr.write(`[batch] ${it.name} GRAPH-FAIL ${e?.message || e}\n`); fail++; continue }
        const { png, graphId, vel } = await renderOne(page, dsl, o.size, o.time, lastId, o.frames, o.timestep, o.veltex, region, meshText, o.backend, textures, g.passes, midiInputs)
        lastId = graphId
        writeFileSync(join(o.outDir, `${it.name}.golden.png`), png)
        if (vel) {
          if (vel.error) throw new Error('velocity readback: ' + vel.error)
          else {
            process.stdout.write(`[vel] ${it.name} ${vel.width}x${vel.height} maxVelMag=${vel.maxMag.toPrecision(6)} meanVelMag=${vel.meanMag.toPrecision(6)}\n`)
            if (o.veldump) { const f = new Float32Array(vel.floats); writeFileSync(o.veldump, Buffer.from(f.buffer)) }
          }
        }
        process.stdout.write(`OK ${it.name}\n`); ok++
      } catch (e) { process.stderr.write(`[batch] ${it.name} GOLDEN-FAIL ${e?.message || e}\n`); fail++ }
    }
  } finally { await session.teardown() }
  process.stdout.write(`[batch-golden] ${ok} ok, ${fail} fail\n`)
  if (fail > 0) process.exitCode = 1
}
if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) main().catch(e => { process.stderr.write(`[batch-golden] FATAL ${e?.stack || e}\n`); process.exit(1) })
