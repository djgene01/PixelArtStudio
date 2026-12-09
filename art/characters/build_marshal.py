"""Builds "Pip the flag marshal", a rigged test character, in a running Pixel Studio (through its MCP server).

    python build_marshal.py                         # builds, saves marshal.pxs and exports marshal.glb
    python build_marshal.py --check                 # also saves pose images to %TEMP%\\marshal-check
    python build_marshal.py --url http://127.0.0.1:47831/mcp

Canvas 32 x 24: x across (the character's LEFT is +X), canvas row z with the bottom row at the front (+Z).
Frame y is the height slice: frame 0 is the feet, frame 43 the top of the cap.
Each layer is one rigid part; the rig in RIG gives each part its bone and pivot.
"""
import argparse
import base64
import json
import os
import string
import sys
import tempfile
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
MCP = 'http://127.0.0.1:47821/mcp'
W, D, H = 32, 24, 44
PXS = os.path.join(HERE, 'marshal.pxs')
GLB = os.path.join(HERE, 'marshal.glb')

# ---- Palette -------------------------------------------------------------------------------------------------------
PALETTE = {
    'boot': '1e1e24', 'trouser': '2b3a67', 'belt': '3b2a1e', 'vest': 'f28a2e', 'stripe': 'f2e94e',
    'shirt': 'e8e8e8', 'skin': 'f0b48c', 'eye': '1a1a1a', 'cap': 'd8342c', 'pole': '8a5a2e',
    'flag_a': 'ffffff', 'flag_b': '111111', 'mouth': '9a4a3a',
}
C = {name: '#' + hex_ for name, hex_ in PALETTE.items()}

# ---- Layers: inclusive ranges (x, z, y) ----------------------------------------------------------------------------
LAYERS = ['leg_r', 'leg_l', 'hips', 'torso', 'head', 'upper_arm_l', 'forearm_l', 'upper_arm_r', 'forearm_r']


def box(voxels, x0, x1, z0, z1, y0, y1, colour):
    """Fills the inclusive box, clipped to the canvas."""
    for x in range(max(0, x0), min(W - 1, x1) + 1):
        for z in range(max(0, z0), min(D - 1, z1) + 1):
            for y in range(max(0, y0), min(H - 1, y1) + 1):
                voxels[(x, y, z)] = colour


