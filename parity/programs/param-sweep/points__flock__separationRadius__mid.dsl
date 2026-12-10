search points, synth, render

perlin()
  .pointsEmit()
  .flock(separationRadius: 53)
  .pointsRender()
  .write(o0)

render(o0)
