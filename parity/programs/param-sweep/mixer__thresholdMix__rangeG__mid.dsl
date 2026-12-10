search mixer, synth

noise()
.write(o0)

solid(color: #000000)
.thresholdMix(rangeG: 0.5, mode: rgb, blendTex: read(o0))
.write(o1)
