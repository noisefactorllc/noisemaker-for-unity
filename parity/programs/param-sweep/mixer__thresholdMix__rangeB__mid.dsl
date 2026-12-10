search mixer, synth

noise()
.write(o0)

solid(color: #000000)
.thresholdMix(rangeB: 0.5, mode: rgb, blendTex: read(o0))
.write(o1)
