#!/usr/bin/env node
// convert-definitions.mjs — AUTOMATED effect-definition regenerator.
//
// Walks shaders/effects/<ns>/<name>/definition.js, imports each reference Effect
// instance, and emits a runtime-shape JSON to
//   unity/com.noisemaker.hlsl/Effects/<ns>/<func>.json
//
// The emitted shape matches the hand-written Tier-1 files (Effects/synth/*.json):
//   { name, namespace, func, tags, description,
//     globals{ <key>: { type, default, uniform, define, min, max, choices } },
//     passes[ { name, program, inputs, outputs, uniforms } ],
//     textures{ <id>: { width, height, [depth], [is3D], format } } }
//
// This tool SUPERSEDES the hand-written Tier-1 JSON for all ~175 effects: running
// it regenerates them deterministically from the single source of truth (the JS
// definitions). The C# runtime's definition loader consumes these files; shader
// SOURCE still lives in Shaders/Effects/<ns>/<Func>.{hlsl,shader} (authored/ported
// separately — see PORTING-GUIDE.md). This tool only ports the DATA.
//
// Usage:
//   node convert-definitions.mjs                # convert all effects
//   node convert-definitions.mjs synth/noise    # convert one (ns/name)
//   node convert-definitions.mjs --dry-run      # print summary, write nothing
//
// Env:
//   NM_REFERENCE_ROOT  override reference repo root (default: ../.. of this file)
//   NM_OUT_DIR         override output dir (default: ../unity/.../Effects)

import { readdirSync, statSync, mkdirSync, writeFileSync, readFileSync, existsSync } from 'node:fs'
import { join, dirname, resolve, basename } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const __dirname = dirname(fileURLToPath(import.meta.url))
// Reference engine lives in the sibling `noisemaker` repo (this repo was split
// out of noisemaker/noisemaker-for-unity/). Override with NM_REFERENCE_ROOT.
const REFERENCE_ROOT = process.env.NM_REFERENCE_ROOT
  ? resolve(process.env.NM_REFERENCE_ROOT)
  : resolve(__dirname, '..', '..', 'noisemaker')
const EFFECTS_DIR = join(REFERENCE_ROOT, 'shaders', 'effects')
const OUT_DIR = process.env.NM_OUT_DIR
  ? resolve(process.env.NM_OUT_DIR)
  : resolve(__dirname, '..', 'unity', 'com.noisemaker.hlsl', 'Effects')

function discoverNamespaces (effectsDir) {
  if (!existsSync(effectsDir)) return []
  return readdirSync(effectsDir)
    .sort()
    .filter(entry => !entry.startsWith('.') && statSync(join(effectsDir, entry)).isDirectory())
}

// Bootstrap metadata — the `starter` flag is computed by the reference manifest
// generator (shaders/scripts/generate-shader-manifest.mjs isStarterEffect) and is
// the SINGLE SOURCE OF TRUTH (reference/02 §1.3 STARTER_OPS <- registerStarterOps).
// We DO NOT re-derive it; we project it straight from shaders/effects/manifest.json,
// keyed "<namespace>/<dirname>". The C# loader keys on the explicit `starter` field.
const MANIFEST_PATH = join(EFFECTS_DIR, 'manifest.json')
let MANIFEST = null
let validateEffectDefinition = null
let normalizePortableDefinition = null

async function loadRuntimeContext () {
  try {
    MANIFEST = JSON.parse(readFileSync(MANIFEST_PATH, 'utf8'))
  } catch (err) {
    process.stderr.write(`[convert] FATAL: cannot read manifest ${MANIFEST_PATH} — ${err?.message || err}\n`)
    process.exit(1)
  }

  const validatorPath = join(REFERENCE_ROOT, 'shaders', 'src', 'runtime', 'effect-validator.js')
  if (existsSync(validatorPath)) {
    try {
      const validatorMod = await import(pathToFileURL(validatorPath).href)
      validateEffectDefinition = validatorMod.validateEffectDefinition || null
      if (!validateEffectDefinition) {
        process.stderr.write(`[convert] WARNING: validateEffectDefinition export not found in ${validatorPath}\n`)
      }
    } catch (err) {
      process.stderr.write(`[convert] WARNING: failed to load effect-validator.js: ${err?.message || err}\n`)
    }
  } else {
    process.stderr.write(`[convert] WARNING: effect-validator.js not found at ${validatorPath}; specification validation will be bypassed\n`)
  }

  const portableDefPath = join(REFERENCE_ROOT, 'shaders', 'src', 'portable', 'definition.js')
  if (existsSync(portableDefPath)) {
    try {
      const portableMod = await import(pathToFileURL(portableDefPath).href)
      normalizePortableDefinition = portableMod.normalizePortableDefinition || null
    } catch (err) {
      process.stderr.write(`[convert] WARNING: failed to load portable/definition.js: ${err?.message || err}\n`)
    }
  }
}

