search filter, synth

noise(seed: 1, ridges: true)
  .cellRefract(kernel: pixels)
  .write(o0)

render(o0)
