import test from 'node:test'
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { mkdtempSync, mkdirSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { normalizeGraph } from '../../tools/export-graph.mjs'

const __dirname = dirname(fileURLToPath(import.meta.url))
const SCRIPT = join(__dirname, '..', '..', 'tools', 'export-graph.mjs')

function makeFixture () {
  const root = mkdtempSync(join(tmpdir(), 'unity-export-graph-'))
  const refRoot = join(root, 'ref')
  const srcDir = join(refRoot, 'shaders', 'src')
  const langDir = join(srcDir, 'lang')
  const pointsDir = join(refRoot, 'shaders', 'effects', 'points', 'life')
  const filterDir = join(refRoot, 'shaders', 'effects', 'filter', 'lighting')
  const legacyDir = join(refRoot, 'shaders', 'effects', 'filter', 'oldFx')
  const visibleDeprecatedDir = join(refRoot, 'shaders', 'effects', 'filter', 'visibleDeprecatedFx')
  mkdirSync(langDir, { recursive: true })
  mkdirSync(pointsDir, { recursive: true })
  mkdirSync(filterDir, { recursive: true })
  mkdirSync(legacyDir, { recursive: true })
  mkdirSync(visibleDeprecatedDir, { recursive: true })
  writeFileSync(join(refRoot, 'package.json'), '{"type":"module"}\n')

  writeFileSync(
    join(langDir, 'paramAliases.js'),
    `export const registeredParamAliases = []
export function registerParamAliases (opName, aliases) {
  registeredParamAliases.push({ opName, aliases })
}
`
  )
  writeFileSync(
    join(langDir, 'effectAliases.js'),
    `export const registeredEffectAliases = []
export function registerEffectAlias (oldOpName, newName) {
  registeredEffectAliases.push({ oldOpName, newName })
}
`
  )
  writeFileSync(
    join(srcDir, 'index.js'),
    `import { registeredParamAliases } from './lang/paramAliases.js'
import { registeredEffectAliases } from './lang/effectAliases.js'

const ops = new Map()
const effects = new Map()
const starterOps = new Set()
export const stdEnums = {}
export async function mergeIntoEnums () {}
export function registerStarterOps (names = []) {
  if (!Array.isArray(names)) return
  for (const name of names) {
    if (typeof name === 'string' && name) starterOps.add(name)
  }
}
export function sanitizeEnumName (s) { return s }
export function registerEffect (key, inst) { effects.set(key, inst) }
export function registerOp (key, spec) { ops.set(key, spec) }
export function compileGraph (dsl) {
  const lines = dsl.split('\\n').map(l => l.trim()).filter(l => l && !l.startsWith('search '))
  for (const line of lines) {
    const m = /^([A-Za-z_][A-Za-z0-9_.]*)\\(/.exec(line)
    if (m && !line.includes('.write(') && !line.includes('.write3d(') && !line.startsWith('render(')) {
      const head = m[1]
      const diagnostics = []
      if (starterOps.has(head)) {
        diagnostics.push({ code: 'S006', message: "Starter chain missing write() call: '" + head + "'" })
      }
      diagnostics.push({ code: 'S001', message: "Chain must have explicit write() or write3d() target: '" + head + "'" })
      const err = new Error(JSON.stringify({ code: 'ERR_COMPILATION_FAILED', diagnostics }))
      err.code = 'ERR_COMPILATION_FAILED'
      err.diagnostics = diagnostics
      throw err
    }
  }
  return {
    id: 'probe',
    source: dsl,
    renderSurface: 'o0',
    passes: [{
      id: 'node_0_pass_0',
      effectNamespace: 'points',
      effectFunc: 'life',
      program: 'node_0_main',
      inputs: {},
      outputs: { fragColor: 'outputTex' },
      uniforms: {
        lifeArgs: ops.get('points.life')?.args ?? [],
        paramAliases: registeredParamAliases,
        effectAliases: registeredEffectAliases,
        starterOps: [...starterOps]
      },
      uniformSpecs: {}
    }],
    allocations: {},
    textures: new Map(),
    programs: {}
  }
}
`
  )

  writeFileSync(
    join(pointsDir, 'definition.js'),
    `export default {
  name: 'Life',
  namespace: 'points',
  func: 'life',
  globals: {
    matrixSeed: { type: 'int', default: 42, min: 0, max: 1000, uniform: 'matrixSeed', inheritsSeed: true },
    friction: { type: 'float', default: 0.1, min: 0, max: 1, uniform: 'friction' }
  },
  passes: [{ name: 'main', program: 'main', inputs: {}, outputs: { fragColor: 'outputTex' } }]
}
`
  )
  writeFileSync(
    join(filterDir, 'definition.js'),
    `export default {
  name: 'Lighting',
  namespace: 'filter',
  func: 'lighting',
  paramAliases: { heightMap: 'heightTex' },
  globals: {
    heightTex: { type: 'surface', default: 'none' }
  },
  passes: [{ name: 'main', program: 'main', inputs: { inputTex: 'inputTex', heightMap: 'heightTex' }, outputs: { fragColor: 'outputTex' } }]
}
`
  )
  writeFileSync(
    join(legacyDir, 'definition.js'),
    `export default {
  name: 'OldFx',
  namespace: 'filter',
  func: 'oldFx',
  hidden: true,
  deprecatedBy: 'newFx',
  globals: {},
  passes: [{ name: 'main', program: 'main', inputs: { inputTex: 'inputTex' }, outputs: { fragColor: 'outputTex' } }]
}
`
  )
  writeFileSync(
    join(visibleDeprecatedDir, 'definition.js'),
    `export default {
  name: 'VisibleDeprecatedFx',
  namespace: 'filter',
  func: 'visibleDeprecatedFx',
  hidden: false,
  deprecatedBy: 'newFx',
  globals: {},
  passes: [{ name: 'main', program: 'main', inputs: { inputTex: 'inputTex' }, outputs: { fragColor: 'outputTex' } }]
}
`
  )

  return { root, refRoot }
}

test('export-graph forwards inheritsSeed and registers param and deprecated effect aliases', () => {
  const { root, refRoot } = makeFixture()
  try {
    const res = spawnSync(process.execPath, [SCRIPT, 'search points\nlife().write(o0)\nrender(o0)'], {
      env: { ...process.env, NM_REFERENCE_ROOT: refRoot },
      encoding: 'utf8',
      timeout: 15000
    })
    assert.equal(res.status, 0, res.stderr || res.error?.message)
    const graph = JSON.parse(res.stdout)
    const uniforms = graph.passes[0].uniforms
    const matrixSeedArg = uniforms.lifeArgs.find(a => a.name === 'matrixSeed')
    const frictionArg = uniforms.lifeArgs.find(a => a.name === 'friction')
    assert.equal(matrixSeedArg?.inheritsSeed, true, 'inheritsSeed must be forwarded on registerOp args')
    assert.equal(Object.prototype.hasOwnProperty.call(frictionArg, 'inheritsSeed'), false)
    assert.deepEqual(uniforms.paramAliases, [
      { opName: 'filter.lighting', aliases: { heightMap: 'heightTex' } }
    ])
    assert.deepEqual(uniforms.effectAliases, [
      { oldOpName: 'filter.oldFx', newName: 'newFx' }
    ])
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

test('export-graph registers bare and qualified starter names and reports S006 on unwritten bare starters', () => {
  const { root, refRoot } = makeFixture()
  try {
    const written = spawnSync(process.execPath, [SCRIPT, 'search points\nlife().write(o0)\nrender(o0)'], {
      env: { ...process.env, NM_REFERENCE_ROOT: refRoot },
      encoding: 'utf8',
      timeout: 15000
    })
    assert.equal(written.status, 0, written.stderr || written.error?.message)
    const graph = JSON.parse(written.stdout)
    const starters = new Set(graph.passes[0].uniforms.starterOps)
    assert.ok(starters.has('points.life'), 'qualified starter op name must be registered')
    assert.ok(starters.has('life'), 'bare starter op name must be registered')
    assert.equal(starters.has('filter.lighting'), false, 'non-starter qualified name must not be registered')
    assert.equal(starters.has('lighting'), false, 'non-starter bare name must not be registered')

    const unwrittenBare = spawnSync(process.execPath, [SCRIPT, 'search points\nlife()'], {
      env: { ...process.env, NM_REFERENCE_ROOT: refRoot },
      encoding: 'utf8',
      timeout: 15000
    })
    assert.notEqual(unwrittenBare.status, 0)
    assert.match(unwrittenBare.stderr, /"code":"S006"/, 'unwritten bare starter must report S006')

    const unwrittenNonStarter = spawnSync(process.execPath, [SCRIPT, 'search filter\nlighting()'], {
      env: { ...process.env, NM_REFERENCE_ROOT: refRoot },
      encoding: 'utf8',
      timeout: 15000
    })
    assert.notEqual(unwrittenNonStarter.status, 0)
    assert.doesNotMatch(unwrittenNonStarter.stderr, /"code":"S006"/, 'unwritten non-starter must not report S006')
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

test('normalizeGraph emits declared camera and omits default camera', () => {
  const base = {
    id: 'cam-test',
    source: 'search synth\nnoise().write(o0)\nrender(o0)',
    renderSurface: 'o0',
    passes: [],
    allocations: {},
    textures: new Map(),
    programs: {}
  }

  const withDefault = normalizeGraph({
    ...base,
    camera: {
      source: 'default',
      fields: { pos: [0, 0, 5], target: [0, 0, 0], up: [0, 1, 0], fov: 60, height: 2, near: 0.1, far: 1000 },
      bound: []
    }
  })
  assert.equal(Object.prototype.hasOwnProperty.call(withDefault, 'camera'), false)

  const declaredCamera = {
    source: 'statement',
    fields: {
      pos: [{ type: 'Oscillator', oscType: 0, min: 0, max: 1, speed: 1, offset: 0, seed: 1 }, 0, 2],
      target: [0, 0, 0],
      up: [0, 1, 0],
      fov: { type: 'Midi', channel: 1, mode: 5, cc: 7, min: 0, max: 1, sensitivity: 1 },
      height: { type: 'Audio', band: 0, min: 0, max: 1 },
      near: 0.1,
      far: 1000
    },
    bound: ['pos', 'fov', 'height']
  }
  const withDeclared = normalizeGraph({ ...base, camera: declaredCamera })
  assert.deepEqual(withDeclared.camera, declaredCamera)
})

test('normalizeGraph emits scoped pass.viewport on effect passes and skips empty/blit viewports', () => {
  const normalized = normalizeGraph({
    id: 'vp-test',
    source: 'search synth3d, render\nnoise3d().render3d().write(o0)\nrender(o0)',
    renderSurface: 'o0',
    passes: [
      {
        id: 'node_0_pass_0',
        effectNamespace: 'synth3d',
        effectFunc: 'noise3d',
        program: 'node_0_precompute',
        inputs: {},
        outputs: { color: 'node_0_volumeCache' },
        uniforms: { volumeSize: 32, volumeSize_chain_0: 32 },
        uniformSpecs: {},
        viewport: {
          width: { param: 'volumeSize', default: 64 },
          height: { param: 'volumeSize', power: 2, default: 4096 }
        },
        scopedParams: { volumeSize: 'volumeSize_chain_0' },
        effectKey: 'synth3d.noise3d',
        nodeId: 'node_0'
      },
      {
        id: 'node_1_pass_0',
        effectNamespace: 'filter',
        effectFunc: 'custom',
        program: 'node_1_main',
        inputs: {},
        outputs: { fragColor: 't1' },
        uniforms: {},
        uniformSpecs: {},
        viewport: { x: 0, y: 8, w: { screenDivide: 'tile', default: 2 }, h: '50%' },
        scopedParams: { tile: 'tile_chain_0' },
        effectKey: 'filter.custom',
        nodeId: 'node_1'
      },
      {
        id: 'node_2_pass_0',
        effectNamespace: 'filter',
        effectFunc: 'emptyVp',
        program: 'node_2_main',
        inputs: {},
        outputs: { fragColor: 't2' },
        uniforms: {},
        uniformSpecs: {},
        viewport: { x: null },
        effectKey: 'filter.emptyVp',
        nodeId: 'node_2'
      },
      {
        id: 'blit_0',
        type: 'blit',
        program: 'blit',
        inputs: { src: 't2' },
        outputs: { color: 'global_o0' },
        viewport: { width: 16, height: 16 }
      }
    ],
    allocations: {},
    textures: new Map(),
    programs: {}
  })

  assert.deepEqual(normalized.passes[0].viewport, {
    width: { param: 'volumeSize_chain_0', default: 64 },
    height: { param: 'volumeSize_chain_0', power: 2, default: 4096 }
  })
  const keys0 = Object.keys(normalized.passes[0])
  assert.ok(keys0.indexOf('viewport') < keys0.indexOf('effectKey'), 'viewport precedes effectKey')
  assert.deepEqual(normalized.passes[1].viewport, {
    x: 0,
    y: 8,
    width: { screenDivide: 'tile_chain_0', default: 2 },
    height: '50%'
  })
  assert.equal(Object.prototype.hasOwnProperty.call(normalized.passes[2], 'viewport'), false)
  assert.equal(Object.prototype.hasOwnProperty.call(normalized.passes[3], 'viewport'), false)
})
