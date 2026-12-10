search filter, synth

noise(seed: 1, ridges: true)
  .kaleido(loopOffset: noiseHermite)
  .write(o0)

render(o0)
