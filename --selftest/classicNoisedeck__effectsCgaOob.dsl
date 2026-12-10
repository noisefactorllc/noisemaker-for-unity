search classicNoisedeck, synth

noise(seed: 1)
  .effects(intensity: -100)
  .effects(effect: cga, effectAmt: 4)
  .write(o0)

render(o0)
