search filter, synth

noise(seed: 1, ridges: true)
  .kaleido(loopOffset: sine)
  .write(o0)

render(o0)