// ---------------------------------------------------------------------------
// Field projection. We copy only the fields the C# definition loader reads, in a
// stable order, so the output is byte-stable across runs and minimally diffs.
// ---------------------------------------------------------------------------

// Project one global/param spec. Drops UI-only metadata (ui, category, label,
// enabledBy) which the renderer never reads; keeps everything that influences
// uniforms, defines, defaults, ranges and enum mappings.
function projectGlobal (spec) {
  const out = {}
  if (spec.type !== undefined) out.type = spec.type
  if (spec.default !== undefined) out.default = spec.default
  if (spec.uniform !== undefined) out.uniform = spec.uniform
  // enum/enumPath reference an EXTERNAL enum table (e.g. index -> "palette",
  // smoothing -> "smoothing"). Without these the validator cannot resolve a
  // named arg (palette(index: solaris)) and silently falls back to the default
  // (reference/02 §6.10 member-param resolution). Inline `choices` are separate.
  if (spec.enum !== undefined) out.enum = spec.enum
  if (spec.enumPath !== undefined) out.enumPath = spec.enumPath
  if (spec.define !== undefined) out.define = spec.define
  if (spec.min !== undefined) out.min = spec.min
  if (spec.max !== undefined) out.max = spec.max
  if (spec.zero !== undefined) out.zero = spec.zero
  if (spec.choices !== undefined) out.choices = spec.choices
  if (spec.colorModeUniform !== undefined) out.colorModeUniform = spec.colorModeUniform
  if (spec.unset !== undefined) out.unset = spec.unset
  if (spec.displayOrder !== undefined) out.displayOrder = spec.displayOrder
  if (spec.inheritsSeed !== undefined) out.inheritsSeed = spec.inheritsSeed
  return out
}

function projectGlobals (globals) {
  if (!globals) return {}
  const out = {}
  // Object.entries preserves declaration order — parity-critical for palette
  // index = positional key order (reference/03), so DO NOT sort.
  for (const [key, spec] of Object.entries(globals)) {
    out[key] = projectGlobal(spec)
  }
  return out
}

function projectPass (pass) {
  const out = { name: pass.name, program: pass.program }
  out.inputs = pass.inputs || {}
  if (pass.uniforms !== undefined) out.uniforms = pass.uniforms
  if (pass.outputs !== undefined) out.outputs = pass.outputs
  if (pass.viewport !== undefined) out.viewport = pass.viewport
  if (pass.samplerTypes !== undefined) out.samplerTypes = pass.samplerTypes
  // Execution modifiers (mostly used by agent/compute effects).
  if (pass.drawMode !== undefined) out.drawMode = pass.drawMode
  if (pass.drawBuffers !== undefined) out.drawBuffers = pass.drawBuffers
  if (pass.count !== undefined) out.count = pass.count
  if (pass.countUniform !== undefined) out.countUniform = pass.countUniform
  if (pass.repeat !== undefined) out.repeat = pass.repeat
  if (pass.blend !== undefined) out.blend = pass.blend
  if (pass.clear !== undefined) out.clear = pass.clear
  if (pass.type !== undefined) out.type = pass.type
  if (pass.entryPoint !== undefined) out.entryPoint = pass.entryPoint
  if (pass.workgroups !== undefined) out.workgroups = pass.workgroups
  if (pass.storageBuffers !== undefined) out.storageBuffers = pass.storageBuffers
  if (pass.storageTextures !== undefined) out.storageTextures = pass.storageTextures
  // Reference 0ed489ec's `.flatMap()` per-viewMode-clone pattern (pointsRender/
  // pointsBillboardRender) is the first use of pass-level conditions/defines.
  if (pass.conditions !== undefined) out.conditions = pass.conditions
  if (pass.defines !== undefined) out.defines = pass.defines
  return out
}

function projectTextures (textures, is3D) {
  if (!textures) return undefined
  const out = {}
  for (const [id, spec] of Object.entries(textures)) {
    const t = {}
    if (spec.width !== undefined) t.width = spec.width
    if (spec.height !== undefined) t.height = spec.height
    if (spec.depth !== undefined) t.depth = spec.depth
    if (is3D || spec.is3D) t.is3D = true
    t.format = spec.format || 'rgba16f'
    // GAP-004 (noisemaker@2f47612c2904): definition-level texture policies. `filter`
    // is authorable on 3D specs only ('nearest'|'linear'); `mipmaps`/`persistent`
    // are 2D-only allocation policies. Copied only when present so unchanged
    // definitions stay byte-stable. Placement is enforced upstream by
    // effect-validator.js (consumed above); the C# loader mirrors it as data.
    if ((is3D || spec.is3D) && spec.filter !== undefined) t.filter = spec.filter
    if (!(is3D || spec.is3D)) {
      if (spec.mipmaps !== undefined) t.mipmaps = spec.mipmaps
      if (spec.persistent !== undefined) t.persistent = spec.persistent
    }
    out[id] = t
  }
  return out
}

