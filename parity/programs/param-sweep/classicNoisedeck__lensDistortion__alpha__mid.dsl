search classicNoisedeck, synth

noise(seed: 1, ridges: true)
  .lensDistortion(alpha: 50)
  .write(o0)

render(o0)
