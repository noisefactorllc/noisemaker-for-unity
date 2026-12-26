import test from 'node:test'
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync, statSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, relative, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const __dirname = dirname(fileURLToPath(import.meta.url))
const REPO_ROOT = resolve(__dirname, '..', '..')
const CONVERTER = join(REPO_ROOT, 'tools', 'convert-definitions.mjs')
const STORED_DIR = join(REPO_ROOT, 'unity', 'com.noisemaker.hlsl', 'Effects')

function resolveReferenceRoot () {
  if (process.env.NM_REFERENCE_ROOT) {
    const refRoot = resolve(process.env.NM_REFERENCE_ROOT)
    assert.ok(
      existsSync(join(refRoot, 'shaders', 'effects', 'manifest.json')),
      `NM_REFERENCE_ROOT (${refRoot}) is missing shaders/effects/manifest.json`
    )
    return refRoot
  }
  const sibling = resolve(REPO_ROOT, '..', 'noisemaker')
  assert.ok(
    existsSync(join(sibling, 'shaders', 'effects', 'manifest.json')),
    `Set NM_REFERENCE_ROOT to the pinned noisemaker checkout (sibling ${sibling} not found)`
  )
  return sibling
}

function listJsonFiles (rootDir) {
  const out = []
  for (const ns of readdirSync(rootDir).sort()) {
    const nsPath = join(rootDir, ns)
    if (ns.startsWith('.') || !statSync(nsPath).isDirectory()) continue
    for (const entry of readdirSync(nsPath).sort()) {
      if (!entry.endsWith('.json')) continue
      const fullPath = join(nsPath, entry)
      if (statSync(fullPath).isFile()) {
        out.push(relative(rootDir, fullPath).replace(/\\/g, '/'))
      }
    }
  }
  return out
}

function diffKeys (storedJson, generatedJson) {
  const a = JSON.parse(storedJson)
  const b = JSON.parse(generatedJson)
  const keys = new Set([...Object.keys(a), ...Object.keys(b)])
  const changed = []
  for (const k of [...keys].sort()) {
    if (JSON.stringify(a[k]) !== JSON.stringify(b[k])) changed.push(k)
  }
  return changed
}

test('stored effect definitions match tools/convert-definitions.mjs output against pinned reference', () => {
  const refRoot = resolveReferenceRoot()
  const genDir = mkdtempSync(join(tmpdir(), 'unity-defs-drift-'))
  try {
    const result = spawnSync(process.execPath, [CONVERTER], {
      env: { ...process.env, NM_REFERENCE_ROOT: refRoot, NM_OUT_DIR: genDir },
      encoding: 'utf8',
      timeout: 30000
    })
    assert.equal(result.status, 0, result.stderr || result.error?.message)

    const storedFiles = listJsonFiles(STORED_DIR)
    assert.ok(storedFiles.length > 0, `no stored effect definitions found in ${STORED_DIR}`)

    const missing = []
    const drifted = []
    for (const rel of storedFiles) {
      const genPath = join(genDir, rel)
      if (!existsSync(genPath)) {
        missing.push(rel)
        continue
      }
      const storedText = readFileSync(join(STORED_DIR, rel), 'utf8')
      const genText = readFileSync(genPath, 'utf8')
      if (storedText !== genText) {
        const keys = diffKeys(storedText, genText)
        drifted.push(`${rel} (${keys.length ? keys.join(', ') : 'formatting'})`)
      }
    }

    assert.deepEqual(missing, [], `stored definitions missing from pinned reference: ${missing.join(', ')}`)
    assert.equal(
      drifted.length,
      0,
      `effect definition drift detected (${drifted.length} of ${storedFiles.length} stored files differ from tools/convert-definitions.mjs): ${drifted.slice(0, 10).join('; ')}${drifted.length > 10 ? '; ...' : ''}`
    )
  } finally {
    rmSync(genDir, { recursive: true, force: true })
  }
})

test('stored effect definitions carry required cooperatingGroups, paramAliases, starter, and normalized tile schema', () => {
  const readDef = rel => JSON.parse(readFileSync(join(STORED_DIR, rel), 'utf8'))

  const loopBegin = readDef('render/loopBegin.json')
  const loopEnd = readDef('render/loopEnd.json')
  assert.ok(Array.isArray(loopBegin.cooperatingGroups) && loopBegin.cooperatingGroups.length > 0)
  assert.equal(loopBegin.cooperatingGroups[0].role, 'reader')
  assert.ok(Array.isArray(loopEnd.cooperatingGroups) && loopEnd.cooperatingGroups.length > 0)
  assert.equal(loopEnd.cooperatingGroups[0].role, 'writer')

  const channelCombine = readDef('mixer/channelCombine.json')
  assert.equal(channelCombine.starter, true)

  assert.equal(readDef('synth/remap.json').paramAliases?.zone1_tex, 'zone1Tex')
  assert.equal(readDef('filter/lighting.json').paramAliases?.heightMap, 'heightTex')
  assert.equal(readDef('mixer/mashup.json').paramAliases?.layer2_tex, 'layer2Tex')
  assert.equal(readDef('filter/parallax.json').paramAliases?.heightMap, 'heightTex')
  assert.equal(readDef('synth3d/cellularAutomata3d.json').paramAliases?.geoSource, 'seedGeo')
  assert.equal(readDef('synth3d/reactionDiffusion3d.json').paramAliases?.geoSource, 'seedGeo')

  for (const rel of listJsonFiles(STORED_DIR).filter(f => f.startsWith('tiles/'))) {
    const def = readDef(rel)
    assert.equal(Object.prototype.hasOwnProperty.call(def, 'format'), false, `${rel} must not retain raw portable format key`)
    assert.equal(Object.prototype.hasOwnProperty.call(def, 'version'), false, `${rel} must not retain raw portable version key`)
    assert.deepEqual(def.textures, {}, `${rel} must carry normalized textures object`)
  }
})