function convertEffect (instance, namespace, name) {
  const func = instance.func || name
  const def = {
    name: instance.name || func,
    namespace: instance.namespace || namespace,
    func
  }
  // Authoritative starter flag from the manifest (NOT re-derived). The manifest is
  // keyed "<namespace>/<dirname>"; default false (an effect absent from the manifest
  // is not a registered starter, matching canvas.js loadManifest).
  const mkey = `${namespace}/${name}`
  const mentry = MANIFEST[mkey]
  if (mentry === undefined) {
    process.stderr.write(`[convert] WARN: ${mkey} not in manifest — starter defaults to false\n`)
  }
  def.starter = !!(mentry && mentry.starter)
  if (instance.tags) def.tags = instance.tags
  if (instance.description) def.description = instance.description
  def.globals = projectGlobals(instance.globals)
  const rawPasses = Array.isArray(instance.passes)
    ? instance.passes
    : (instance.passes && typeof instance.passes === 'object'
        ? Object.entries(instance.passes).map(([pname, p]) => ({ name: p?.name || pname, ...p }))
        : [])
  def.passes = rawPasses.map(projectPass)
  def.textures = projectTextures(instance.textures, false) || {}

  // 3D volume textures, when present, carry is3D.
  if (instance.textures3d) {
    const t3d = projectTextures(instance.textures3d, true)
    Object.assign(def.textures, t3d)
  }

  // Carry forward optional declarative flags the runtime may key on.
  if (instance.defaultProgram !== undefined) def.defaultProgram = instance.defaultProgram
  // externalTexture (filter/text textTex, synth/media imageTex): the expander maps
  // this pass input to "<name>_step_<temp>" (per-instance texture id). Dropping it
  // made the C# graph emit node_N_<name> and diverge from the oracle.
  if (instance.externalTexture !== undefined) def.externalTexture = instance.externalTexture
  // Output-surface passthrough declarations (reference/03 §4.10). The expander uses
  // these to update the 2D/agent-state cursors so downstream effects read the right
  // surface. The particle pipeline (pointsEmit/flow/physical/lenia/pointsRender) relies
  // on outputXyz/Vel/Rgba — dropping them broke agent-state propagation.
  if (instance.outputTex !== undefined) def.outputTex = instance.outputTex
  if (instance.outputTex3d !== undefined) def.outputTex3d = instance.outputTex3d
  if (instance.outputGeo !== undefined) def.outputGeo = instance.outputGeo
  if (instance.outputXyz !== undefined) def.outputXyz = instance.outputXyz
  if (instance.outputVel !== undefined) def.outputVel = instance.outputVel
  if (instance.outputRgba !== undefined) def.outputRgba = instance.outputRgba
  if (instance.paramAliases !== undefined) def.paramAliases = instance.paramAliases
  if (instance.cooperatingGroups !== undefined) def.cooperatingGroups = instance.cooperatingGroups
  if (instance.tiling !== undefined) def.tiling = instance.tiling
  if (instance.tilingReason !== undefined) def.tilingReason = instance.tilingReason
  if (instance.samplingRadius !== undefined) def.samplingRadius = instance.samplingRadius
  if (instance.loopLevel !== undefined) def.loopLevel = instance.loopLevel
  if (instance.displayOrder !== undefined) def.displayOrder = instance.displayOrder
  if (instance.hidden) def.hidden = true
  if (instance.deprecatedBy) def.deprecatedBy = instance.deprecatedBy

  return def
}

