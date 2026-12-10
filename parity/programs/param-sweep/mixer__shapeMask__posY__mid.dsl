search mixer, synth

noise(ridges: true, colorMode: mono)
.write(o0)

noise(ridges: true)
.shapeMask(posY: 1, blendTex: read(o0))
.write(o1)
