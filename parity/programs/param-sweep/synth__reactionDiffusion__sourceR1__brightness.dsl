search synth

noise(seed: 1, ridges: true)
  .write(o0)

reactionDiffusion(sourceR1: brightness, seedTex: read(o0))
  .write(o1)

render(o1)
