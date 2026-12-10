search filter, synth

noise(seed: 1, ridges: true)
  .kaleido(loopOffset: horizontalScan)
  .write(o0)

render(o0)
