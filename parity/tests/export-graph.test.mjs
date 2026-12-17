import test from 'node:test'
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { mkdtempSync, mkdirSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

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
export const stdEnums = {}
export async function mergeIntoEnums () {}
export function registerStarterOps () {}
export function sanitizeEnumName (s) { return s }
export function registerEffect (key, inst) { effects.set(key, inst) }
export function registerOp (key, spec) { ops.set(key, spec) }
export function compileGraph (dsl) {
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
        effectAliases: registeredEffectAliases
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
