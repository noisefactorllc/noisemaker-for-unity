search synth

noise(seed: 1, ridges: true)
  .write(o0)

reactionDiffusion(sourceR2: sliderInput, seedTex: read(o0))
  .write(o1)

render(o1)
