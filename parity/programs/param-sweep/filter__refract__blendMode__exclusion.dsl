search filter, synth

noise(seed: 1, ridges: true)
  .refract(blendMode: exclusion)
  .write(o0)

render(o0)
