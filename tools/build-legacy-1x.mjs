#!/usr/bin/env node
// build-legacy-1x.mjs — Build or verify immutable content-addressed legacy 1.x
// effect definitions and shader sources for Unity's isolated `shaders 1*` store.
//
// Extracts pinned 1.x release trees from a noisemaker reference checkout and
// writes deduplicated JSON + Unity .meta files under
//   unity/com.noisemaker.hlsl/Legacy1x/
//
// Usage:
//   node tools/build-legacy-1x.mjs [--ref-repo <path>] [--check]

import { createHash } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, relative, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const __dirname = dirname(fileURLToPath(import.meta.url))
const REPO_ROOT = resolve(__dirname, '..')
const OUT_DIR = join(REPO_ROOT, 'unity', 'com.noisemaker.hlsl', 'Legacy1x')

const EDITIONS = [
  { version: '1.5.48', tag: 'v1.5.48', revision: '8fe30fe6729f520fbb06951d0df7c2b86c2583c2' },
  { version: '1.0.359', tag: 'v1.0.359', revision: 'bd38cd7f91caab0914711022da72b24526640a16' },
  { version: '1.0.353', tag: 'v1.0.353', revision: '7c1ec2270057f89981b336aebad505fad351bc63' },
]

const LINE_MAP = {
  '1': '1.5.48',
  '1.5': '1.5.48',
  '1.5.48': '1.5.48',
  '1.0': '1.0.359',
  '1.0.359': '1.0.359',
  '1.0.353': '1.0.353',
}

const NAMESPACES = [
  'classicNoisedeck', 'filter', 'filter3d',
  'mixer', 'points', 'render', 'synth', 'synth3d',
]

function sha256Hex (data) {
  return createHash('sha256').update(data).digest('hex')
}

function deterministicGuid (seed) {
  return sha256Hex(`noisemaker-for-unity-legacy1x-meta:${seed}`).slice(0, 32)
}

function folderMeta (seed) {
  return `fileFormatVersion: 2\nguid: ${deterministicGuid(seed)}\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n`
}

function textAssetMeta (seed) {
  return `fileFormatVersion: 2\nguid: ${deterministicGuid(seed)}\nTextScriptImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n`
}

function projectGlobal (spec) {
  const out = {}
  if (spec.type !== undefined) out.type = spec.type
  if (spec.default !== undefined) out.default = spec.default
  if (spec.uniform !== undefined) out.uniform = spec.uniform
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
  return out
}

function projectGlobals (globals) {
  if (!globals) return {}
  const out = {}
  for (const [k, v] of Object.entries(globals)) out[k] = projectGlobal(v)
  return out
}

function projectPass (pass) {
  const out = { name: pass.name, program: pass.program }
  out.inputs = pass.inputs || {}
  if (pass.uniforms !== undefined) out.uniforms = pass.uniforms
  out.outputs = pass.outputs || {}
  if (pass.viewport !== undefined) out.viewport = pass.viewport
  if (pass.samplerTypes !== undefined) out.samplerTypes = pass.samplerTypes
  if (pass.drawMode !== undefined) out.drawMode = pass.drawMode
  if (pass.drawBuffers !== undefined) out.drawBuffers = pass.drawBuffers
  if (pass.count !== undefined) out.count = pass.count
  if (pass.countUniform !== undefined) out.countUniform = pass.countUniform
  if (pass.repeat !== undefined) out.repeat = pass.repeat
  if (pass.blend !== undefined) out.blend = pass.blend
  if (pass.clear !== undefined) out.clear = pass.clear
  if (pass.type !== undefined) out.type = pass.type
  if (pass.entryPoint !== undefined) out.entryPoint = pass.entryPoint
  if (pass.conditions !== undefined) out.conditions = pass.conditions
  if (pass.defines !== undefined) out.defines = pass.defines
  return out
}

