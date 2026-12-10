search filter, synth

noise(seed: 1, ridges: true)
  .cellRefract(kernel: emboss)
  .write(o0)

render(o0)
