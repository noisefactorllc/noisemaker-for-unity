search mixer, synth

pattern()
.write(o0)

noise(ridges: true)
.uvRemap(channel: greenBlue, uvTex: read(o0), scale: 25)
.write(o1)
