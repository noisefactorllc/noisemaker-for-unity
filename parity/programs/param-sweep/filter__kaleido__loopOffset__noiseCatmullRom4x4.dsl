search filter, synth

noise(seed: 1, ridges: true)
  .kaleido(loopOffset: noiseCatmullRom4x4)
  .write(o0)

render(o0)
