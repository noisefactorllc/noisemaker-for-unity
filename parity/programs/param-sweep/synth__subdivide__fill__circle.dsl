search synth

noise(seed: 1, ridges: true)
  .write(o0)

subdivide(fill: circle, colorTex: read(o0))
  .write(o1)

render(o1)
