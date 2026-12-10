search synth, mixer

testPattern(pattern: gradient).write(o1)
testPattern(pattern: colorBars).write(o2)
solid(color: #4080c0).write(o3)
channelCombine(rTex: read(o1), gTex: read(o2), bTex: read(o3), gLevel: 75, bLevel: 50).write(o0)
render(o0)