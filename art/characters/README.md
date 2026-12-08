# Pip the flag marshal

A small rigged test character for the stack-rig feature: a sprite-stacked person with nine rigid parts, a skeleton
and four animations. It is built through a running Pixel Studio, so the files here are its output.

| File | What it is |
| --- | --- |
| `build_marshal.py` | Builds the sprite through the MCP server and exports the model |
| `marshal.pxs` | The sprite (32 x 24 canvas, 44 slices), with the rig and animations |
| `marshal.glb` | The rigged model: a node per bone and four glTF animations |
| `marshal.viewer.html` | A preview page written by the export (loads three.js from the internet) |

## Parts and bones

Frame 0 is the feet and frame 42 the top of the cap. Each layer is one part, and each part is driven by one bone.
Pivots are `[canvas x, height in slices, canvas y]`.

| Layer | Part | Bone | Parent | Pivot |
| --- | --- | --- | --- | --- |
| 2 | hips and belt | `hips` (root) | none | 16, 17, 12.5 |
| 0 | right leg | `leg_r` | `hips` | 12, 16, 12.5 |
| 1 | left leg | `leg_l` | `hips` | 19.5, 16, 12.5 |
| 3 | torso (vest) | `torso` | `hips` | 16, 20, 12.5 |
| 4 | head and cap | `head` | `torso` | 16, 32, 12.5 |
| 5 | left upper arm | `upper_arm_l` | `torso` | 25, 30, 12.5 |
| 6 | left forearm and hand | `forearm_l` | `upper_arm_l` | 25, 23.5, 12.5 |
| 7 | right upper arm | `upper_arm_r` | `torso` | 6, 30, 12.5 |
| 8 | right forearm, hand and flag | `forearm_r` | `upper_arm_r` | 6, 23.5, 12.5 |

The character faces +Z (the canvas bottom is the front). Its left is +X.

## Animations

| Name | Loops | Length | What it does |
| --- | --- | --- | --- |
| `idle` | yes | 2.0 s | Torso breathes forward and back, head looks left and right, arms sway, hips dip |
| `walk` | yes | 0.8 s | Legs and arms swing in counter-phase, hips bob twice, torso twists |
| `wave` | yes | 1.2 s | Right arm raised overhead; the forearm waves the flag, head tilted up |
| `cheer` | no | 0.9 s | Both arms rise to straight up, a small jump, then hold |

Looping animations have identical first and last keys, so they wrap without a jump.

## Rebuild

Pixel Studio must be running with its MCP server on the port you pass.

```
python build_marshal.py                     # uses http://127.0.0.1:47821/mcp
python build_marshal.py --check             # also saves pose sheets to %TEMP%\marshal-check
```

To use another port, start the app with `PIXELARTSTUDIO_MCP_PORT` set (for example `47831`) and pass the matching URL:

```
python build_marshal.py --url http://127.0.0.1:47831/mcp --check
```

The script replaces the open sprite (`new_sprite` with `discard_changes`), so save any work first. It writes
`marshal.pxs` and `marshal.glb` in this folder.

## Use the model in three.js

```js
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';

new GLTFLoader().load('marshal.glb', gltf => {
  scene.add(gltf.scene);
  const mixer = new THREE.AnimationMixer(gltf.scene);
  mixer.clipAction(gltf.animations.find(c => c.name === 'walk')).play();
  // In your render loop: mixer.update(delta seconds)
});
```

Serve the folder from a web server (browsers do not load files with `fetch` from `file://`).
