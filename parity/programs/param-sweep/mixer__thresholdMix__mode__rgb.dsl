search mixer, synth

noise()
.write(o0)

solid(color: #000000)
.thresholdMix(mode: rgb, blendTex: read(o0))
.write(o1)
