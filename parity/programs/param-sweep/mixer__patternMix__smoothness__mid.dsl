search mixer, synth

noise(ridges: true, colorMode: mono)
.write(o0)

noise(ridges: true)
.patternMix(smoothness: 0.125, blendTex: read(o0))
.write(o1)
