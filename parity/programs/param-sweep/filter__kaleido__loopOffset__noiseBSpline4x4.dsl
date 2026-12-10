search filter, synth

noise(seed: 1, ridges: true)
  .kaleido(loopOffset: noiseBSpline4x4)
  .write(o0)

render(o0)
