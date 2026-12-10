search mixer, synth

noise(scaleX: 100, scaleY: 100)
.write(o0)

noise(ridges: true, colorMode: mono)
.shadow(blur: 1.5, blendTex: read(o0))
.write(o1)
