search synth

noise(seed: 1, ridges: true)
  .write(o0)

reactionDiffusion(sourceK: brightness, seedTex: read(o0))
  .write(o1)

render(o1)
