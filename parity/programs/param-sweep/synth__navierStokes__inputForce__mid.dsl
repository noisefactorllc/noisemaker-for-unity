search synth

noise(
  type: hermite,
  ridges: true,
  speed: 30,
  colorMode: mono
)
  .write(o0)

navierStokes(
  forceTex: read(o0),
  dyeDecay: 98,
  inputForce: 1,
  inputIntensity: 10
)
  .write(o1)

render(o1)
