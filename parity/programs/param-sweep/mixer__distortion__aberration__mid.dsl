search mixer, synth

cell()
.write(o0)

noise(ridges: true)
.distortion(aberration: 12.5, mode: reflect, displacementTex: read(o0))
.write(o1)
