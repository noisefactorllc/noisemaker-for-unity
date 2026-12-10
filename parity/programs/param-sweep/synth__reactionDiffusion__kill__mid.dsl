search synth

noise(seed: 1, ridges: true)
  .write(o0)

reactionDiffusion(kill: 57.5, seedTex: read(o0))
  .write(o1)

render(o1)
