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