function projectDefinition (instance, namespace, dirName) {
  const func = instance.func || dirName
  const def = {
    name: instance.name || func,
    namespace: instance.namespace || namespace,
    func,
  }
  if (instance.description) def.description = instance.description
  if (Array.isArray(instance.tags)) def.tags = instance.tags
  if (typeof instance.starter === 'boolean') def.starter = instance.starter
  def.globals = projectGlobals(instance.globals)
  def.passes = (instance.passes || []).map(projectPass)
  if (instance.textures && Object.keys(instance.textures).length > 0) def.textures = instance.textures
  if (instance.textures3d && Object.keys(instance.textures3d).length > 0) def.textures3d = instance.textures3d
  if (instance.externalTexture) def.externalTexture = instance.externalTexture
  if (instance.outputTex) def.outputTex = instance.outputTex
  if (instance.outputTex3d) def.outputTex3d = instance.outputTex3d
  if (instance.outputGeo) def.outputGeo = instance.outputGeo
  if (instance.outputXyz) def.outputXyz = instance.outputXyz
  if (instance.outputVel) def.outputVel = instance.outputVel
  if (instance.outputRgba) def.outputRgba = instance.outputRgba
  if (instance.paramAliases && Object.keys(instance.paramAliases).length > 0) def.paramAliases = instance.paramAliases
  if (instance.hidden) def.hidden = true
  if (instance.deprecatedBy) def.deprecatedBy = instance.deprecatedBy
  return def
}

