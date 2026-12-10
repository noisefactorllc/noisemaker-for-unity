search synth, mixer, filter

testPattern(pattern: colorBars).alphaMask(blendTex: solid(color: #808080), maskMode: true).adjust(brightness: 1.2, contrast: 0.35, saturation: 0.8).write(o0)
render(o0)