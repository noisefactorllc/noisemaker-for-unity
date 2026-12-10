search synth

noise(seed: 1, ridges: true)
  .write(o0)

mnca(n1v4: 50, seedTex: read(o0))
  .write(o1)

render(o1)
