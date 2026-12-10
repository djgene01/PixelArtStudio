# PixelArtStudio

A WPF (.NET 10) editor for pixel art, sprites and sprite animations.

## Promo

<video src="https://github.com/djgene01/PixelArtStudio/raw/main/docs/promo.mp4" controls muted width="720">
  Your viewer can't play embedded video. <a href="docs/promo.mp4">Watch the promo (MP4)</a>.
</video>

Narrated by Pixel the Pixi. [Download the MP4](docs/promo.mp4).

## Demo: Pixel Craft

<video src="https://github.com/djgene01/PixelArtStudio/raw/main/docs/pixel-craft-demo.mp4" controls muted width="720">
  Your viewer can't play embedded video. <a href="docs/pixel-craft-demo.mp4">Watch the demo (MP4)</a>.
</video>

A 30-second papercraft pop-up tour of pixel art drawn in PixelArtStudio by Claude through the MCP server: ten jungle dinosaur scenes, a six-scene space collection and a colour-cycling cyberpunk logo. [Download the MP4](docs/pixel-craft-demo.mp4).

## Features

- **Drawing tools:** pencil, eraser, fill (contiguous or global), eyedropper, line, rectangle, ellipse (outline or filled), and rectangle select.
  - **Dither brush:** paints a 25, 50 or 75% Bayer pattern of the colour over what is there.
  - **Gradient:** drag a direction; linear, radial or distance-from-edge, with Bayer, checker or no dither, optional repeat, over all pixels, the same-colour area or the opaque pixels. It only paints the chosen colours (primary to secondary, the selected swatches or the selected colour cycle), so a gradient over a cycle paints its slots in order: radial + repeat makes rings for auras and ripples.
  - **Text:** pixel fonts (small 3x5, regular 5x7, bold 9x11) with scale, outline and drop shadow; click to place, drag, then Enter.
- **Effects:** outline (outer or inner, with or without corners) and drop shadow for the selection or the layer, in one frame or all.
- **Brush options:** brush sizes 1 to 64, horizontal and vertical mirror drawing, and Shift to constrain lines to 45° and shapes to squares or circles.
- **Colour:** left button paints the primary colour, right button the secondary.
  - RGBA sliders and a hex box.
  - Palette: PICO-8 + DawnBringer 32 by default, and you can load or save `.hex` and `.gpl` files.
  - Palette swap: replace a swatch with the primary colour, optionally recolouring every pixel of the old colour in one undo step. Reorder swatches with ◀ and ▶.
