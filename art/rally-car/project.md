# Project: Voxel rally car

## Overview

An original voxel rally hatchback (number 7, white, red and navy livery, no real brands) for a three.js game. It is
drawn as sprite-stack slices in Pixel Studio, exported by Pixel Studio and assembled into game-ready `.glb` models with
separate wheels.

For how to load and drive the model in a game (node names, materials, code, collision box), see `README.md` in the rally car folder (`art/rally-car`).

## Variants

| | Tarmac | Gravel |
| --- | --- | --- |
| Model | `rally-car.glb` | `rally-car-gravel.glb` |
| Slices (open in Pixel Studio, Ctrl+M) | `rally-car.pxs` | `rally-car-gravel.pxs` |
| Parts the model is built from | `rally-car-body.pxs`, `rally-car-wheel.pxs` | `rally-car-gravel-body.pxs`, `rally-car-gravel-wheel.pxs` |
| Test drive page | `rally-car-demo.html` | `rally-car-gravel-demo.html` |
| Triangles drawn | 5,478 | 8,534 |
| Ride height | Standard | 3 pixels (0.165 m) higher |
| Extras | Lamp pod, rear wing, roof scoop, mud flaps | Coil springs, sump guard, longer flaps, mud, knobbly tyres on white wheels |

Both are about 4.2 m long and 2.2 m wide with mirrors, with the same wheel positions, node names and materials, so one
can replace the other.

## Design

| Setting | Value |
| --- | --- |
| Scale | 1 unit = 1 m; one pixel = 0.055 m |
| Canvas | 40 x 76 pixels, one frame per slice |
| Orientation | Front faces +Z, +Y up, the car's left is +X |
| Origin | On the ground, midway between the axles |
| Wheels | Radius 7 pixels; wheelbase 2.475 m; track 1.65 m |
| Colour | Vertex colours only, no textures |
| Materials | Paint, glass, headlights, taillights, indicators, reverse lights |

## Build

Needs Python 3 and a running Pixel Studio 1.4.1 or later.

```
python build_rally_car.py            # tarmac
python build_rally_car.py gravel     # gravel
```

| Source file | Purpose |
| --- | --- |
| `build_rally_car.py` | Shapes and colours the car, paints it into Pixel Studio, assembles the model |
| `demo-template.html` | The test drive page the model is inserted into |

The script replaces the sprite open in Pixel Studio (it stops if that has unsaved changes) and overwrites the generated
files in this folder, including any hand edits to the `.pxs` files. The liveries it also supports (red, green,
orange and purple, with numbers 7, 3, 5 and 9) are used by the Micro Rally game.

The demo pages load three.js from the internet.

## Status (1 December 2026)

| Item | State |
| --- | --- |
| Tarmac car | Done and committed (branch `feature/flow-cycling-wind-rig`, not pushed) |
| Gravel car | Done and committed on the same branch, not pushed |
| ShareSpace | Tarmac and four gravel liveries uploaded to the **Micro Rally** collection |
| Micro Rally game | Uses the gravel car in four colours (the `MicroRally` project, with its own copy of the script) |

ShareSpace models:

- [Tarmac, red No. 7](https://sharespace.adminsoftware.co.za/asset/rally-car-no-7-tarmac-spec-glb)
- [Gravel, red No. 7](https://sharespace.adminsoftware.co.za/asset/rally-car-no-7-gravel-spec-red-glb)
- [Gravel, green No. 3](https://sharespace.adminsoftware.co.za/asset/rally-car-no-3-gravel-spec-green-glb)
- [Gravel, orange No. 5](https://sharespace.adminsoftware.co.za/asset/rally-car-no-5-gravel-spec-orange-glb)
- [Gravel, purple No. 9](https://sharespace.adminsoftware.co.za/asset/rally-car-no-9-gravel-spec-purple-glb)

## Verification

- Both variants were viewed in three.js and refined from the screenshots.
- The tarmac model passed the official glTF validator with no errors or warnings, and was test driven: acceleration,
  steering, braking, reversing and the brake and reverse lights.
- The gravel model was checked visually; it has not been run through the validator separately.

## Known limits

- Blocky voxel art with solid windows; no interior or damage model.
- The test drive pages use simple driving, not rally physics.
- The copy of the script in Micro Rally is separate: a change here has to be copied there.

## Possible next steps

- Push the branch.
- A lower-detail version for distant cars.
- More liveries.
