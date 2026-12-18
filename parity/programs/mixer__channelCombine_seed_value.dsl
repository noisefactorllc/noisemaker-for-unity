search synth, mixer, render
seed 1234
noise().channelCombine(rTex: noise(), gTex: read(o1), bTex: read(o2)).write(o0)
render(o0)
