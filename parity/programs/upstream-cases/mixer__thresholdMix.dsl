search synth, mixer

solid(color: #3050d0).write(o1)
testPattern(pattern: gradient).thresholdMix(blendTex: read(o1), mapSource: sourceA, threshold: 0.375, range: 0.125).write(o0)
render(o0)