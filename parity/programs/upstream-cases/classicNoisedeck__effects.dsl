search classicNoisedeck

from(synth, noise(seed: 1)).effects(effect: shadow, scaleAmt: 150, rotation: 30, offsetX: 20, offsetY: -15, flip: upToDown).write(o0)
render(o0)