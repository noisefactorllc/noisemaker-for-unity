search mixer, synth

noise()
.write(o0)

solid(color: #000000)
.thresholdMix(mapSource: sourceA, blendTex: read(o0))
.write(o1)
