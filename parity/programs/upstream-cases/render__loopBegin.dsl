search synth, render, filter

testPattern(pattern: colorBars)
  .loopBegin().loopEnd()
  .scroll(x: 0.125, speedX: 0, speedY: 0)
  .loopBegin(alpha: 75, intensity: 80).loopEnd()
  .write(o0)
render(o0)