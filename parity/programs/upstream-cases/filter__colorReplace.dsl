search synth, filter
testPattern(pattern: colorGrid, gridSize: 8).colorReplace(targetColor: #ff0000, replaceColor: #24d6a8, sensitivity: 0.42, smoothing: 0.16, colorMix: 0.8, replaceAlpha: 0.65, keepAlpha: 0.9).write(o0)
render(o0)