search synth

noise(seed: 1, ridges: true)
  .write(o0)

subdivide(fill: mixed, colorTex: read(o0))
  .write(o1)

render(o1)
