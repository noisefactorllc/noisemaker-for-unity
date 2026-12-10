search mixer, synth

cell()
.write(o0)

noise(ridges: true)
.distortion(mapSource: sourceA, displacementTex: read(o0))
.write(o1)
