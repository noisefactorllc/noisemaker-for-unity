search classicNoisedeck, synth

noise(seed: 1, ridges: true)
  .lensDistortion(vignetteAmt: 100)
  .write(o0)

render(o0)
