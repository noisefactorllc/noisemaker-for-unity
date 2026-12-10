search synth, synth3d, render
migration 9
camera(pos: [0, 0, 2], target: [0, 0, 0], up: [0, 1, 0], fov: 60, height: 2)
heightmap3d(heightTex: testPattern(pattern: gradient), colorTex: testPattern(pattern: colorBars), volumeSize: x32, heightScale: 0.6, baseHeight: 0.1).renderLandscape3d(filtering: isosurface, viewMode: perspective, rotation: vec3(35.523383, 28.64789, 0), translation: vec3(0, 0.3, 0), zoom: 0.8, lightDirection: vec3(-0.4, 0.85, 0.6)).write(o0)
render(o0)