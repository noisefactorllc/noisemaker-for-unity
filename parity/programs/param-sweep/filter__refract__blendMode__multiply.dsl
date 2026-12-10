search filter, synth

noise(seed: 1, ridges: true)
  .refract(blendMode: multiply)
  .write(o0)

render(o0)
