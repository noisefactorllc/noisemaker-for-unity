search classicNoisedeck, synth

noise(seed: 1, ridges: true)
  .lensDistortion(mode: prismaticHsv)
  .write(o0)

render(o0)
