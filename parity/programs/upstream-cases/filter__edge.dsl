search synth, filter
testPattern(pattern: colorGrid, gridSize: 8).edge(kernel: contour, level: 42, contourSide: upper, channel: luminance, amount: 165, invert: on, threshold: 18, blend: overlay, mix: 72).write(o0)
render(o0)