def sculpt():
    """Returns one {(x, y, z): colour} dict per layer, in LAYERS order."""
    layers = [dict() for _ in LAYERS]

    v = layers[0]  # leg_r
    box(v, 9, 14, 9, 17, 0, 3, C['boot'])
    box(v, 10, 14, 10, 15, 4, 15, C['trouser'])

    v = layers[1]  # leg_l (mirror of leg_r: x -> 31 - x)
    box(v, 17, 22, 9, 17, 0, 3, C['boot'])
    box(v, 17, 21, 10, 15, 4, 15, C['trouser'])

    v = layers[2]  # hips
    box(v, 9, 22, 10, 15, 16, 18, C['trouser'])
    box(v, 9, 22, 10, 15, 19, 19, C['belt'])

    v = layers[3]  # torso: shirt-coloured box, vest over it, stripes, shirt collar at the top front
    box(v, 8, 23, 9, 16, 20, 31, C['vest'])
    box(v, 8, 23, 9, 16, 23, 23, C['stripe'])
    box(v, 8, 23, 9, 16, 27, 27, C['stripe'])
    box(v, 14, 17, 15, 16, 29, 31, C['shirt'])

    v = layers[4]  # head
    box(v, 11, 20, 9, 16, 32, 39, C['skin'])
    box(v, 13, 13, 16, 16, 36, 37, C['eye'])
    box(v, 18, 18, 16, 16, 36, 37, C['eye'])
    box(v, 15, 16, 16, 16, 34, 34, C['mouth'])
    box(v, 10, 21, 9, 16, 40, 42, C['cap'])
    box(v, 11, 20, 17, 19, 40, 40, C['cap'])

    v = layers[5]  # upper_arm_l (sleeve)
    box(v, 24, 26, 11, 14, 24, 31, C['vest'])
    box(v, 24, 26, 11, 14, 27, 27, C['stripe'])

    v = layers[6]  # forearm_l, hand
    box(v, 24, 26, 11, 14, 17, 23, C['shirt'])
    box(v, 24, 26, 11, 14, 15, 16, C['skin'])

    v = layers[7]  # upper_arm_r (sleeve)
    box(v, 5, 7, 11, 14, 24, 31, C['vest'])
    box(v, 5, 7, 11, 14, 27, 27, C['stripe'])

    v = layers[8]  # forearm_r, hand, flag pole and chequered flag
    box(v, 5, 7, 11, 14, 17, 23, C['shirt'])
    box(v, 5, 7, 11, 14, 15, 16, C['skin'])
    box(v, 6, 6, 15, 23, 15, 15, C['pole'])
    for z in range(19, 24):
        for y in range(9, 15):
            colour = C['flag_a'] if (z // 2 + y // 2) % 2 == 0 else C['flag_b']
            v[(6, y, z)] = colour
    return layers


# ---- Rig and animations --------------------------------------------------------------------------------------------
RIG = {
    'bones': [
        {'name': 'hips', 'pivot': [16, 17, 12.5], 'layers': [2]},
        {'name': 'leg_r', 'parent': 'hips', 'pivot': [12, 16, 12.5], 'layers': [0]},
        {'name': 'leg_l', 'parent': 'hips', 'pivot': [19.5, 16, 12.5], 'layers': [1]},
        {'name': 'torso', 'parent': 'hips', 'pivot': [16, 20, 12.5], 'layers': [3]},
        {'name': 'head', 'parent': 'torso', 'pivot': [16, 32, 12.5], 'layers': [4]},
        {'name': 'upper_arm_l', 'parent': 'torso', 'pivot': [25, 30, 12.5], 'layers': [5]},
        {'name': 'forearm_l', 'parent': 'upper_arm_l', 'pivot': [25, 23.5, 12.5], 'layers': [6]},
        {'name': 'upper_arm_r', 'parent': 'torso', 'pivot': [6, 30, 12.5], 'layers': [7]},
        {'name': 'forearm_r', 'parent': 'upper_arm_r', 'pivot': [6, 23.5, 12.5], 'layers': [8]},
    ],
}


def K(t, bone, r=None, d=None):
    """One key: time in ms, bone, rotation [x, y, z] in degrees, offset [x, up, z] in voxels."""
    key = {'t': t, 'bone': bone}
    if r is not None:
        key['r'] = r
    if d is not None:
        key['d'] = d
    return key


def rx(t, bone, angle):
    return K(t, bone, r=[angle, 0, 0])


def ry(t, bone, angle):
    return K(t, bone, r=[0, angle, 0])


def rz(t, bone, angle):
    return K(t, bone, r=[0, 0, angle])


ANIMATIONS = [
    ('idle', True, [
        rx(0, 'torso', 0), rx(1000, 'torso', 3), rx(2000, 'torso', 0),
        ry(0, 'head', 0), ry(500, 'head', 15), ry(1000, 'head', 0), ry(1500, 'head', -15), ry(2000, 'head', 0),
        rz(0, 'upper_arm_l', 0), rz(1000, 'upper_arm_l', 3), rz(2000, 'upper_arm_l', 0),
        rz(0, 'upper_arm_r', 0), rz(1000, 'upper_arm_r', -3), rz(2000, 'upper_arm_r', 0),
        K(0, 'hips', d=[0, 0, 0]), K(1000, 'hips', d=[0, -0.5, 0]), K(2000, 'hips', d=[0, 0, 0]),
    ]),
    ('walk', True, [
        rx(0, 'leg_l', -25), rx(400, 'leg_l', 25), rx(800, 'leg_l', -25),
        rx(0, 'leg_r', 25), rx(400, 'leg_r', -25), rx(800, 'leg_r', 25),
        rx(0, 'upper_arm_l', 20), rx(400, 'upper_arm_l', -20), rx(800, 'upper_arm_l', 20),
        rx(0, 'upper_arm_r', -20), rx(400, 'upper_arm_r', 20), rx(800, 'upper_arm_r', -20),
        rx(0, 'forearm_l', -15), rx(800, 'forearm_l', -15),
        rx(0, 'forearm_r', -15), rx(800, 'forearm_r', -15),
        K(0, 'hips', d=[0, 0, 0]), K(200, 'hips', d=[0, 1, 0]), K(400, 'hips', d=[0, 0, 0]),
        K(600, 'hips', d=[0, 1, 0]), K(800, 'hips', d=[0, 0, 0]),
        ry(0, 'torso', 4), ry(400, 'torso', -4), ry(800, 'torso', 4),
    ]),
    ('wave', True, [
        rz(0, 'upper_arm_r', -150), rz(1200, 'upper_arm_r', -150),
        rz(0, 'forearm_r', -20), rz(300, 'forearm_r', 20), rz(600, 'forearm_r', -20),
        rz(900, 'forearm_r', 20), rz(1200, 'forearm_r', -20),
        K(0, 'head', r=[-5, -10, 0]), K(1200, 'head', r=[-5, -10, 0]),
        K(0, 'torso', r=[0, 0, 3]), K(1200, 'torso', r=[0, 0, 3]),
        K(0, 'upper_arm_l', r=[0, 0, 0]), K(1200, 'upper_arm_l', r=[0, 0, 0]),
    ]),
    ('cheer', False, [
        rz(0, 'upper_arm_l', 0), rz(300, 'upper_arm_l', 165), rz(900, 'upper_arm_l', 165),
        rz(0, 'upper_arm_r', 0), rz(300, 'upper_arm_r', -165), rz(900, 'upper_arm_r', -165),
        K(0, 'hips', d=[0, 0, 0]), K(450, 'hips', d=[0, 3, 0]), K(900, 'hips', d=[0, 0, 0]),
    ]),
]

# ---- Pixel Studio --------------------------------------------------------------------------------------------------
_request = 0


def call(tool, **arguments):
    global _request
    _request += 1
    body = json.dumps({'jsonrpc': '2.0', 'id': _request, 'method': 'tools/call',
                       'params': {'name': tool, 'arguments': arguments}}).encode()
    request = urllib.request.Request(MCP, body, {'Content-Type': 'application/json', 'Accept': 'application/json, text/event-stream'})
    text = urllib.request.urlopen(request, timeout=120).read().decode()
    if text.lstrip().startswith(('event:', 'data:')):
        text = [line[5:] for line in text.splitlines() if line.startswith('data:')][-1]
    reply = json.loads(text)
    if 'error' in reply or reply['result'].get('isError'):
        raise RuntimeError(f'{tool}: {json.dumps(reply)[:600]}')
    return reply['result']['content']


def build():
    layers = sculpt()
    chars = dict(zip(C.values(), string.ascii_letters + string.digits))
    call('new_sprite', width=W, height=D, frames=H, discard_changes=True)
    call('set_palette', colors=[C[name] for name in PALETTE])
    call('set_layer', layer=0, name=LAYERS[0])
    for name in LAYERS[1:]:
        call('add_layer', name=name)
    for index, voxels in enumerate(layers):
        for y in range(H):
            rows = [''.join(chars.get(voxels.get((x, y, z)), '.') for x in range(W)) for z in range(D)]
            if any(c != '.' for row in rows for c in row):
                legend = {char: colour for colour, char in chars.items() if any(char in row for row in rows)}
                call('paint_rows', x=0, y=0, rows=rows, legend=legend, frame=y, layer=index)
    call('set_active', frame=0, layer=0)
    call('set_stack_rig', rig=json.dumps(RIG))
    for name, loop, keys in ANIMATIONS:
        call('set_stack_animation', name=name, keys=json.dumps(keys), loop=loop)
    call('save', path=PXS)
    for item in call('export_model', path=GLB, voxel_size=0.05, write_viewer=True):
        if item.get('type') == 'text':
            print(item['text'])


def check(folder):
    """Draws the rest pose from two sides and every animation, saving each image as a PNG."""
    os.makedirs(folder, exist_ok=True)
    jobs = [('rest-yaw30', dict(times_ms=[0], yaw=30)), ('rest-yaw200', dict(times_ms=[0], yaw=200))]
    jobs += [(f'{name}-yaw30', dict(animation=name, yaw=30)) for name, _, _ in ANIMATIONS]
    for label, arguments in jobs:
        images = [item for item in call('view_stack_pose', **arguments) if item.get('type') == 'image']
        if not images:
            raise RuntimeError(f'{label}: no image in the reply')
        path = os.path.join(folder, label + '.png')
        with open(path, 'wb') as f:
            f.write(base64.b64decode(images[0]['data']))
        print('saved', path)


def main():
    global MCP
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--url', default=MCP, help='Pixel Studio MCP endpoint')
    parser.add_argument('--check', action='store_true', help='also save pose images to %%TEMP%%\\marshal-check')
    args = parser.parse_args()
    MCP = args.url
    build()
    print('built', PXS, GLB)
    if args.check:
        check(os.path.join(tempfile.gettempdir(), 'marshal-check'))
    return 0


if __name__ == '__main__':
    sys.exit(main())
