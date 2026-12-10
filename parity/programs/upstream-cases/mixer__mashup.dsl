search synth, mixer

testPattern(pattern: gradient).write(o1)
solid(color: #c04020).write(o2)
solid(color: #2050e0).write(o3)
mashup(baseTex: read(o1), layers: 2, layer0Tex: read(o2), layer1Tex: read(o3), smoothness: 0.125).write(o0)
render(o0)