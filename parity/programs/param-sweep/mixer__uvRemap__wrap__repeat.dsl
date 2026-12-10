search mixer, synth

pattern()
.write(o0)

noise(ridges: true)
.uvRemap(wrap: repeat, uvTex: read(o0), scale: 25)
.write(o1)
