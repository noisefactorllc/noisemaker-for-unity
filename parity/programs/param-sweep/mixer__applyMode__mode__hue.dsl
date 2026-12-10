search mixer, synth

noise(seed: 1, ridges: true)
.write(o0)

perlin()
.applyMode(mode: hue, blendTex: read(o0))
.write(o1)
