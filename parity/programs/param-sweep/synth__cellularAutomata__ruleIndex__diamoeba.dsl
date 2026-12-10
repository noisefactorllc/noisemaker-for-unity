search synth

noise(seed: 1, ridges: true)
  .write(o0)

cellularAutomata(ruleIndex: diamoeba, seedTex: read(o0))
  .write(o1)

render(o1)
