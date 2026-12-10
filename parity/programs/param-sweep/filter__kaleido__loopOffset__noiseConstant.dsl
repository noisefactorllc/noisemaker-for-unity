search filter, synth

noise(seed: 1, ridges: true)
  .kaleido(loopOffset: noiseConstant)
  .write(o0)

render(o0)
