import test from 'node:test'
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { existsSync, mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const __dirname = dirname(fileURLToPath(import.meta.url))
const SCRIPT = join(__dirname, '..', '..', 'tools', 'convert-definitions.mjs')

function makeFixture (passExtras = null) {
  const root = mkdtempSync(join(tmpdir(), 'nm-convert-defs-test-'))
  const refRoot = join(root, 'ref')
  const outDir = join(root, 'out')
  const effectDir = join(refRoot, 'shaders', 'effects', 'synth', 'probeFx')
  mkdirSync(effectDir, { recursive: true })
  mkdirSync(outDir, { recursive: true })
  const pass = { name: 'main', program: 'main', inputs: {}, outputs: { fragColor: 'outputTex' } }
  if (passExtras !== null) Object.assign(pass, passExtras)
  writeFileSync(
    join(refRoot, 'shaders', 'effects', 'manifest.json'),
    JSON.stringify({ 'synth/probeFx': { starter: true } }, null, 2)
  )
  writeFileSync(
    join(effectDir, 'definition.js'),
    `export default ${JSON.stringify({
  name: 'probeFx',
  namespace: 'synth',
  func: 'probeFx',
  globals: {},
  passes: [pass]
}, null, 2)}\n`
  )
  return { root, refRoot, outDir }
}

function runConverter (args, fixture, envOverrides = {}) {
  return spawnSync(process.execPath, [SCRIPT, ...args], {
    env: {
      ...process.env,
      NM_REFERENCE_ROOT: fixture.refRoot,
      NM_OUT_DIR: fixture.outDir,
      ...envOverrides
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

test('convert-definitions rejects unknown flags before loading manifest', () => {
  const fixture = makeFixture()
  try {
    const missingRef = join(fixture.root, 'missing-ref')
    const result = runConverter(['--bogus'], fixture, { NM_REFERENCE_ROOT: missingRef })
    assert.notEqual(result.status, 0)
    assert.match(result.stderr, /unknown flag '--bogus'/i, result.stderr)
    assert.doesNotMatch(result.stderr, /cannot read manifest/i, result.stderr)
  } finally {
    rmSync(fixture.root, { recursive: true, force: true })
  }
})

test('convert-definitions rejects unexpected extra positional arguments without writing files', () => {
  const fixture = makeFixture()
  try {
    const result = runConverter(['synth/probeFx', 'synth/otherFx'], fixture)
    assert.notEqual(result.status, 0, 'extra positional must exit nonzero')
    assert.match(result.stderr, /unexpected extra argument/i, result.stderr)
    assert.equal(existsSync(join(fixture.outDir, 'synth', 'probeFx.json')), false)
  } finally {
    rmSync(fixture.root, { recursive: true, force: true })
  }
})

test('convert-definitions keeps pass viewport and samplerTypes keys', () => {
  const viewport = {
    width: { param: 'volumeSize', default: 32 },
    height: { param: 'volumeSize', power: 2, default: 1024 }
  }
  const samplerTypes = { sourceTex: 'volume' }
  const fixture = makeFixture({ viewport, samplerTypes })
  try {
    const result = runConverter(['synth/probeFx'], fixture)
    assert.equal(result.status, 0, result.stderr)
    const outPath = join(fixture.outDir, 'synth', 'probeFx.json')
    const parsed = JSON.parse(readFileSync(outPath, 'utf8'))
    assert.deepEqual(parsed.passes[0].viewport, viewport)
    assert.deepEqual(parsed.passes[0].samplerTypes, samplerTypes)
  } finally {
    rmSync(fixture.root, { recursive: true, force: true })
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
