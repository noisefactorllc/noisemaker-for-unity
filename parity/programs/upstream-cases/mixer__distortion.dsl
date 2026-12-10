search synth, mixer

testPattern(pattern: gradient).write(o1)
testPattern(pattern: colorBars).distortion(displacementTex: read(o1), mode: displace, mapSource: sourceB, intensity: 65, wrap: repeat).write(o0)
render(o0)