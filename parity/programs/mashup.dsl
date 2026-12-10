search mixer, synth
gradient(seed: 1).write(o0)
noise(seed: 1, scaleX: 50, scaleY: 50).write(o1)
solid(color: #ff8000).write(o2)
mashup(baseTex: read(o0), layers: 3, smoothness: 0.2, layer0Tex: read(o1), layer2Tex: read(o2)).write(o3)
render(o3)
