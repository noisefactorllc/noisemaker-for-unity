search synth

noise(seed: 1, ridges: true)
  .write(o0)

cellularAutomata(speed: 50.5, seedTex: read(o0))
  .write(o1)

render(o1)