async function loadInstance (defPath) {
  if (defPath.endsWith('.json')) {
    const parsed = JSON.parse(readFileSync(defPath, 'utf8'))
    if (parsed.format !== undefined) {
      if (parsed.format !== 'noisemaker-portable-effect') {
        throw new Error(`Unsupported portable effect format '${parsed.format}'`)
      }
      if (parsed.version !== 2) {
        throw new Error(`Unsupported portable effect version '${parsed.version}' (supported: 2)`)
      }
    }
    let aliases
    if (parsed && typeof parsed === 'object' && !Array.isArray(parsed) && Object.prototype.hasOwnProperty.call(parsed, 'paramAliases')) {
      aliases = parsed.paramAliases
      delete parsed.paramAliases
    }
    if (normalizePortableDefinition) {
      const res = normalizePortableDefinition(parsed)
      if (res.diagnostics && res.diagnostics.length > 0) {
        throw new Error(res.diagnostics.map(d => d.message || String(d)).join('; '))
      }
      const out = res.definition
      if (aliases !== undefined) out.paramAliases = aliases
      return out
    }
    if (parsed.format !== undefined) {
      const { format: _f, version: _v, ...rest } = parsed
      if (rest.passes && !Array.isArray(rest.passes) && typeof rest.passes === 'object') {
        rest.passes = Object.entries(rest.passes).map(([pname, p]) => ({ name: p?.name || pname, ...p }))
      }
      if (aliases !== undefined) rest.paramAliases = aliases
      return rest
    }
    if (aliases !== undefined) parsed.paramAliases = aliases
    return parsed
  }
  const mod = await import(pathToFileURL(defPath).href)
  const d = mod.default
  return (typeof d === 'function') ? new d() : d
}

function* enumerateEffects (filter) {
  for (const namespace of discoverNamespaces(EFFECTS_DIR)) {
    const nsDir = join(EFFECTS_DIR, namespace)
    if (!existsSync(nsDir)) continue
    for (const entry of readdirSync(nsDir).sort()) {
      const effectDir = join(nsDir, entry)
      if (!statSync(effectDir).isDirectory()) continue
      const jsonPath = join(effectDir, 'definition.json')
      const jsPath = join(effectDir, 'definition.js')
      const defPath = existsSync(jsonPath) ? jsonPath : (existsSync(jsPath) ? jsPath : null)
      if (!defPath) continue
      if (filter && `${namespace}/${entry}` !== filter) continue
      yield { namespace, name: entry, defPath }
    }
  }
}

function parseArgs (argv) {
  let dryRun = false
  let filter = null
  for (const arg of argv) {
    if (arg === '--dry-run') {
      dryRun = true
    } else if (arg.startsWith('-')) {
      process.stderr.write(`[convert] ERROR: unknown flag '${arg}'. Usage: node tools/convert-definitions.mjs [--dry-run] [<namespace>/<name>]\n`)
      process.exit(1)
    } else if (filter === null) {
      filter = arg
    }
  }
  return { dryRun, filter }
}

async function main () {
  const { dryRun, filter } = parseArgs(process.argv.slice(2))
  await loadRuntimeContext()

  let written = 0
  let failed = 0
  const errors = []
  const candidates = []

  for (const { namespace, name, defPath } of enumerateEffects(filter)) {
    let instance
    try {
      instance = await loadInstance(defPath)
    } catch (err) {
      failed++
      errors.push(`${namespace}/${name}: import failed — ${err?.message || err}`)
      continue
    }
    if (!instance) {
      failed++
      errors.push(`${namespace}/${name}: no default export`)
      continue
    }
    if (validateEffectDefinition) {
      if (!instance.namespace) instance.namespace = namespace
      const { capabilities: _caps, includes: _incs, starter: _starter, ...forValidator } = instance
      const valErrors = validateEffectDefinition(forValidator)
      if (valErrors.length > 0) {
        failed++
        errors.push(`${namespace}/${name}: validation failure — ${valErrors.join('; ')}`)
        continue
      }
    }
    const func = instance.func || name
    const def = convertEffect(instance, namespace, name)
    const outNsDir = join(OUT_DIR, namespace)
    const outPath = join(outNsDir, `${func}.json`)
    candidates.push({ outNsDir, outPath, def, namespace, name, func })
  }

  if (failed > 0) {
    process.stderr.write(`\n[convert] FAILED: ${failed} error(s) encountered during validation/collection; aborting without writing to disk.\n`)
    for (const e of errors) process.stderr.write(`  ! ${e}\n`)
    process.exit(1)
  }

  for (const { outNsDir, outPath, def, namespace, name, func } of candidates) {
    if (!dryRun) {
      mkdirSync(outNsDir, { recursive: true })
      writeFileSync(outPath, JSON.stringify(def, null, 2) + '\n')
    }
    written++
    process.stderr.write(`[convert] ${namespace}/${name} -> Effects/${namespace}/${func}.json${dryRun ? ' (dry-run)' : ''}\n`)
  }

  process.stderr.write(`\n[convert] ${dryRun ? 'would write' : 'wrote'} ${written} effect(s), ${failed} failed.\n`)
}

if (basename(process.argv[1] || '') === 'convert-definitions.mjs') {
  main().catch(err => {
    process.stderr.write(`[convert] FAILED: ${err?.stack || err?.message || JSON.stringify(err)}\n`)
    process.exit(1)
  })
}
