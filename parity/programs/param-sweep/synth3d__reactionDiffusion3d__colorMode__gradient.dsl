search filter3d, render, synth3d

noise3d(volumeSize: x32)
  .write3d(vol0, geo0)

reactionDiffusion3d(colorMode: gradient, seedVol: read3d(vol0), seedGeo: read3d(geo0))
  .render3d()
  .write(o0)

render(o0)
