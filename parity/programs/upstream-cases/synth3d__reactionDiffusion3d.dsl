search synth3d, render

reactionDiffusion3d(volumeSize: x16, seed: 3, iterations: 2).render3d(filtering: voxel, threshold: 0.4, orbitSpeed: 0).write(o0)
render(o0)