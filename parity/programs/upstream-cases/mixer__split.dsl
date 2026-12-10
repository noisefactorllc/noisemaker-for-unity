search synth, mixer

solid(color: #c04020).write(o1)
solid(color: #2050e0).split(blendTex: read(o1), position: 0.25, rotation: 30, softness: 0.125).write(o0)
render(o0)