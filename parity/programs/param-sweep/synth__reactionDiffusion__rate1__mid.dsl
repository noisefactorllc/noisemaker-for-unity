search synth

noise(seed: 1, ridges: true)
  .write(o0)

reactionDiffusion(rate1: 85, seedTex: read(o0))
  .write(o1)

render(o1)