- **Colour cycling:** the classic palette-swap animation (water, fire, waterfalls) without extra frames. See [Colour cycling](#colour-cycling).
- **Tabs:** several sprites can be open at once, each in its own tab with its own undo history. Click a tab to switch, middle-click or × to close it, and use Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+W (see [Shortcuts](#shortcuts)). Opening a `.pxs` that is already open switches to its tab.
- **Layers:** visibility, opacity, rename, reorder, duplicate and merge down.
  - Lock, blend modes (normal, add, screen, multiply; over transparent pixels every mode looks normal) and groups that hide or fade their layers together.
  - Reference image: a locked, half-transparent layer to trace over, left out of exports and thumbnails.
- **Animation:**
  - Frame timeline with thumbnails and per-frame durations, plus a frame rate setting for all frames.
  - Playback on the canvas, a looping preview, and onion skin.
  - Linked cels: a layer that does not change can share one cel across frames (Layer > Link Cel, Frame > New Linked Frame) instead of a copy per frame.
  - Tags: name frame ranges (idle, run), loop one tag on the canvas, and export each tag as its own file or sprite sheet row.
  - Tween: move a layer by an offset over the following frames, linear or eased.
- **Selection:** move a selection by dragging inside it; cut, copy and paste use the Windows clipboard (PNG with alpha).
- **Canvas:** canvases from 1 to 4096 px per side, up to 512M pixels over all frames and layers (about 2 GB); resize with an anchor, flip and rotate.
  - Zoom from 12.5% to 6400%; Fit uses the window size, and toolbar zoom keeps the view centred.
  - Pixel grid, plus an optional 8, 16 or 32 px tile grid.
  - Up to 100 undo steps within 768 MB; strokes only store the area they changed, and starting a stroke costs nothing even at 4096 px.
- **Native file format:** `.pxs`, a ZIP holding a JSON manifest and one PNG per cel (linked cels are stored once).
- **Safe saving:** files are written to a temporary file and flushed before they replace the old one, so a failed save leaves the previous file intact. Files too large for the memory budget are refused before they are decoded.
- **Autosave and recovery:** unsaved work is copied every 2 minutes (every 10 for documents over 512 MB) to `%LocalAppData%\PixelArtStudio\autosave`; after a crash the app offers to recover it. Turn it off under View > Autosave.
- **Open and import:** PNG, BMP, GIF and WebP. Animated GIF, APNG and WebP open as frames with their timings. Sprite sheets can be imported and sliced into frames.
- **Export:**
  - Single images: PNG or BMP of the current frame.
  - Windows icon (ICO) with several sizes in one file; a size can come from its own hand-drawn frame (for example a 16 px icon), the others are scaled.
  - PNG sequence.
  - Sprite sheet PNG, with an optional JSON file of frame rectangles, durations and tags.
  - Animated GIF, APNG and lossless animated WebP.
  - Every format can be scaled 1x to 16x with nearest-neighbour sampling.
  - Multi-frame formats can export one tag, or one file (or sheet row) per tag, and can bake colour cycling into the output. The export dialog shows the baked loop length and image count, and warns before a loop is cut at 60 s or 600 images.

## Colour cycling

Colour cycling rotates the colours of a range of palette slots over time, so pixels painted in those colours appear to move.

![The splash screen: fairies collecting nectar from a flower with a glowing blue aura](docs/splash.gif)

The splash screen is a sprite made this way (`src/PixelArtStudio/Assets/splash.pxs`, which you can open in the app): 240 x 135 px with 6 layers and 4 frames for the wing flaps. The aura, the nectar streams, the stars, the fireflies, the mushrooms and the title all move by colour cycling alone.

1. Put the colours of the effect next to each other in the palette, in order (for water, dark blue to white). Use Add, Replace and ◀ ▶ to arrange them.
2. Paint with exactly those palette colours (opaque).
3. Click the first swatch of the range, then Shift+click the last one. Click **Add from selection** under **Colour cycles**.
4. Press F6 or **Play cycles** to see it move. Set each cycle's step time (ms per step), direction (Reverse), ping-pong (forwards then back), offset (steps it starts ahead, to run cycles out of phase) and whether it is enabled.

To paint the slots in order across an area (an aura, a waterfall, a grid), pick the **Gradient** tool with **Selected cycle** as its colours and drag: linear for a flow, radial with Repeat for rings, distance for bands following a shape's edge.

Notes:
- The pixels are not changed; cycling is applied on screen and when you export with **Bake colour cycling**, which adds an image each time a cycle steps, over one full loop of the frames and cycles (at most 60 s and 600 images). The export dialog shows the loop length and image count before you export.
- Swatches in a cycle show a small white marker. If a range holds the same colour twice, pixels of that colour follow its first slot; the cycle list marks such cycles (and colours shared by two cycles) with ⚠, the status bar shows the warning when a palette is loaded or changed, and Add from selection asks before adding such a cycle.
- Cycles are saved in `.pxs` files. Files with cycles, or with a side over 1024 px, are written as format version 2, which older versions of the app cannot open.
- Files that use linked cels, tags, layer groups, lock, blend modes, reference layers, or ping-pong or offset cycles are written as format version 3. Other files keep the older version, so older builds can still open them.

## 3D models (sprite stacking)

Draw an object as horizontal slices seen from above, stack them, and export the result as a 3D model for [three.js](https://threejs.org).

1. Make one **frame per slice**: frame 1 is the floor, the last frame is the top. The bottom of the canvas is the front of the model. (Or use one **layer per slice** in a single frame.)
2. Press **3D model** on the toolbar (Ctrl+M, or File > 3D Model). The window shows a spinning sprite-stack preview that updates while you draw. Drag it to turn and tilt it.
3. Choose the slice thickness, shape and pixel size, then **Export 3D model**.

To try it, open [`docs/sprite-stack-house.pxs`](docs/sprite-stack-house.pxs).

Tips: Frame > Duplicate Frame starts a slice from the one below, and Onion skin shows the neighbouring slices. Frame tags let one sprite hold several models. Keep the object centred and thin parts at least 2 px wide.

| Option | What it does |
| --- | --- |
| Make slices from | Frames (all, or one tag) or the layers of the current frame |
| Slice thickness | How many pixels tall each slice is |
| Shape: Solid voxels | Coloured cubes (only visible faces, merged into larger ones). Looks right from every angle |
| Shape: Stacked flat slices | Textured planes, the classic sprite-stacking look; see-through when viewed edge-on |
| Size of one pixel | three.js units per pixel (0.1 by default) |
| Exact colours | The material ignores lights (`KHR_materials_unlit`), so colours match the sprite exactly |
| Preview web page | Also writes `name.viewer.html`: double-click it to see the model in a browser (it loads three.js from the internet) |

What goes into a model: pixels at least half opaque are solid and the rest are empty (there is no see-through glass), empty margins are trimmed, reference layers are left out, and colour cycles are not applied. A hidden layer used as a slice leaves an empty slice. A model can be up to 64M pixels over all slices and 2048 px tall.

### Using the model in three.js

The export is a binary glTF 2.0 file (`.glb`) with +Y up and its origin at the centre of the base:

```js
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';

// Solid voxel models are lit by your scene (not needed with "Exact colours").
scene.add(new THREE.AmbientLight(0xffffff, 1.7));
const sun = new THREE.DirectionalLight(0xffffff, 1.9);
sun.position.set(3, 8, 5);
scene.add(sun);

new GLTFLoader().load('house.glb', gltf => scene.add(gltf.scene));
```

Serve the page and the model from a web server; browsers do not load files with `fetch` from `file://`.

### Rigging (rigid parts, new in 1.5.0)

A sprite-stacked model can also move. Each **layer** is one rigid part, and each part is driven by a **bone** with a pivot (its joint). Frames are still the slices, so a layer's pixels are the same in every slice of the part.

- **Bones:** a name, an optional parent (omit it for a root bone), a pivot `[x, height in slices, canvas y]` (12.5 is the centre of pixel 12), and the layers it draws. Layers not listed go to the first root bone.
- **Animations:** named lists of keys `{t, bone, r, d}`. `t` is the time in ms, `r` is a rotation `[x, y, z]` in degrees about the pivot (three.js XYZ order), and `d` is an offset `[x, up, z]` in voxels. Bones are interpolated between their own keys. A looping animation wraps after its last key, so give it identical first and last keys. `loop: false` holds the last pose.
- **Preview:** the 3D model window has an **Animation** list (the rest pose or one of the animations), **Play/Pause** (Space), and **Show joints** to mark each pivot. Planes exports ignore the rig, and the window says so.
- **Export:** a rigged solid-voxel `.glb` has a node per bone (a hierarchy) and glTF animations. Set `rigged` on `export_model` to force it or turn it off.
- **Files:** a `.pxs` gets format version 5 only when it has a rig; sprites without one stay readable by older versions.

```js
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';

const clock = new THREE.Clock();
let mixer;
new GLTFLoader().load('marshal.glb', gltf => {
  scene.add(gltf.scene);
  mixer = new THREE.AnimationMixer(gltf.scene);
  mixer.clipAction(gltf.animations.find(c => c.name === 'walk')).play();
  renderer.setAnimationLoop(() => { mixer.update(clock.getDelta()); renderer.render(scene, camera); });
});
```

The example character is in [`art/characters`](art/characters): `build_marshal.py` rebuilds "Pip the flag marshal" in a running Pixel Studio, and `marshal.glb` has four clips (`idle`, `walk`, `wave`, `cheer`). See its README for the bones and pivots.

## Claude (MCP)

While it runs, the app hosts an [MCP](https://modelcontextprotocol.io) server at `http://127.0.0.1:47821/mcp`, so Claude can create sprites and animations in the open window. Claude's edits appear live, and each tool call is one step on the normal undo stack (Ctrl+Z works on them). The status bar shows `MCP: 127.0.0.1:47821`, or `MCP: off` if the server could not start (for example, when a second instance finds the port in use).

The app must be running before Claude connects.

- **Claude Code:** this repository includes `.mcp.json`, so Claude Code started in this folder offers the server. Anywhere else, run:
  ```
  claude mcp add --transport http pixel-art-studio http://127.0.0.1:47821/mcp
  ```
- **Claude Desktop:** add this to `claude_desktop_config.json` (it needs Node.js for `mcp-remote`):
  ```json
  {
    "mcpServers": {
      "pixel-art-studio": { "command": "npx", "args": ["-y", "mcp-remote", "http://127.0.0.1:47821/mcp"] }
    }
  }
  ```
  If your client accepts a direct HTTP server, prefer that over the `mcp-remote` bridge, which sits between the client and the app and can drop or mangle large results: `{ "type": "http", "url": "http://127.0.0.1:47821/mcp" }`.

Previews (`view_frame`, `view_animation`, `view_stack`, `view_stack_pose`, `view_wind_pose`, `view_flow_field`) come back with a text line that says what was drawn and what was sent. The background is a grey checkerboard unless `background` is set (a colour, or `transparent` to keep the alpha channel), so transparent pixels stay visible. A PNG is sent at most 1024 px on its longer side and about 700 KB; larger previews are shrunk by a whole factor (nearest-neighbour) and the text says so. Pass `save_to` (an absolute `.png` path) to also write the full-size preview to a file; its folder is created.

Then ask, for example, "Create a 16x16 4-frame bouncing ball and export it as a GIF to C:\Sprites\ball.gif".

| Tools | What they do |
| --- | --- |
| `get_state` | Active sprite id and name, size, layers (with lock, blend, group, reference), groups, frames, durations, tags, linked cels, palette, colour cycles and their warnings, active frame and layer, unsaved flag |
| `new_sprite`, `open_file`, `save`, `export` | New sprite (optional `name`), open `.pxs` or an image, save `.pxs`, export PNG/BMP/ICO/PNG sequence/sprite sheet/GIF/APNG/WebP (optionally baking colour cycling, one tag, or one file per tag); multi-frame exports report the loop length and image count. `new_sprite` and `open_file` open a new tab by default (`new_tab`); `new_tab=false` replaces the active sprite. `new_sprite` takes an optional `name` (default `Untitled`); tab names are kept unique (`Untitled 2`, …). `open_file` on a `.pxs` that is already open switches to its tab instead of opening it again. Export and save create missing folders |
| `list_documents`, `switch_document`, `close_document`, `copy_from_document` | Several sprites can be open at once (up to 16), each in its own tab with its own undo history. `list_documents` shows them and marks the active one; `switch_document` makes one active (by id or name); `close_document` closes one (refuses unsaved changes unless `discard`); `copy_from_document` copies cels from another open sprite into the active one as one undo step, with an offset, and leaves the source unchanged. `transparent=skip` (default) leaves the target's pixels where the source is transparent (semi-transparent pixels are blended over); `transparent=replace` overwrites them |
| `draw` | A batch of pixels, lines, rectangles, ellipses, fills and clears as one undo step; any op can be dithered 25/50/75%. `on_error` skip (default) draws the valid ops and reports each invalid one; `abort` draws nothing if any op is invalid |
| `draw_text` | Text in a pixel font (small 3x5, regular 5x7, bold 9x11) with scale, outline and drop shadow |
| `gradient_fill` | Dithered, palette-only gradient (linear, radial, distance; optional repeat) from colours, a palette range or a colour cycle's slots |
| `pixelate_image` | Turn a picture file into pixel art on a cel: shrinks it to fit (keeping its proportions), optionally removes a plain background, and limits it to a palette (built from the picture, or the current one) with optional Bayer dither. `fit` (contain, cover, stretch, none), `anchor` (where it sits and which part is kept when cropping), `x` / `y` (top-left corner, may be off the canvas) and `upscale` (false keeps a small picture at its size) place it |
| `outline`, `drop_shadow` | Outline (outer or inner) or hard shadow of a layer or region, in one frame or all |
| `paint_rows`, `get_pixels` | Write or read pixels as text rows with a character-to-colour legend |
| `view_frame`, `view_animation` | PNG previews of one frame (or a region, or at a colour cycling time), or all frames side by side, for Claude to check its work; `save_to` also writes the full-size PNG to a file |
| `add_frame`, `copy_frames`, `delete_frame`, `move_frame`, `set_frame_duration` | Timeline editing (`add_frame` can duplicate a frame or add a linked one; `copy_frames` repeats a range of frames, `times` times, in one undo step; use it for repeating an animation cycle) |
| `link_cels`, `unlink_cel` | Share one cel of a layer across frames, or give a frame its own copy |
| `set_tag`, `remove_tag`, `tween_layer` | Named frame ranges; move a layer over frames |
| `copy_cel`, `shift_cel` | Copy a cel to another frame or layer, or move its pixels |
| `add_layer`, `duplicate_layer`, `delete_layer`, `move_layer`, `merge_down`, `set_layer` | Layer stack, name, visibility, opacity, lock, blend mode and group |
| `add_reference_image` | A locked, half-transparent tracing layer from an image file, never exported |
| `resize_canvas`, `flip`, `rotate`, `set_palette`, `replace_color` | Whole-sprite changes; `replace_color` is a palette swap across every frame and layer |
| `add_color_cycle`, `set_color_cycle`, `remove_color_cycle` | Colour cycling over a range of palette slots, with ping-pong and offset |
| `view_stack`, `export_model` | Preview the sprite stacked into a 3D model from several angles, and export it as `.glb` (voxels or planes, optionally with a viewer page) |
| `set_stack_rig`, `get_stack_rig`, `remove_stack_rig` | Set, read or remove the rig: bones with pivots and parents, and the layers each one draws |
| `set_stack_animation`, `remove_stack_animation` | Add or replace a named animation (keys `{t, bone, r, d}`, looping or holding), or remove one |
| `view_stack_pose` | PNG of the rig posed at up to 12 times (one animation, or the rest pose), with the joints marked |
| `set_active`, `undo`, `redo` | Show a frame or layer to the user; step the history |

**Skill for AI assistants:** [`docs/skill/SKILL.md`](docs/skill/SKILL.md) teaches an AI how to use these tools well: ask for a reference first, work one step at a time and look at every step with `view_frame`, hue-shifted palettes, dither only where colour bands meet, and when to use colour cycling or the wind rig instead of drawing extra frames. In Claude Code, copy the folder to `~/.claude/skills/pixel-studio/` (on Windows, `%USERPROFILE%\.claude\skills\pixel-studio\`). The ideas come from [Codixel](https://github.com/mankidev/codixel) (MIT).

Notes:
- Set the `PIXELARTSTUDIO_MCP_PORT` environment variable to use another port, and update the URL in your client to match.
- There is no authentication. The server only listens on the loopback interface and refuses requests from browser pages on other origins, but any program on your computer can call it.
- Tool calls never show dialogs. `new_sprite` and `open_file` refuse to replace a sprite with unsaved changes unless Claude passes `discard_changes`. With `new_tab=false` they replace the active sprite, with the same check. `close_document` refuses an unsaved sprite unless Claude passes `discard`.
- The app now needs the ASP.NET Core runtime (`Microsoft.AspNetCore.App`) as well as the Windows Desktop runtime.

## Shortcuts

| Keys | Action |
| --- | --- |
| B / E / G / I | Pencil / Eraser / Fill / Eyedropper |
| L / U / O / M | Line / Rectangle / Ellipse / Select |
| H / D / T | Dither brush / Gradient / Text |
| X | Swap primary and secondary colour |
| [ / ] | Brush size down / up |
| , / . | Previous / next frame |
| P or F5 | Play / pause |
| F6 | Colour cycling on / off |
| Arrow keys | Nudge the selection by one pixel |
| Ctrl+Z, Ctrl+Y (Ctrl+Shift+Z) | Undo, redo |
| Ctrl+X / C / V | Cut / copy / paste |
| Ctrl+A, Ctrl+D, Esc | Select all, deselect |
| Del | Clear the selection |
| Enter | Place a pasted or moved selection |
| Ctrl+N / O / S, Ctrl+Shift+S | New / open / save, save as |
| Ctrl+E | Export |
| Ctrl+W | Close the tab (asks first if the sprite has unsaved changes) |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Ctrl+M | 3D model (sprite stack) window |
| Ctrl+wheel, Ctrl++ / Ctrl+-, Ctrl+0, Ctrl+1 | Zoom around the cursor, zoom in / out, fit, actual size |
| Ctrl+G | Pixel grid on / off |
| Middle-drag or Space+drag, Shift+wheel | Pan, scroll sideways |

## Build and run

```
dotnet build PixelArtStudio.slnx
dotnet test
dotnet run --project src/PixelArtStudio
```

You can also pass a file to open: `dotnet run --project src/PixelArtStudio -- sprite.pxs`.

## Project layout

- `src/PixelArtStudio.Core`: the model, drawing algorithms, undo history and file import/export. Plain `net10.0` with no WPF, so it is unit-tested.
- `src/PixelArtStudio.Mcp`: the MCP server (official `ModelContextProtocol.AspNetCore` SDK, Streamable HTTP). Its tools work through the small `IStudioEditor` interface, so they are unit-tested without WPF.
- `src/PixelArtStudio`: the WPF app (MVVM with CommunityToolkit.Mvvm, Fluent dark theme). `MainViewModel` implements `IStudioEditor`, and tool calls run on the UI thread.
- `tests/PixelArtStudio.Tests`: xUnit tests for the Core and MCP projects.

## Installer

Download `PixelStudio-<version>-x64.msi` from the [Releases](https://github.com/djgene01/PixelArtStudio/releases) page. It is self-contained, so no .NET runtime is needed, and it adds a Start menu shortcut and opens `.pxs` files.

To build it yourself (needs the [WiX Toolset](https://wixtoolset.org) CLI with its UI extension, and a Six Labors licence file, see below):
```
wix extension add -g WixToolset.UI.wixext
dotnet publish src/PixelArtStudio -c Release -r win-x64 --self-contained -p:Version=1.5.0 -p:SixLaborsLicenseFile=<path to sixlabors.lic> -o artifacts/publish
wix build installer/Package.wxs -arch x64 -ext WixToolset.UI.wixext -d Version=1.5.0 -d PublishDir=<full path to artifacts/publish> -o artifacts/PixelStudio-1.5.0-x64.msi
```

The app icon, the splash screen and the installer images were drawn in Pixel Studio. Their sources are in `art/` (`icon-16.pxs`, `icon-32.pxs`, `installer-dialog.pxs`, `installer-banner.pxs`) and `src/PixelArtStudio/Assets/splash.pxs`; open them in the app to see their layers and colour cycles.

## Licence

Pixel Studio is released under the [MIT licence](LICENSE).

## ImageSharp licence

Image encoding and decoding use [SixLabors.ImageSharp](https://github.com/SixLabors/ImageSharp) 3.2.0, which is under the Six Labors Split License.

Since 3.2, the package checks for a licence key at build time:
- **Debug builds** work without a key and show a "No Six Labors license found" warning.
- **Release builds** fail until a key is configured.

To configure one, get a key from <https://sixlabors.com/pricing/> and then do one of the following:
- Set the `SixLaborsLicenseKey` MSBuild property.
- Set `SixLaborsLicenseFile`.
- Put a `sixlabors.lic` file in the project.

Older 3.1.x versions don't have this check, but they have known security advisories, so they are not used.
