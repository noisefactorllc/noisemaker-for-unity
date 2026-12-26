import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { spawnSync } from 'node:child_process'
import test from 'node:test'

const entrypoint = readFileSync(new URL('../../scripts/test', import.meta.url), 'utf8')
const boundary = entrypoint.indexOf('\n# Reference authority:')
assert.ok(boundary > 0, 'test selection must precede reference/toolchain setup')
const selection = entrypoint.slice(0, boundary)
const suiteNames = ['node', 'python', 'contract', 'graph', 'sweep']

function selectedSuites(changed, shardIndex, shardCount) {
  const env = { ...process.env }
  delete env.NM_CHANGED_FILES
  delete env.NM_SHARD_INDEX
  delete env.NM_SHARD_COUNT
  if (changed !== undefined) env.NM_CHANGED_FILES = changed
  if (shardIndex !== undefined) env.NM_SHARD_INDEX = String(shardIndex)
  if (shardCount !== undefined) env.NM_SHARD_COUNT = String(shardCount)
  const result = spawnSync('bash', ['-c', selection + '\nprintf "SELECTED:%s%s%s%s%s\\n" "$WANT_NODE" "$WANT_PYTHON" "$WANT_CONTRACT" "$WANT_GRAPH" "$WANT_SWEEP"\n'], {
    env,
    encoding: 'utf8',
    timeout: 5000
  })
  assert.equal(result.status, 0, result.stderr || result.error?.message)
  const bits = result.stdout.match(/^SELECTED:([01]{5})$/m)?.[1]
  if (bits === undefined) {
    assert.match(result.stdout, /no suite exercises the changed paths/)
    return []
  }
  return suiteNames.filter((_, index) => bits[index] === '1')
}

test('unfiltered selection includes every suite', () => {
  assert.deepEqual(selectedSuites(), suiteNames)
})

test('sharding partitions unfiltered suites with no changed-files value', () => {
  for (const changed of [undefined, '', '  \n\t']) {
    assert.deepEqual(selectedSuites(changed, 0, 2), ['node', 'contract', 'sweep'])
    assert.deepEqual(selectedSuites(changed, 1, 2), ['python', 'graph'])
  }
})

test('parity-summary changes select their Python regression suite', () => {
  assert.deepEqual(selectedSuites('scripts/parity-summary'), ['python'])
})

test('viewer-port changes include the Node suite that imports it', () => {
  assert.deepEqual(selectedSuites('parity/viewer-port.mjs'), ['node', 'python'])
})

test('definition converter changes select its Node regression suite', () => {
  assert.deepEqual(selectedSuites('tools/convert-definitions.mjs'), ['node'])
})

test('effect definition JSON changes include the Node drift gate', () => {
  assert.deepEqual(
    selectedSuites('unity/com.noisemaker.hlsl/Effects/render/loopBegin.json'),
    ['node', 'python', 'contract', 'graph', 'sweep']
  )
})

test('classic effect shader changes include the Node shader regression', () => {
  assert.deepEqual(
    selectedSuites('unity/com.noisemaker.hlsl/Shaders/Effects/classicNoisedeck/colorLab.hlsl'),
    ['node', 'python', 'contract']
  )
  assert.deepEqual(
    selectedSuites('unity/com.noisemaker.hlsl/Shaders/Effects/filter/halftone.hlsl'),
    ['node', 'python', 'contract']
  )
})

test('entrypoint changes select the graph and sweep suites that use its authority pin', () => {
  assert.deepEqual(selectedSuites('scripts/test'), ['node', 'graph', 'sweep'])
})

test('shards partition only suites exercised by changed paths', () => {
  const changed = 'parity/viewer-port.mjs\nscripts/parity-summary'
  assert.deepEqual(selectedSuites(changed, 0, 2), ['node'])
  assert.deepEqual(selectedSuites(changed, 1, 2), ['python'])
  assert.deepEqual(selectedSuites('scripts/parity-summary', 0, 2), [])
  assert.deepEqual(selectedSuites('parity/programs/param-sweep/x.dsl', 0, 2), ['sweep'])
})
