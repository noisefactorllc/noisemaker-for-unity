search mixer, synth

noise()
.write(o0)

solid(color: #000000)
.thresholdMix(thresholdR: 1, mode: rgb, blendTex: read(o0))
.write(o1)
