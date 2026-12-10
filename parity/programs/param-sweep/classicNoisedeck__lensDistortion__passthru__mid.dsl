search classicNoisedeck, synth

noise(seed: 1, ridges: true)
  .lensDistortion(passthru: 100)
  .write(o0)

render(o0)
