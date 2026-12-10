search classicNoisedeck, synth

noise(seed: 1, ridges: true)
  .lensDistortion(blendMode: alpha)
  .write(o0)

render(o0)
