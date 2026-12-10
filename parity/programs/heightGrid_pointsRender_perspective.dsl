search points, render, synth
camera(pos: [0, 0, 2], target: [0, 0, 0], up: [0, 1, 0], fov: 70, height: 2)

perlin(scale: 35, colorMode: rgb)
  .write(o1)

perlin(scale: 22, octaves: 4, colorMode: mono)
  .write(o2)

solid()
  .pointsEmit(stateSize: x256)
  .heightGrid(heightTex: read(o2), diffuseTex: read(o1), heightScale: 25)
  .pointsRender(viewMode: perspective, rotation: vec3(31.512679, 0, 0), translation: vec3(0, -0.3, 0.55), zoom: 0.8)
  .write(o0)

render(o0)
