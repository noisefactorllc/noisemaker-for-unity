search filter, synth

noise(seed: 1, ridges: true)
  .refract(blendMode: difference)
  .write(o0)

render(o0)
