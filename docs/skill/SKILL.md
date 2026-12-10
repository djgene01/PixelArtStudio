---
name: pixel-studio
description: How to make good pixel art and sprite animations with Pixel Studio's MCP tools (pixel-art-studio server). Use when asked to draw, animate or export pixel art, sprites, icons, tiles, colour-cycled scenes or sprite-stacked 3D models (for three.js) in Pixel Studio.
license: MIT
---

# Pixel Studio

You are driving Pixel Studio through its MCP server (`http://127.0.0.1:47821/mcp`, see the README). The app must be
open. The user watches every edit live and each tool call is one undo step, so work in small, checkable steps.

You write code and coordinates; you do not paint by eye. Pixel art made from memory in one go usually looks flat and
lopsided. Work in steps and look at the result after each one.

The ideas here (reference first, one step at a time, check every step, hue-shifted ramps, dither only at band edges)
come from [Codixel](https://github.com/mankidev/codixel) (MIT), adapted to Pixel Studio's tools.

## 1. Ask before you draw

- For a simple subject (a coin, a heart, a key, a tile, an icon) you can draw it yourself.
- For a complex subject (a dragon, a character, an animal), ask the user for a reference image first. Do not search
  for or download photos yourself. If the reference looks like someone else's art, ask the user whether they may use it.
- Ask for the size, the style (palette size, outline or no outline, light direction) and whether it should animate.
  If the user does not care, pick: 32x32 for an icon or small sprite, 64x64 for a character, 16 to 64 colours, one
  light from the top left.

## 2. Work in steps and look at every one

1. `get_state` to see the size, layers, frames and palette.
2. `new_sprite` (or reuse the open one). Each sprite opens in its own tab, named by `name` (default `Untitled`; a taken
   name gets a number, such as `Untitled 2`). `list_documents` lists the open tabs and `switch_document` makes one active;
   the other tools act on the active one. Pass `discard_changes` only with `new_tab=false`, and only if the user agreed
   to lose unsaved work. To reuse cels from another open sprite, `copy_from_document` copies them into the active one
   (`transparent`: `skip`, the default, keeps the target where the source is transparent; `replace` overwrites it).
   `open_file` on a file that is already open switches to its tab.
3. For a reference, either trace it or start from it:
   - `add_reference_image` adds a locked, half-transparent layer to trace over; it is never exported.
   - `pixelate_image` turns the picture itself into pixels on the active layer: it shrinks it to fit the canvas (or
     `width` x `height`), with `remove_background` for a plain background, `max_colors` (try 8 to 16) or
     `use_current_palette`, and `dither` 0 unless you want a pattern. It is a starting point, not a finished sprite:
     look at it with `view_frame`, then clean up stray pixels, fix the outline and sharpen the details with `draw`.
     Put it on its own layer so you can redo it.
4. Draw one layer at a time: silhouette, then base colours, then shade and light, then details, then outline.
   Name layers (`add_layer`, `set_layer`) so the user can edit them later.
5. After each step call `view_frame` and read it. On big canvases use its `x`, `y`, `width`, `height` to zoom in. A
   preview over 1024 px or about 700 KB is shrunk by a whole factor, and the reply says so. The background is a checkerboard
   unless you pass `background` (a #RRGGBB colour, or `transparent`). If the client shows no image, pass `save_to` (an
   absolute `.png` path; its folder is created) and open that file. Fix what you see before you go on.
6. `set_active` so the user's window shows the frame you are on.
7. Show the user a preview and ask before the next big step. Do not export sprite sheets or game files until they
   approve the look. A wrong first step is cheap to fix; a finished wrong sprite is not.

Never say "done" without having looked at the frame. If a step went wrong, `undo` it instead of painting over it.

## 3. Choosing the drawing tool

| Need | Tool |
| --- | --- |
| A few pixels, lines, rectangles, ellipses, fills | `draw` (a batch is one undo step; ops can be dithered 25/50/75%). `on_error` skip (default) draws the valid ops and reports each bad one; `abort` draws nothing if any op is bad |
| A whole sprite or tile you can lay out as text | `paint_rows` with a character-to-colour legend |
| A picture to start from | `pixelate_image` (`fit`: contain, cover, stretch or none; `anchor`; `x` and `y` to place it; `upscale` false keeps a small picture small) |
| Read what is there | `get_pixels` (same text format as `paint_rows`) |
| Smooth shading inside the palette | `gradient_fill` (linear, radial, distance; dither bayer/checker/none) |
| Lettering | `draw_text` (3x5, 5x7, 9x11 fonts, scale, outline, shadow) |
| Outline or hard shadow of a sprite | `outline`, `drop_shadow` |
| Swap one colour everywhere | `replace_color` |

Do not hand-write a pixel loop for something a built-in does.

## 4. Style rules that make it look like pixel art

- **Palette first.** Call `set_palette` with a small, deliberate palette, and paint only with those exact colours.
  This also keeps colour cycling possible.
- **Hue-shifted ramps.** Shade towards a cooler, more saturated colour and light towards a warmer, lighter one. Do not
  just darken the same colour with black.
- **Flat bands, not noise.** Use few shades per material. Dither only in a thin strip where two bands meet, never
  across a whole area.
- **Clean lines.** Avoid doubled pixels and stray single pixels on edges (jaggies). A line should step in a steady
  pattern.
- **Light from one direction** for the whole sprite and every frame.
- **Outline** in a dark colour of the sprite itself (use `outline`), not pure black, unless the user wants black.
- **Balanced parts.** Check the size of the head, limbs and details against each other in `view_frame` before you add
  detail.
- Keep the canvas small. A 64 px sprite that reads well beats a 512 px one that is mush.

## 5. Animation

1. Finish and approve frame 0 first.
2. To repeat a cycle (a walk, four times over), use `copy_frames` with `times`: one step, one undo. For a new frame that
   differs from an existing one, use `add_frame` with `duplicate_of`, then adjust with `shift_cel`, `copy_cel` and `draw`.
   Do not redraw each frame from scratch; the sprite will wobble.
3. Layers that do not change (background, body when only the tail moves): `add_frame` with `linked=true`, or
   `link_cels`, so they are stored once.
4. `set_frame_duration` (100 ms is 10 fps). Use longer holds on key poses and shorter times on fast motion.
5. `tween_layer` moves a whole layer over several frames (linear or eased): good for bobbing, sliding, drifting.
6. `set_tag` names ranges such as idle and run, so they export as separate files.
7. Check with `view_animation`, which lays all frames side by side with their durations. Look for pops between
   frames, a part that changes size, and a loop that does not close (last frame should lead back into the first).
8. Review the frames one by one, not only the strip.

## 6. Water, fire, foliage: use the cycling and wind features

These give life without drawing extra frames, so prefer them to many hand-drawn frames.

- **Colour cycling** (water, lava, waterfalls, glows, stars): put the effect's colours next to each other in the
  palette (dark to light), paint with exactly those colours, then `add_color_cycle` over that slot range. Each colour
  must appear once in the range (tool results list warnings). Set `step_ms`, `ping_pong`, `offset`, and smoothing
  with `set_color_cycle`. Run several cycles out of phase with `offset` so the scene does not pulse together.
  - `gradient_fill` with `cycle` paints the slots in order: linear for a flow, radial with `repeat` for rings and
    auras, distance for bands that follow a shape's edge.
  - `flow_fill` paints the slots along flow strokes you give it, so bands travel with the water. Preview the strokes
    with `view_flow_field` first.
  - Check with `view_frame` and `cycle_time_ms`, and export with `bake_cycles`. The export reports the loop length and
    image count, so retime cycles whose loops do not line up.
  - `add_color_cycle` with `layers` limits a cycle to some layers, so the same colours elsewhere stay still.
- **Wind rig** (leaves, grass, hair): `set_wind_rig` on a layer with one bone per frond, preview with
  `view_wind_pose`, then `bake_wind` to write a looping sway into frames. `remove_wind_rig` if it is wrong.

## 7. 3D models: sprite stacking for three.js

The sprite can become a 3D model: every frame (or every layer) is one horizontal slice seen from above.

- Slice order is bottom to top: frame 0 is the floor. The canvas bottom is the front, x is left to right.
- Plan the height first (a 32x32 house is about 20 slices). Draw the floor slice, then `add_frame` with `duplicate_of`
  and change only what differs in the next one up.
- Walls show only their outermost pixels, so put windows and doors on the edge of each slice. Roofs and hills shrink
  slice by slice. Keep the object centred and thin parts at least 2 px wide.
- Check with `view_stack` (several angles, `pitch` 35 to 60) after every few slices. Look for floating parts, gaps and
  details that face the wrong way.
- `export_model` writes a `.glb` for three.js's `GLTFLoader`. `style` voxels (default) is solid from every angle;
  planes is the flat-slice sprite-stacking look. `write_viewer` adds a web page that shows the result. Tags (`tag`)
  keep several models in one sprite.
- Pixels under half opacity are empty and colour cycles are not applied.

### Rigging a model (rigid parts that move)

Use this when parts of the model must move (limbs, a head, a flag): one layer per rigid part, then a rig.

1. Build the slices first, one layer per part. Keep each part's pixels the same in every slice it occupies.
2. `set_stack_rig` with bones: `name`, `parent` (omit for the root), `pivot` `[x, height in slices, canvas y]` and `layers` (the layer indices the bone draws). A parent must be another bone in the rig; the list order does not matter.
3. `set_stack_animation` per clip: `name`, `keys` (`[{"t":0,"bone":"arm_r","r":[0,0,0]}, ...]`, `t` in ms, `r` degrees about the pivot, `d` offset in voxels) and `loop`.
4. `view_stack_pose` with `animation` and `times_ms` (up to 12 times) after each animation. Look at the image before you export.
5. `export_model` (voxels). A rigged sprite exports a bone hierarchy and glTF animations automatically.

Pitfalls:
- Pivot coordinates are `[canvas x, height in slices, canvas y]`, not `[x, y, z]` of the model. The canvas bottom is the front, so a limb at the front has a large canvas y.
- The model faces +Z (the canvas bottom). Its left is +X, so the right arm sits at small x.
- `Rx` positive swings a hanging limb backwards (toward -Z). `Rz` negative raises the right arm outward; `Rz` positive raises the left arm.
- A looping animation needs identical first and last keys, or it jumps when it wraps.
- Gaps at a joint usually mean the pivot is not on the joint. Put it where the part meets its parent.
- Validation rejects a parent that is not a bone, a parent cycle, and a layer drawn by two bones.
- Planes export ignores the rig. Use voxels for animated models.

## 8. Check before you show, then save and export

Before you present anything, look at it as a stranger would:

- Does it read at 1x as well as zoomed in?
- Any stray pixels, gaps in outlines, colours outside the palette?
- Is the light consistent?
- Does the animation loop cleanly?

Then:

- `save` writes the `.pxs` project (keeps layers, frames, cycles). Always save one so the work can be edited later.
- `export` writes PNG, BMP, ICO, PNG sequence, sprite sheet (with optional JSON), GIF, APNG or WebP. Missing folders in the path are created. Scale up 2x to
  16x with nearest-neighbour; never smooth. Use `tag` or `split_by_tags` for one animation, and `bake_cycles` for
  colour cycling.

## 9. Do not

- Do not draw a complex subject from imagination and hand it over without a preview and a question.
- Do not walk away after a big step. Report what you did and what you checked, and ask what to change.
- Do not discard the user's unsaved work (`new_sprite` or `open_file` with `new_tab=false` need `discard_changes`; ask
  first). Opening in a new tab keeps the other sprites.
- Do not invent facts about a real person, character or game the user did not tell you.
- Do not claim it looks good without having viewed it.
