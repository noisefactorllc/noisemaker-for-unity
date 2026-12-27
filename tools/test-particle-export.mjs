import test from 'node:test'
import assert from 'node:assert/strict'
import { normalizeGraph } from './export-graph.mjs'

// Particle scatter passes (points/billboards) are the only passes whose draw
// metadata decides what geometry the runtime submits. normalizeGraph must carry
// drawMode/count/countUniform/drawBuffers through verbatim (reference/04 §"Pass",
// docs/GRAPH-JSON-SCHEMA.md "optional execution modifiers") and must keep the
// particle state targets labelled `global_xyz`/`global_vel` plus the per-node
// scoped uniform keys, or the C# port draws the wrong thing at the wrong size.

function graphOf (passes) {
  return normalizeGraph({
    id: 'particle-test',
    source: 'search points, render\nphysarum().write(o0)\nrender(o0)',
    renderSurface: 'o0',
    passes,
    allocations: {},
    textures: new Map(),
    programs: {}
  })
}

const agentPass = {
  id: 'node_0_pass_0',
  program: 'node_0_agent',
  effectNamespace: 'points',
  effectFunc: 'physarum',
  effectKey: 'points.physarum',
  nodeId: 'node_0',
  stepIndex: 0,
  inputs: { xyzTex: 'global_xyz', velTex: 'global_vel', inputTex: 'none' },
  outputs: { outXYZ: 'global_xyz', outVel: 'global_vel', outRGBA: 'global_rgba' },
  uniforms: { stateSize: 512, decay: 0.9 },
  drawBuffers: 3,
  scopedParams: { stateSize: 'stateSize_chain_0' }
}

const depositPass = {
  id: 'node_0_pass_1',
  program: 'node_0_deposit',
  effectNamespace: 'points',
  effectFunc: 'physarum',
  effectKey: 'points.physarum',
  nodeId: 'node_0',
  stepIndex: 0,
  inputs: { xyzTex: 'global_xyz', velTex: 'global_vel', rgbaTex: 'global_rgba' },
  outputs: { fragColor: 'global_pheromone' },
  uniforms: { deposit: 0.25 },
  drawMode: 'points',
  count: 262144,
  blend: true,
  scopedParams: { stateSize: 'stateSize_chain_0' }
}

test('normalizeGraph keeps labelled global_xyz/global_vel particle targets', () => {
  const [agent] = graphOf([agentPass]).passes
  assert.equal(agent.inputs.xyzTex, 'global_xyz')
  assert.equal(agent.inputs.velTex, 'global_vel')
  assert.equal(agent.outputs.outXYZ, 'global_xyz')
  assert.equal(agent.outputs.outVel, 'global_vel')
  assert.equal(agent.outputs.outRGBA, 'global_rgba')
  // Global labels stay globals: they are never pooled into a phys_N slot.
  assert.deepEqual(agent.inputs, { xyzTex: 'global_xyz', velTex: 'global_vel', inputTex: 'none' })
})

test('normalizeGraph keeps points drawMode with an explicit 262144 count', () => {
  const [deposit] = graphOf([depositPass]).passes
  assert.equal(deposit.drawMode, 'points')
  assert.equal(deposit.count, 262144)
  assert.equal(deposit.blend, true)
  assert.equal(deposit.passType, 'effect')
  // Count survives as a number, not a stringified mode.
  assert.equal(typeof deposit.count, 'number')
})

test('normalizeGraph preserves scoped keys on particle agent and deposit passes', () => {
  const { passes } = graphOf([agentPass, depositPass])
  assert.deepEqual(passes[0].scopedParams, { stateSize: 'stateSize_chain_0' })
  assert.deepEqual(passes[1].scopedParams, { stateSize: 'stateSize_chain_0' })
  // Scoping is metadata only — the wire key keeps its authored name.
  assert.equal(passes[1].inputs.xyzTex, 'global_xyz')
})

test('normalizeGraph keeps countUniform/drawBuffers and the oracle modifier order', () => {
  const [out] = graphOf([{
    ...depositPass,
    count: 'input',
    countUniform: 'stateSize',
    drawBuffers: 1,
    repeat: 2
  }]).passes
  assert.equal(out.count, 'input')
  assert.equal(out.countUniform, 'stateSize')
  assert.equal(out.drawBuffers, 1)
  assert.equal(out.repeat, 2)
  // Serialized order is the C# writer's contract (drawMode, count, countUniform,
  // drawBuffers, blend, repeat, clear, conditions) — byte-stable diffs depend on it.
  const keys = Object.keys(out)
  const ordered = keys.filter(k =>
    ['drawMode', 'count', 'countUniform', 'drawBuffers', 'blend', 'repeat'].includes(k))
  assert.deepEqual(ordered, ['drawMode', 'count', 'countUniform', 'drawBuffers', 'blend', 'repeat'])
})

test('normalizeGraph omits absent draw metadata and leaves published particle fields alone', () => {
  const { passes } = graphOf([
    depositPass,
    {
      id: 'node_1_pass_0',
      program: 'node_1_passthrough',
      effectNamespace: 'points',
      effectFunc: 'passthrough',
      inputs: { inputTex: 'global_pheromone' },
      outputs: { fragColor: 'node_1_out' },
      uniforms: {},
      count: 0
    }
  ])
  const draw = passes[0]
  assert.equal(Object.hasOwn(draw, 'countUniform'), false)
  assert.equal(Object.hasOwn(draw, 'repeat'), false)
  assert.equal(Object.hasOwn(draw, 'drawBuffers'), false)
  assert.equal(draw.scopedParams.deposit, undefined)
  // Explicit zero counts are authored intent, not absence.
  assert.equal(passes[1].count, 0)
  assert.equal(Object.hasOwn(passes[1], 'drawMode'), false)
  assert.equal(passes[1].scopedParams, null)
  assert.equal(passes[1].inputs.inputTex, 'global_pheromone')
})
