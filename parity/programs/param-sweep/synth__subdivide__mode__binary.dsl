search synth

noise(seed: 1, ridges: true)
  .write(o0)

subdivide(mode: binary, colorTex: read(o0))
  .write(o1)

render(o1)
