search mixer, synth

noise(seed: 1, ridges: true)
  .write(o0)

noise(seed: 2, ridges: true)
  .focusBlur(focalDistance: 50.5, depthTex: read(o0))
  .write(o1)

render(o1)
