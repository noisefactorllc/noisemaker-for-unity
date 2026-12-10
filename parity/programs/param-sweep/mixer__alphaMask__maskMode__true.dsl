search mixer, synth

polygon(smooth: 0, bgAlpha: 0)
  .write(o0)

 noise(scaleX: 100, scaleY: 100)
  .alphaMask(maskMode: true, blendTex: read(o0))
  .write(o1)
