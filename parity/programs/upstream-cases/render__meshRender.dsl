search render
migration 9
camera(pos: [0, 0, 10], target: [0, 0, 0], up: [0, 1, 0], fov: 60, height: 2)

meshLoader().meshRender(offset: vec3(0.4, -0.3, 0.5), rotation: vec3(-40, -30, 0), translation: vec3(0, 0, 0), zoom: 1).write(o0)
render(o0)