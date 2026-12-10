search synth, synth3d, render
migration 9
camera(pos: [0, 0, 2], target: [0, 0, 0], up: [0, 1, 0], fov: 60, height: 2)
heightmap3d(heightTex: testPattern(pattern: gradient), colorTex: testPattern(pattern: colorBars), volumeSize: x32, heightScale: 0.6, baseHeight: 0.1).renderLandscape3d(panY: -0.1, rotation: vec3(45, 324.73561, 330), translation: vec3(0, 0, 0), zoom: 0.623713, lightDirection: vec3(-0.634361, 0.549373, 0.543852)).write(o0)
render(o0)