# Rally car, number 7

A voxel rally hatchback made with Pixel Studio's sprite stacking, ready for a three.js game.

| File | What it is |
| --- | --- |
| `rally-car.glb` | **The game model**: body and four separate wheels |
| `rally-car-demo.html` | Double-click to test drive it (loads three.js from the internet) |
| `rally-car.pxs` | The whole car as slices; open in Pixel Studio and press Ctrl+M |
| `rally-car-body.pxs`, `rally-car-wheel.pxs` | The two parts the game model is built from |
| `build_rally_car.py`, `demo-template.html` | Source: regenerates everything above |

## The model

- About **2.2 m wide (with mirrors) x 1.9 m tall (with antenna) x 4.2 m long**; the roof is about 1.6 m high. 1 unit is 1 metre; one pixel is 0.055 m.
- **5,478 triangles** drawn, 276 KB, vertex colours only (no textures).
- Faces **+Z**, +Y is up, the car's left side is +X. The origin is on the ground, midway between the axles.

| Node | Position (x, y, z) |
| --- | --- |
| `rally_car` (root: move and turn this) | |
| `body` | |
| `wheel_front_left` / `wheel_front_right` | (±0.825, 0.385, 1.2375) |
| `wheel_rear_left` / `wheel_rear_right` | (±0.825, 0.385, -1.2375) |

Each wheel's origin is its hub, so it spins on X and steers on Y. Wheel radius 0.385 m, wheelbase 2.475 m, track 1.65 m.

| Material | Use |
| --- | --- |
| `paint` | Body and wheels |
| `glass` | Unlit, so windows look the same from every side |
| `headlights`, `indicators` | Glow; change `emissiveIntensity` to switch or flash them |
| `taillights` | Glow softly; raise `emissiveIntensity` when braking |
| `reverse_lights` | Off; set `emissive` to white when reversing |

## In your game

```js
const gltf = await new GLTFLoader().loadAsync('rally-car.glb');
const car = gltf.scene.getObjectByName('rally_car');
const wheels = ['front_left', 'front_right', 'rear_left', 'rear_right'].map(n => car.getObjectByName('wheel_' + n));
wheels.forEach(w => w.rotation.order = 'YXZ');            // steer first, then spin
car.traverse(o => { if (o.isMesh) o.castShadow = o.receiveShadow = true; });
scene.add(car);

// every frame
spin += speed / 0.385 * dt;
wheels.forEach((w, i) => w.rotation.set(spin, i < 2 ? steer : 0, 0));   // positive steer turns left
```

Cars made with `car.clone()` share materials. Clone the lamp materials per car if each needs its own brake lights.

For collisions use a simple box, about 2.0 x 1.35 x 4.1 m centred at (0, 0.85, 0), not the mesh.

## Changing it

Edit the colours or shapes in `build_rally_car.py`, open Pixel Studio, then run `python build_rally_car.py`. It replaces the open sprite (it stops if that has unsaved changes) and overwrites the files here. Pixels painted by hand in the `.pxs` files are overwritten too.

## Gravel version

`rally-car-gravel.glb` (with its own `.pxs` slices and `rally-car-gravel-demo.html`) is the same car set up for loose
stages: the body rides 3 pixels (0.165 m) higher on visible coil springs, with a sloping aluminium sump guard, longer
mud flaps, mud on the lower body, and white wheels with knobbly tyres. Node names, wheel positions and materials are the
same, so it swaps straight into your game. 8,534 triangles drawn.

Build it with `python build_rally_car.py gravel`.
