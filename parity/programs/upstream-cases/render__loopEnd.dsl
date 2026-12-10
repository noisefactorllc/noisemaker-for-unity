search synth, render, filter

testPattern(pattern: colorBars)
  .loopBegin().loopEnd()
  .scroll(x: 0.25, speedX: 0, speedY: 0)
  .loopBegin(alpha: 50, intensity: 80).loopEnd()
  .write(o0)
render(o0)