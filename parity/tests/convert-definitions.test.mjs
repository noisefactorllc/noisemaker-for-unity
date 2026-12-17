import test from 'node:test'
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { existsSync, mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

test('converter preserves pass viewport and samplerTypes when declared', () => {
  const root = mkdtempSync(join(tmpdir(), 'unity-convert-pass-'))
  try {
    const effects = join(root, 'shaders', 'effects')
    const effectDir = join(effects, 'synth3d', 'vpProbe')
    const output = join(root, 'out')
    mkdirSync(effectDir, { recursive: true })
    writeFileSync(join(root, 'package.json'), '{"type":"module"}\n')
    writeFileSync(join(effects, 'manifest.json'), '{"synth3d/vpProbe":{"starter":false}}\n')
    writeFileSync(join(effectDir, 'definition.js'), `export default {
      name: 'vpProbe', namespace: 'synth3d', func: 'vpProbe',
      passes: [{ name: 'main', program: 'main', inputs: {}, outputs: { fragColor: 'outputTex' },
        viewport: { width: 32, height: 1024 }, samplerTypes: { source: 'nearest' } }]
    }\n`)

    const converter = fileURLToPath(new URL('../../tools/convert-definitions.mjs', import.meta.url))
    const result = spawnSync(process.execPath, [converter, 'synth3d/vpProbe'], {
      env: { ...process.env, NM_REFERENCE_ROOT: root, NM_OUT_DIR: output },
      encoding: 'utf8'
    })
    assert.equal(result.status, 0, result.stderr || result.error?.message)
    const converted = JSON.parse(readFileSync(join(output, 'synth3d', 'vpProbe.json'), 'utf8'))
    assert.deepEqual(converted.passes[0].viewport, { width: 32, height: 1024 })
    assert.deepEqual(converted.passes[0].samplerTypes, { source: 'nearest' })
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

const __dirname = dirname(fileURLToPath(import.meta.url))
const SCRIPT = join(__dirname, '..', '..', 'tools', 'convert-definitions.mjs')

function makeFixture () {
  const root = mkdtempSync(join(tmpdir(), 'nm-convert-defs-test-'))
  const refRoot = join(root, 'ref')
  const outDir = join(root, 'out')
  const effectDir = join(refRoot, 'shaders', 'effects', 'synth', 'probeFx')
  mkdirSync(effectDir, { recursive: true })
  mkdirSync(outDir, { recursive: true })
  writeFileSync(
    join(refRoot, 'shaders', 'effects', 'manifest.json'),
    JSON.stringify({ 'synth/probeFx': { starter: true } }, null, 2)
  )
  writeFileSync(
    join(effectDir, 'definition.js'),
    `export default {
  name: 'probeFx',
  namespace: 'synth',
  func: 'probeFx',
  globals: {},
  passes: [{ name: 'main', program: 'main', inputs: {}, outputs: { fragColor: 'outputTex' } }]
}
`
  )
  return { root, refRoot, outDir }
}

function runConverter (args, fixture) {
  return spawnSync(process.execPath, [SCRIPT, ...args], {
    env: {
      ...process.env,
      NM_REFERENCE_ROOT: fixture.refRoot,
      NM_OUT_DIR: fixture.outDir
    },
    encoding: 'utf8',
    timeout: 10000
  })
}

test('convert-definitions rejects unknown CLI flags without writing files', () => {
  for (const args of [['--help'], ['--bogus'], ['-h'], ['--dry-run', '--unknown']]) {
    const fixture = makeFixture()
    try {
      const result = runConverter(args, fixture)
      assert.notEqual(result.status, 0, `${args.join(' ')} must exit nonzero`)
      assert.match(result.stderr, /unknown|unrecognized/i, `${args.join(' ')} stderr: ${result.stderr}`)
      assert.equal(
        existsSync(join(fixture.outDir, 'synth', 'probeFx.json')),
        false,
        `${args.join(' ')} must not write output files`
      )
    } finally {
      rmSync(fixture.root, { recursive: true, force: true })
    }
  }
})

test('convert-definitions keeps --dry-run and <ns>/<name> filter behavior', () => {
  const fixture = makeFixture()
  try {
    const dryRun = runConverter(['--dry-run'], fixture)
    assert.equal(dryRun.status, 0, dryRun.stderr)
    assert.equal(existsSync(join(fixture.outDir, 'synth', 'probeFx.json')), false)

    const filtered = runConverter(['synth/probeFx'], fixture)
    assert.equal(filtered.status, 0, filtered.stderr)
    const outPath = join(fixture.outDir, 'synth', 'probeFx.json')
    assert.equal(existsSync(outPath), true)
    const parsed = JSON.parse(readFileSync(outPath, 'utf8'))
    assert.equal(parsed.func, 'probeFx')
    assert.equal(parsed.starter, true)
  } finally {
    rmSync(fixture.root, { recursive: true, force: true })
  }
})

test('convert-definitions reads Portable Effect v2 definition.json with object-keyed passes and 2.x metadata', () => {
  const root = mkdtempSync(join(tmpdir(), 'unity-convert-portable-'))
  try {
    const refRoot = join(root, 'ref')
    const outDir = join(root, 'out')
    const effectDir = join(refRoot, 'shaders', 'effects', 'synth', 'portableFx')
    mkdirSync(effectDir, { recursive: true })
    mkdirSync(outDir, { recursive: true })
    writeFileSync(
      join(refRoot, 'shaders', 'effects', 'manifest.json'),
      JSON.stringify({ 'synth/portableFx': { starter: true } }, null, 2)
    )
    writeFileSync(
      join(effectDir, 'definition.json'),
      JSON.stringify({
        format: 'noisemaker-portable-effect',
        version: 2,
        name: 'portableFx',
        namespace: 'synth',
        func: 'portableFx',
        tiling: 'periodic',
        tilingReason: 'periodic lattice',
        samplingRadius: 0,
        loopLevel: 'exact',
        displayOrder: 5,
        paramAliases: { oldScale: 'scale' },
        cooperatingGroups: [{ group: 'demo', role: 'owner', resources: { global_s: 'read-write' } }],
        globals: { scale: { type: 'int', default: 4, min: 1, max: 16, displayOrder: 1 } },
        passes: { main: { program: 'main', inputs: {}, outputs: { fragColor: 'outputTex' } } }
      }, null, 2)
    )
    const ok = runConverter(['synth/portableFx'], { refRoot, outDir })
    assert.equal(ok.status, 0, ok.stderr)
    const converted = JSON.parse(readFileSync(join(outDir, 'synth', 'portableFx.json'), 'utf8'))
    assert.equal(converted.tiling, 'periodic')
    assert.equal(converted.loopLevel, 'exact')
    assert.deepEqual(converted.paramAliases, { oldScale: 'scale' })
    assert.equal(converted.passes.length, 1)
    assert.equal(converted.passes[0].name, 'main')
    assert.equal(converted.cooperatingGroups.length, 1)

    // Unsupported Portable Effect version fails closed without writing
    writeFileSync(
      join(effectDir, 'definition.json'),
      JSON.stringify({ format: 'noisemaker-portable-effect', version: 3, name: 'portableFx', namespace: 'synth', func: 'portableFx', passes: {} })
    )
    const bad = runConverter(['synth/portableFx'], { refRoot, outDir })
    assert.notEqual(bad.status, 0, 'unsupported portable version must fail closed')
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

test('convert-definitions normalizes catalog Portable Effect v2 with portable/definition.js and effect-validator.js', () => {
  const root = mkdtempSync(join(tmpdir(), 'unity-convert-catalog-v2-'))
  try {
    const refRoot = join(root, 'ref')
    const outDir = join(root, 'out')
    const effectDir = join(refRoot, 'shaders', 'effects', 'synth', 'catalogFx')
    const portableDir = join(refRoot, 'shaders', 'src', 'portable')
    const runtimeDir = join(refRoot, 'shaders', 'src', 'runtime')
    mkdirSync(effectDir, { recursive: true })
    mkdirSync(portableDir, { recursive: true })
    mkdirSync(runtimeDir, { recursive: true })
    mkdirSync(outDir, { recursive: true })
    writeFileSync(join(refRoot, 'package.json'), '{"type":"module"}\n')
    writeFileSync(
      join(refRoot, 'shaders', 'effects', 'manifest.json'),
      JSON.stringify({ 'synth/catalogFx': { starter: true } }, null, 2)
    )
    // Mirror upstream normalizePortableDefinition: rejects paramAliases, strips format/version, normalizes passes map.
    writeFileSync(
      join(portableDir, 'definition.js'),
      `export function normalizePortableDefinition (raw) {
  if (Object.prototype.hasOwnProperty.call(raw, 'paramAliases')) {
    return { definition: null, diagnostics: [{ message: "unknown field 'paramAliases'" }] }
  }
  if (raw.badField !== undefined) {
    return { definition: null, diagnostics: [{ message: "unknown field 'badField'" }] }
  }
  const { format: _f, version: _v, ...rest } = raw
  const passes = Array.isArray(rest.passes)
    ? rest.passes
    : Object.entries(rest.passes || {}).map(([name, pass]) => ({ name, ...pass }))
  return { definition: { ...rest, passes }, diagnostics: [] }
}
`
    )
    // Mirror upstream validateEffectDefinition: rejects catalog-only keys capabilities/includes/starter and envelope keys.
    writeFileSync(
      join(runtimeDir, 'effect-validator.js'),
      `export function validateEffectDefinition (def) {
  const errors = []
  for (const forbidden of ['format', 'version', 'capabilities', 'includes', 'starter']) {
    if (Object.prototype.hasOwnProperty.call(def, forbidden)) {
      errors.push('unexpected key ' + forbidden)
    }
  }
  if (!Array.isArray(def.passes)) errors.push('passes must be an array')
  return errors
}
`
    )
    writeFileSync(
      join(effectDir, 'definition.json'),
      JSON.stringify({
        format: 'noisemaker-portable-effect',
        version: 2,
        name: 'catalogFx',
        namespace: 'synth',
        func: 'catalogFx',
        starter: true,
        includes: ['shared/noise'],
        capabilities: [{ id: 'noisemaker/program-camera', version: 1 }],
        paramAliases: { legacyAmt: 'amount' },
        tiling: 'periodic',
        loopLevel: 'exact',
        globals: { amount: { type: 'float', default: 0.5, min: 0, max: 1, uniform: 'amount' } },
        passes: { main: { program: 'main', inputs: {}, outputs: { fragColor: 'outputTex' } } }
      }, null, 2)
    )

    const ok = runConverter(['synth/catalogFx'], { refRoot, outDir })
    assert.equal(ok.status, 0, ok.stderr)
    const converted = JSON.parse(readFileSync(join(outDir, 'synth', 'catalogFx.json'), 'utf8'))
    assert.equal(converted.func, 'catalogFx')
    assert.equal(converted.starter, true)
    assert.deepEqual(converted.paramAliases, { legacyAmt: 'amount' })
    assert.equal(converted.tiling, 'periodic')
    assert.equal(converted.loopLevel, 'exact')
    assert.equal(converted.passes.length, 1)
    assert.equal(converted.passes[0].name, 'main')

    // Diagnostics from normalizePortableDefinition must fail closed without writing.
    const outFail = join(root, 'out-fail')
    mkdirSync(outFail, { recursive: true })
    writeFileSync(
      join(effectDir, 'definition.json'),
      JSON.stringify({
        format: 'noisemaker-portable-effect',
        version: 2,
        name: 'catalogFx',
        namespace: 'synth',
        func: 'catalogFx',
        badField: true,
        passes: { main: { program: 'main', inputs: {}, outputs: { fragColor: 'outputTex' } } }
      }, null, 2)
    )
    const bad = runConverter(['synth/catalogFx'], { refRoot, outDir: outFail })
    assert.notEqual(bad.status, 0, 'normalizePortableDefinition diagnostics must fail closed')
    assert.match(bad.stderr, /badField/)
    assert.equal(existsSync(join(outFail, 'synth', 'catalogFx.json')), false)
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

test('convert-definitions discovers tiles namespace', () => {
  const root = mkdtempSync(join(tmpdir(), 'unity-convert-tiles-'))
  try {
    const refRoot = join(root, 'ref')
    const outDir = join(root, 'out')
    const tilesDir = join(refRoot, 'shaders', 'effects', 'tiles', 'cairoFan')
    mkdirSync(tilesDir, { recursive: true })
    mkdirSync(outDir, { recursive: true })
    writeFileSync(join(refRoot, 'package.json'), '{"type":"module"}\n')
    writeFileSync(
      join(refRoot, 'shaders', 'effects', 'manifest.json'),
      JSON.stringify({ 'tiles/cairoFan': { starter: true } }, null, 2)
    )
    writeFileSync(
      join(tilesDir, 'definition.json'),
      JSON.stringify({
        format: 'noisemaker-portable-effect',
        version: 2,
        name: 'Cairo Fan',
        namespace: 'tiles',
        func: 'cairoFan',
        starter: true,
        globals: { zoom: { type: 'float', default: 1, min: 0.35, max: 3, uniform: 'zoom' } },
        passes: { render: { program: 'tileCairoFan', inputs: {}, outputs: { fragColor: 'outputTex' } } }
      }, null, 2)
    )

    const tilesRes = runConverter(['tiles/cairoFan'], { refRoot, outDir })
    assert.equal(tilesRes.status, 0, tilesRes.stderr)
    const tilesOutPath = join(outDir, 'tiles', 'cairoFan.json')
    assert.equal(existsSync(tilesOutPath), true, 'tiles/cairoFan.json must be written')
    const tilesDef = JSON.parse(readFileSync(tilesOutPath, 'utf8'))
    assert.equal(tilesDef.namespace, 'tiles')
    assert.equal(tilesDef.func, 'cairoFan')
    assert.equal(tilesDef.starter, true)
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

test('convert-definitions projects inheritsSeed on globals', () => {
  const root = mkdtempSync(join(tmpdir(), 'unity-convert-inherits-seed-'))
  try {
    const refRoot = join(root, 'ref')
    const outDir = join(root, 'out')
    const pointsDir = join(refRoot, 'shaders', 'effects', 'points', 'life')
    mkdirSync(pointsDir, { recursive: true })
    mkdirSync(outDir, { recursive: true })
    writeFileSync(join(refRoot, 'package.json'), '{"type":"module"}\n')
    writeFileSync(
      join(refRoot, 'shaders', 'effects', 'manifest.json'),
      JSON.stringify({ 'points/life': { starter: false } }, null, 2)
    )
    writeFileSync(
      join(pointsDir, 'definition.json'),
      JSON.stringify({
        format: 'noisemaker-portable-effect',
        version: 2,
        name: 'Life',
        namespace: 'points',
        func: 'life',
        globals: {
          matrixSeed: { type: 'int', default: 42, uniform: 'matrixSeed', min: 0, max: 1000, inheritsSeed: true }
        },
        passes: {
          matrix: { program: 'matrix', inputs: {}, outputs: { fragColor: 'forceMatrix' } }
        }
      }, null, 2)
    )

    const lifeRes = runConverter(['points/life'], { refRoot, outDir })
    assert.equal(lifeRes.status, 0, lifeRes.stderr)
    const lifeDef = JSON.parse(readFileSync(join(outDir, 'points', 'life.json'), 'utf8'))
    assert.equal(lifeDef.globals.matrixSeed.inheritsSeed, true)
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

test('convert-definitions preserves compute pass fields without injecting empty outputs', () => {
  const root = mkdtempSync(join(tmpdir(), 'unity-convert-compute-'))
  try {
    const refRoot = join(root, 'ref')
    const outDir = join(root, 'out')
    const computeDir = join(refRoot, 'shaders', 'effects', 'synth', 'computeProbe')
    mkdirSync(computeDir, { recursive: true })
    mkdirSync(outDir, { recursive: true })
    writeFileSync(join(refRoot, 'package.json'), '{"type":"module"}\n')
    writeFileSync(
      join(refRoot, 'shaders', 'effects', 'manifest.json'),
      JSON.stringify({ 'synth/computeProbe': { starter: true } }, null, 2)
    )
    writeFileSync(
      join(computeDir, 'definition.js'),
      `export default {
  name: 'computeProbe',
  namespace: 'synth',
  func: 'computeProbe',
  globals: {},
  passes: [{
    name: 'compute',
    program: 'step',
    type: 'compute',
    entryPoint: 'main',
    inputs: {},
    workgroups: [16, 16, 1],
    storageBuffers: { particles: 'global_particles' },
    storageTextures: { outTex: 'outputTex' }
  }]
}
`
    )

    const computeRes = runConverter(['synth/computeProbe'], { refRoot, outDir })
    assert.equal(computeRes.status, 0, computeRes.stderr)
    const computeDef = JSON.parse(readFileSync(join(outDir, 'synth', 'computeProbe.json'), 'utf8'))
    const computePass = computeDef.passes[0]
    assert.equal(computePass.type, 'compute')
    assert.equal(computePass.entryPoint, 'main')
    assert.deepEqual(computePass.workgroups, [16, 16, 1])
    assert.deepEqual(computePass.storageBuffers, { particles: 'global_particles' })
    assert.deepEqual(computePass.storageTextures, { outTex: 'outputTex' })
    assert.equal(Object.prototype.hasOwnProperty.call(computePass, 'outputs'), false)
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})
