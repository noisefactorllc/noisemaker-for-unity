search classicNoisedeck, synth

noise(seed: 1, ridges: true)
  .effects(effect: sobel)
  .write(o0)

render(o0)
