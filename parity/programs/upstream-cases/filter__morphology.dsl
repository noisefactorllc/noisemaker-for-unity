search synth, filter
testPattern(pattern: colorGrid, gridSize: 8).morphology(mode: erode, radius: 5, shape: round).write(o0)
render(o0)