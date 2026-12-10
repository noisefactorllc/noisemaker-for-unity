search mixer, synth

noise()
.write(o0)

solid(color: #000000)
.thresholdMix(threshold: 1, blendTex: read(o0))
.write(o1)
