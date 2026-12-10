search filter, synth

noise(seed: 1, ridges: true)
  .kaleido(loopOffset: noiseSine)
  .write(o0)

render(o0)
