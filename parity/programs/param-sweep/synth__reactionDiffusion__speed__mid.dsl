search synth

noise(seed: 1, ridges: true)
  .write(o0)

reactionDiffusion(speed: 77.5, seedTex: read(o0))
  .write(o1)

render(o1)