function walkFiles (root) {
  const files = []
  function rec (dir) {
    for (const entry of readdirSync(dir, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
      const full = join(dir, entry.name)
      if (entry.isDirectory()) rec(full)
      else if (entry.isFile()) files.push(full)
    }
  }
  rec(root)
  return files
}

async function extractEdition (refRepo, revision) {
  const work = mkdtempSync(join(tmpdir(), 'nm-unity-1x-'))
  try {
    const tarBuf = execFileSync(
      'git',
      ['-C', refRepo, 'archive', '--format=tar', revision, '--', 'shaders/effects', 'shaders/src', 'share/palettes.json'],
      { maxBuffer: 256 * 1024 * 1024 }
    )
    execFileSync('tar', ['-xf', '-', '-C', work], { input: tarBuf })
    writeFileSync(join(work, 'package.json'), '{"type":"module"}\n', 'utf8')

    const effectsRoot = join(work, 'shaders', 'effects')
    const digestHash = createHash('sha256')
    for (const full of walkFiles(effectsRoot)) {
      const rel = relative(effectsRoot, full).replace(/\\/g, '/')
      const raw = readFileSync(full)
      digestHash.update(`${rel}\0${raw.length}\0${sha256Hex(raw)}\n`)
    }
    const contentDigest = digestHash.digest('hex')

    const effects = {}
    const shaders = {}
    for (const ns of NAMESPACES) {
      const nsDir = join(effectsRoot, ns)
      if (!existsSync(nsDir)) continue
      for (const dirName of readdirSync(nsDir).sort()) {
        const effDir = join(nsDir, dirName)
        if (!statSync(effDir).isDirectory()) continue
        const defPath = join(effDir, 'definition.js')
        if (!existsSync(defPath)) continue
        const mod = await import(pathToFileURL(defPath).href)
        const Def = mod.default
        const inst = typeof Def === 'function' ? new Def() : Def
        const def = projectDefinition(inst, ns, dirName)
        const opKey = `${def.namespace}.${def.func}`
        effects[opKey] = def

        const glslDir = join(effDir, 'glsl')
        if (existsSync(glslDir)) {
          for (const fname of readdirSync(glslDir).sort()) {
            if (!fname.endsWith('.glsl') && !fname.endsWith('.frag') && !fname.endsWith('.vert')) continue
            const raw = readFileSync(join(glslDir, fname), 'utf8')
            shaders[`${def.namespace}/${def.func}:${fname}`] = raw
          }
        }
      }
    }
    return { effects, shaders, contentDigest }
  } finally {
    rmSync(work, { recursive: true, force: true })
  }
}

async function main () {
  const args = process.argv.slice(2)
  const checkOnly = args.includes('--check')
  let refRepo = null
  const idx = args.indexOf('--ref-repo')
  if (idx >= 0 && args[idx + 1]) refRepo = resolve(args[idx + 1])
  if (!refRepo) {
    refRepo = process.env.NM_REFERENCE_ROOT
      ? resolve(process.env.NM_REFERENCE_ROOT)
      : resolve(REPO_ROOT, '..', 'noisemaker-2.x')
  }

  const catalogPool = {}
  const shaderPool = {}
  const editions = {}

  for (const ed of EDITIONS) {
    const { effects, shaders, contentDigest } = await extractEdition(refRepo, ed.revision)
    const edEffects = {}
    for (const opKey of Object.keys(effects).sort()) {
      const serialized = JSON.stringify(effects[opKey])
      const defKey = sha256Hex(serialized).slice(0, 16)
      if (!(defKey in catalogPool)) catalogPool[defKey] = effects[opKey]
      edEffects[opKey] = defKey
    }
    const edShaders = {}
    for (const sKey of Object.keys(shaders).sort()) {
      const sHash = sha256Hex(shaders[sKey]).slice(0, 16)
      if (!(sHash in shaderPool)) shaderPool[sHash] = shaders[sKey]
      edShaders[sKey] = sHash
    }
    editions[ed.version] = {
      version: ed.version,
      tag: ed.tag,
      revision: ed.revision,
      contentDigest,
      effects: edEffects,
      shaders: edShaders,
    }
  }

  const sortedCatalog = {}
  for (const k of Object.keys(catalogPool).sort()) sortedCatalog[k] = catalogPool[k]
  const sortedShaders = {}
  for (const k of Object.keys(shaderPool).sort()) sortedShaders[k] = shaderPool[k]

  const expected = new Map([
    [join(REPO_ROOT, 'unity', 'com.noisemaker.hlsl', 'Legacy1x.meta'), folderMeta('Legacy1x')],
    [join(OUT_DIR, 'editions.json'), JSON.stringify({ lineMap: LINE_MAP, editions }, null, 2) + '\n'],
    [join(OUT_DIR, 'editions.json.meta'), textAssetMeta('Legacy1x/editions.json')],
    [join(OUT_DIR, 'catalog.json'), JSON.stringify(sortedCatalog) + '\n'],
    [join(OUT_DIR, 'catalog.json.meta'), textAssetMeta('Legacy1x/catalog.json')],
    [join(OUT_DIR, 'shaders.json'), JSON.stringify(sortedShaders) + '\n'],
    [join(OUT_DIR, 'shaders.json.meta'), textAssetMeta('Legacy1x/shaders.json')],
  ])

  if (checkOnly) {
    for (const [filePath, content] of expected) {
      if (!existsSync(filePath)) {
        throw new Error(`Missing legacy 1.x artifact: ${filePath}`)
      }
      if (readFileSync(filePath, 'utf8') !== content) {
        throw new Error(`Drift in legacy 1.x artifact: ${filePath}`)
      }
    }
    console.log(
      `Verified ${Object.keys(editions).length} immutable legacy 1.x editions ` +
      `(${Object.keys(sortedCatalog).length} unique definitions, ${Object.keys(sortedShaders).length} unique shaders)`
    )
    return
  }

  mkdirSync(OUT_DIR, { recursive: true })
  for (const [filePath, content] of expected) {
    writeFileSync(filePath, content, 'utf8')
  }
  console.log(
    `Built ${Object.keys(editions).length} immutable legacy 1.x editions ` +
    `(${Object.keys(sortedCatalog).length} unique definitions, ${Object.keys(sortedShaders).length} unique shaders)`
  )
}

main().catch((err) => {
  console.error(err?.stack || String(err))
  process.exit(1)
})
