search synth

noise(seed: 1, ridges: true)
  .write(o0)

reactionDiffusion(sourceF: darkness, seedTex: read(o0))
  .write(o1)

render(o1)
