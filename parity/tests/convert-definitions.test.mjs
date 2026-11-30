import test from 'node:test'
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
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
