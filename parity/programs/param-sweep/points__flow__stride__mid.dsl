search points, synth, render

perlin()
  .pointsEmit()
  .flow(stride: 501)
  .pointsRender()
  .write(o0)

render(o0)
