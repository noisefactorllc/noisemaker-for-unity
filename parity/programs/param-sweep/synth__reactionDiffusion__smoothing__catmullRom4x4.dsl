search synth

noise(seed: 1, ridges: true)
  .write(o0)

reactionDiffusion(smoothing: catmullRom4x4, seedTex: read(o0))
  .write(o1)

render(o1)
