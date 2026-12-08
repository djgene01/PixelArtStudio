"""Builds the rally car in a running Pixel Studio (through its MCP server) and assembles the game model.

    python build_rally_car.py            # replaces the open sprite; refuses if it has unsaved changes
    python build_rally_car.py gravel     # the raised gravel-stage version

Writes NAME.pxs, NAME-body.pxs, NAME-wheel.pxs, NAME.glb and NAME-demo.html next to this file, where NAME is
rally-car or rally-car-gravel.
Car space: x across (0..39, +x is the car's LEFT), y up (0 is the ground), z along (0 rear .. 75 front).
"""
import base64
import json
import math
import os
import string
import struct
import sys
import tempfile
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
MCP = 'http://127.0.0.1:47821/mcp'

W, L = 40, 76
AXIS = 20.0                     # centre line between x = 19 and x = 20
FRONT_AXLE, REAR_AXLE = 60, 15  # z of the wheel centres
WHEEL_R, WHEEL_W = 7, 6
WHEEL_X = 15                    # wheel centre, voxels either side of the centre line
VOXEL = 0.055                   # metres per voxel: the car is about 4.2 m long

# ---- Colours -------------------------------------------------------------------------------------------------------
WHITE, WHITE_HI, WHITE_LO = '#E4E9F0', '#F7F9FC', '#BCC5D6'
RED, RED_HI = '#D7263D', '#EF4456'
NAVY, NAVY_HI = '#1B2A5C', '#2B418A'
YELLOW = '#FFC531'
BLACK, TRIM, TRIM_HI = '#101218', '#1E212A', '#3A404D'
CHROME = '#C3CAD6'
GLASS, GLASS_HI = '#1D3150', '#4E7DB0'
# Lamp colours are used by nothing else: the assembler gives them their own glowing materials.
HEAD, HEAD_HI = '#FFF2B0', '#FFFDEB'
INDICATOR = '#FF8A14'
TAIL, TAIL_HI = '#E8102A', '#FF4A58'
REVERSE = '#EEF6FF'
FLAP = '#A80F27'
TYRE, TYRE_HI = '#17181D', '#2A2D35'
GOLD, GOLD_HI = '#E3A21C', '#FFD760'
DISC, CALIPER = '#4A505C', '#C8202F'

ROOF = 28
# A wheel face: R rim lip, S spoke, H hub nut, . gap; blank cells are tyre.
RIM = ["  RRRR  ",
       " R.SS.R ",
       "RS.SS.SR",
       "RSSHHSSR",
       "RSSHHSSR",
       "RS.SS.SR",
       " R.SS.R ",
       "  RRRR  "]
DIGITS = {
    7: ["#####", "....#", "...#.", "..#..", ".#...", ".#...", ".#..."],
    3: ["####.", "....#", "....#", ".###.", "....#", "....#", "####."],
    5: ["#####", "#....", "####.", "....#", "....#", "#...#", ".###."],
    9: [".###.", "#...#", "#...#", ".####", "....#", "...#.", ".##.."],
}
number = DIGITS[7]

# The gravel version: the body rides higher on its springs, with a sump guard, longer flaps, mud and knobbly tyres.
GRAVEL_LIFT = 3
MUD, MUD_DARK = '#8A6844', '#664C32'
GUARD, GUARD_DARK = '#9BA3B1', '#5C6371'
SPRING = '#F0512D'
RIM_WHITE, RIM_SHADE = '#F2F4F8', '#C3CAD8'

# Other colour schemes, as replacements for the red and blue of the original livery.
LIVERIES = {
    'red': {},
    'green': {RED: '#2E9E4B', RED_HI: '#47BE64', NAVY: '#17322A', NAVY_HI: '#25503F', FLAP: '#1F7A38'},
    'orange': {RED: '#F0720F', RED_HI: '#FF9230', NAVY: '#26282F', NAVY_HI: '#3C404B', FLAP: '#C2560A', YELLOW: '#25C2D6'},
    'purple': {RED: '#8F45C9', RED_HI: '#AC62E4', NAVY: '#2B1B4A', NAVY_HI: '#432C70', FLAP: '#6D2FA0', YELLOW: '#4BE0A0'},
}


def lerp(a, b, t):
    return a + (b - a) * max(0.0, min(1.0, t))


# ---- Body ----------------------------------------------------------------------------------------------------------
def deck_top(z):
    """Highest voxel of the lower body (belt line at the back, falling bonnet at the front)."""
    if z <= 2:
        return 15
    if z <= 52:
        return 17
    if z <= 70:
        return int(round(lerp(17, 15, (z - 52) / 18)))
    return {71: 14, 72: 14, 73: 12}.get(z, -1)


def arch_distance(z, y):
    return min(math.hypot(z + 0.5 - axle, y + 0.5 - WHEEL_R) for axle in (FRONT_AXLE, REAR_AXLE))


def flared(z, y):
    """The boxed-out rally arches: full width over each wheel, tapering out towards the sills."""
    reach = 8.6 + max(0, 15 - y) * 0.3
    return y <= 16 and 2 < z < 72 and any(abs(z + 0.5 - axle) <= reach for axle in (FRONT_AXLE, REAR_AXLE))


def half_width(z, y):
    hw = 16.5
    if z <= 2:
        hw = 15.5
    if z >= 68:
        hw = lerp(16.5, 14.5, (z - 68) / 5)
    if y == 4:
        hw -= 1
    if y == deck_top(z):
        hw -= 1
    if flared(z, y):
        hw = 17.5 if y == 16 else 18.5
    return hw


def stripe_line(z):
    return 6.0 + (52 - z) * 0.21


def shade(colour, amount):
    return '#' + ''.join(f'{round(int(colour[i:i + 2], 16) * amount):02X}' for i in (1, 3, 5))


def side_colour(z, y):
    if y <= 5:
        return TRIM
    line = stripe_line(z)
    if line <= y < line + 4:
        return RED_HI if y >= line + 3 else RED
    if line - 1.2 <= y < line:
        return YELLOW
    if line + 5 <= y < line + 6.2:
        return NAVY
    if y <= 7:
        return NAVY
    if y == deck_top(z):
        return WHITE_HI
    return WHITE_LO if y <= 9 else WHITE


def door_colour(z, y, left):
    """Shut lines, handle and the competition number on both doors."""
    if 33 <= z <= 43 and 7 <= y <= 16:
        if z in (33, 43) or y in (7, 16):
            if y == 7 and z not in (33, 43):
                pass
            else:
                return BLACK
        # Read correctly from outside: on the left side the screen's right is towards the rear.
        u = (41 - z) if left else (z - 35)
        v = 14 - y
        if 0 <= u < 5 and 0 <= v < 7 and number[v][u] == '#':
            return BLACK
        return WHITE_HI
    if z in (27, 49) and 6 <= y <= 16:
        return shade(side_colour(z, y), 0.72)
    if 29 <= z <= 31 and y == 15:
        return TRIM
    return None


def front_colour(dx, y):
    if 8 <= dx <= 13.5 and 8 <= y <= 11:
        if y in (8,) or dx < 8.6:
            return BLACK
        return HEAD_HI if 10 <= dx <= 12 and y == 10 else HEAD
    if 14 <= dx <= 15.5 and 9 <= y <= 11:
        return INDICATOR
    if dx <= 7 and 8 <= y <= 11:
        return TRIM_HI if y in (9, 11) and dx < 6 else BLACK
    if dx <= 10.5 and 5 <= y <= 6:
        return BLACK
    if 12.5 <= dx <= 13.5 and 5 <= y <= 6:
        return HEAD                       # fog lamps
    if y <= 6:
        return NAVY
    if y == 7:
        return RED
    return WHITE


def rear_colour(dx, y):
    if 10 <= dx <= 15 and 11 <= y <= 14:
        if dx <= 11 and y <= 12:
            return REVERSE
        return TAIL_HI if y == 14 else TAIL
    if dx <= 6 and 10 <= y <= 13:
        if y in (11, 12) and dx <= 4.5 and int(dx + 0.5) % 2 == 1:
            return BLACK                  # plate lettering
        return YELLOW
    if y <= 7:
        return TRIM
    if y <= 9:
        return NAVY
    if y >= 15:
        return RED
    return WHITE


def deck_colour(dx, z):
    """The top of the bonnet and the rear deck."""
    if 54 <= z <= 69:
        if 2.5 <= dx <= 4.5:
            return RED
        if dx <= 9.5:
            return TRIM
        if 12.5 <= dx <= 13.5:
            return RED
    if z >= 70:
        return WHITE if dx > 4.5 or dx < 2.5 else RED
    return WHITE_HI


def build_body():
    v = {}
    for z in range(1, 74):
        for y in range(4, deck_top(z) + 1):
            hw = half_width(z, y)
            for x in range(W):
                dx = abs(x + 0.5 - AXIS)
                if dx > hw:
                    continue
                arch = arch_distance(z, y)
                if arch <= 8.3 and dx > 11:
                    continue              # wheel well
                if arch <= 9.6 and dx > 14:
                    colour = TRIM         # arch trim
                elif dx > 8 and arch <= 9.4 and y < deck_top(z):
                    colour = BLACK
                elif y == 4 and dx < half_width(z, y) - 1.5 and 2 < z < 71:
                    colour = TRIM         # underside
                elif z >= 71:
                    colour = front_colour(dx, y)
                elif z <= 2:
                    colour = rear_colour(dx, y)
                elif dx >= half_width(z, y) - 1.5 or (y < deck_top(z) - 1 and dx >= 14.5):
                    colour = door_colour(z, y, x >= AXIS) or side_colour(z, y)
                else:
                    colour = deck_colour(dx, z)
                v[x, y, z] = colour

    # Bonnet vents: two recessed, dark slots with slats.
    for z in range(58, 64):
        for x in range(W):
            dx = abs(x + 0.5 - AXIS)
            if 5.5 <= dx <= 8.5:
                top = deck_top(z)
                if z % 2 == 0:
                    v.pop((x, top, z), None)
                    v[x, top - 1, z] = BLACK
                else:
                    v[x, top, z] = TRIM_HI

    build_cabin(v)
    build_roof(v)
    build_wing(v)
    build_details(v)
    return v


def cabin_limits(y):
    """Rear and front end of the cabin at height y (raked hatch and windscreen) and its half width."""
    t = (y - 18) / (ROOF - 18)
    rear = int(round(lerp(5, 14, t)))
    front = int(round(lerp(54, 42, t)))
    hw = 15.5 if y <= 20 else 14.5 if y <= 24 else 13.5
    return rear, front, hw


def build_cabin(v):
    for y in range(18, ROOF + 1):
        rear, front, hw = cabin_limits(y)
        for z in range(rear, front):
            for x in range(W):
                dx = abs(x + 0.5 - AXIS)
                if dx > hw:
                    continue
                side = dx > hw - 1.5
                glazed = 19 <= y < ROOF
                colour = WHITE
                if y == 18:
                    colour = BLACK if side or z >= front - 3 else WHITE
                elif glazed and z >= front - 3:               # windscreen between white A pillars
                    if not side:
                        k = x + y * 2
                        colour = GLASS_HI if k in (50, 51, 52, 53, 57, 58) else GLASS
                        if y == ROOF - 1:
                            colour = RED                      # sun strip
                elif glazed and z <= rear + 2 and not side:   # rear window
                    colour = BLACK if dx > hw - 2.5 else GLASS_HI if x + y * 2 in (56, 57, 58) else GLASS
                elif side:
                    if glazed and rear + 9 <= z <= front - 5:
                        if 28 <= z <= 30:
                            colour = BLACK                    # B pillar
                        elif y == ROOF - 1 or z in (rear + 9, front - 5):
                            colour = BLACK                    # window seals
                        else:
                            colour = GLASS_HI if z - y in (14, 15, 16, 19) else GLASS
                    elif z < rear + 9 and glazed:
                        colour = RED                          # C pillar flash
                v[x, y, z] = colour


def build_roof(v):
    rear, front, _ = cabin_limits(ROOF)
    for (x, y, z) in [k for k in v if k[1] == ROOF]:
        dx = abs(x + 0.5 - AXIS)
        colour = NAVY
        if z >= front - 2:
            colour = RED
        elif dx >= 11:
            colour = WHITE
        # Competition number on a white panel, upright for the chase camera behind the car.
        if 20 <= z <= 32 and dx <= 5.5:
            colour = WHITE_HI
            u = (22 - x)                  # screen right is -x seen from behind
            w = (29 - z)                  # screen up is +z
            if 0 <= u < 5 and 0 <= w < 7 and number[w][u] == '#':
                colour = BLACK
        v[x, y, z] = colour
    # The roof intake scoop.
    for z in range(35, 41):
        for x in range(W):
            dx = abs(x + 0.5 - AXIS)
            if dx <= 3.5:
                v[x, ROOF + 1, z] = BLACK if z == 40 and dx <= 2.5 else RED
                if 36 <= z <= 39:
                    v[x, ROOF + 2, z] = BLACK if z == 39 and dx <= 1.5 else RED_HI
    # Antenna.
    for y in range(ROOF + 1, ROOF + 6):
        v[14, y, 17] = BLACK
    v[14, ROOF + 6, 17] = FLAP


def build_wing(v):
    base = ROOF - 2
    for x in range(W):
        dx = abs(x + 0.5 - AXIS)
        if dx <= 15.5:
            for z in range(2, 9):
                v[x, base, z] = NAVY
                if z <= 7:
                    v[x, base + 1, z] = WHITE_HI if z == 2 else RED
        if 15.5 < dx <= 17.5:             # end plates
            for z in range(1, 10):
                for y in range(base - 2, base + 4):
                    if (y == base + 3 and z >= 8) or (y == base - 2 and z >= 7):
                        continue
                    v[x, y, z] = WHITE_HI if y == base + 1 else NAVY
        if 7.5 <= dx <= 9.5:              # struts down onto the hatch
            for y in range(18, base):
                for z in range(5, 8):
                    if (x, y, z) not in v and (z >= 6 or y >= 21):
                        v[x, y, z] = BLACK


def build_details(v):
    for x in range(W):
        dx = abs(x + 0.5 - AXIS)
        # Front splitter.
        for z in range(68, 76):
            if dx <= (16.5 if z <= 73 else 14.5) and arch_distance(z, 3) > 8.3:
                v[x, 3, z] = RED if z == 75 else BLACK
        # Rally lamp pod: four round lamps in a black housing on the nose.
        if dx <= 12.5:
            for z in (72, 73, 74):
                for y in range(12, 17):
                    if (y == 16 and (dx > 11.5 or z == 74)) or (z == 72 and (x, y, z) in v):
                        continue
                    v[x, y, z] = BLACK
            for y in range(12, 17):
                for centre in (3.5, 9.5):
                    a, b = int(abs(dx - centre)), abs(y - 14)
                    if a > 2 or (a == 2 and b == 2):
                        continue
                    v[x, y, 75] = HEAD_HI if a + b == 0 else HEAD if a <= 1 and b <= 1 else CHROME
        # Door mirrors on short stalks.
        if 15.5 <= dx <= 16.5:
            v[x, 18, 50] = BLACK
        if 16.5 < dx <= 19.5:
            for y in range(18, 21):
                for z in (49, 50):
                    if z == 50 and dx > 18.5:
                        continue
                    v[x, y, z] = CHROME if z == 49 and y == 19 else NAVY if y == 18 else RED
        # Mud flaps behind every wheel.
        if 12.5 <= dx <= 17.5:
            for axle in (FRONT_AXLE, REAR_AXLE):
                for z in (axle - 10, axle - 9):
                    for y in range(2, 8):
                        if y >= 6 and arch_distance(z, y) <= 8.3:
                            continue
                        v[x, y, z] = WHITE if y == 4 and z == axle - 10 else FLAP
    # Twin-lip exhaust on the right-hand side.
    for x in range(9, 13):
        for y in range(4, 8):
            for z in (0, 1):
                corner = x in (9, 12) and y in (4, 7)
                if not corner:
                    v[x, y, z] = BLACK if z == 0 and x in (10, 11) and y in (5, 6) else CHROME


# ---- Wheel ---------------------------------------------------------------------------------------------------------
def build_wheel(gravel=False):
    """One wheel, x = 0..5 across, y and z = 0..13. Both faces carry the rim, so it fits either side."""
    v = {}
    for x in range(WHEEL_W):
        outer = x in (0, WHEEL_W - 1)
        for y in range(2 * WHEEL_R):
            for z in range(2 * WHEEL_R):
                a, b = z + 0.5 - WHEEL_R, y + 0.5 - WHEEL_R
                r = math.hypot(a, b)
                angle = math.degrees(math.atan2(b, a)) % 360
                if r > WHEEL_R + 0.05 or (outer and r > 6.5):
                    continue
                row, column = y - 3, z - 3
                rim = RIM[row][column] if 0 <= row < len(RIM) and 0 <= column < len(RIM) else ' '
                if rim == ' ':
                    colour = TYRE
                    if not outer and r > 6.0 and int(angle // 20) % 2 == 0:
                        colour = TYRE_HI                       # tread blocks
                    if outer and r > 5.4 and (angle % 180) < 45:
                        colour = TYRE_HI                       # sidewall lettering
                elif outer:
                    if rim == '.':
                        continue                               # recessed between the spokes
                    colour = {'R': GOLD_HI, 'S': GOLD, 'H': CHROME}[rim]
                elif x in (1, WHEEL_W - 2):
                    colour = CALIPER if r > 2.0 and 20 <= angle <= 80 else DISC
                else:
                    colour = TYRE
                if gravel:
                    sector = int(angle // 30) % 2
                    if r > 6.1 and sector == 1:
                        continue                               # knobbly tread blocks
                    if rim != ' ' and outer:
                        colour = {'R': RIM_WHITE, 'S': RIM_SHADE, 'H': GOLD}[rim]
                    elif colour in (TYRE, TYRE_HI) and noise(x, y, z) < 0.12:
                        colour = MUD_DARK
                v[x, y, z] = colour
    return v


def noise(x, y, z):
    """A repeatable pseudo-random number from 0 to 1 for a voxel."""
    n = (x * 73856093) ^ (y * 19349663) ^ (z * 83492791)
    n = (n ^ (n >> 13)) * 1274126177 & 0xFFFFFFFF
    return (n ^ (n >> 16)) % 10000 / 10000


def gravel_body(v):
    """Turns the tarmac body into the gravel one and raises it on its springs."""
    # Mud thrown up along the lower body, thickest behind the wheels.
    clean = {GLASS, GLASS_HI, HEAD, HEAD_HI, TAIL, TAIL_HI, INDICATOR, REVERSE, CHROME}
    for (x, y, z), colour in list(v.items()):
        if colour in clean or y > 14 or (33 <= z <= 43 and 7 <= y <= 16):
            continue
        behind = any(2 <= axle - z <= 18 for axle in (FRONT_AXLE, REAR_AXLE))
        amount = (15 - y) / 11 * (0.55 if behind else 0.2)
        if noise(x // 2, y, z // 2) < amount:
            v[x, y, z] = MUD if noise(x, y, z) < 0.65 else MUD_DARK
    # The low splitter gives way to a sloping aluminium sump guard.
    for key in [k for k in v if k[1] == 3 and k[2] >= 66]:
        del v[key]
    for x in range(W):
        dx = abs(x + 0.5 - AXIS)
        if dx <= 14.5:
            for z in range(66, 76):
                if arch_distance(z, 3) <= 8.3 and dx > 11:
                    continue
                low = 1 if z < 70 else 2 if z < 73 else 3
                v[x, low, z] = GUARD_DARK if z % 3 == 0 and 3 < dx < 12 else GUARD
                if 9 <= dx <= 11 and z <= 72:
                    for y in range(low + 1, 4):
                        v[x, y, z] = BLACK
        # Longer mud flaps.
        if 12.5 <= dx <= 17.5:
            for axle in (FRONT_AXLE, REAR_AXLE):
                for z in (axle - 10, axle - 9):
                    for y in range(-1, 3):
                        v[x, y, z] = WHITE if y == 0 and z == axle - 10 else FLAP
        # Suspension: a coil spring above each tyre and an arm out to the hub.
        for axle in (FRONT_AXLE, REAR_AXLE):
            if 13 <= dx <= 15:
                for y in range(11, 16):
                    for z in (axle - 1, axle):
                        v[x, y, z] = SPRING if y % 2 else CHROME
            if 8 <= dx <= 12:
                for z in (axle - 1, axle):
                    v[x, 4, z] = TRIM_HI
    return {(x, y + GRAVEL_LIFT, z): colour for (x, y, z), colour in v.items()}


def build_car(gravel=False, livery='red', race_number=7):
    """The body and wheel voxels of one car."""
    global number
    number = DIGITS[race_number]
    body, wheel = build_body(), build_wheel(gravel)
    if gravel:
        body = gravel_body(body)
    swap = LIVERIES[livery]
    return ({k: swap.get(c, c) for k, c in body.items()}, {k: swap.get(c, c) for k, c in wheel.items()})


def build_full(body, wheel):
    full = dict(body)
    for side in (-1, 1):
        left = int(AXIS + side * WHEEL_X - WHEEL_W / 2)
        for axle in (REAR_AXLE, FRONT_AXLE):
            for (x, y, z), colour in wheel.items():
                full[left + x, y, axle - WHEEL_R + z] = colour
    return full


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


def send(voxels, width, depth, discard):
    """Paints the voxels into a new sprite, one frame per height."""
    low = min(y for _, y, _ in voxels)
    high = max(y for _, y, _ in voxels)
    colours = sorted(set(voxels.values()))
    chars = dict(zip(colours, string.ascii_letters + string.digits))
    call('new_sprite', width=width, height=depth, frames=high - low + 1, discard_changes=discard)
    call('set_palette', colors=colours)
    for frame, y in enumerate(range(low, high + 1)):
        rows = [''.join(chars.get(voxels.get((x, y, z)), '.') for x in range(width)) for z in range(depth)]
        if any(c != '.' for row in rows for c in row):
            legend = {char: colour for colour, char in chars.items() if any(char in row for row in rows)}
            call('paint_rows', x=0, y=0, rows=rows, legend=legend, frame=frame, layer=0)
    call('set_active', frame=0)


# ---- Game model ----------------------------------------------------------------------------------------------------
def read_glb(path):
    data = open(path, 'rb').read()
    length = struct.unpack_from('<I', data, 12)[0]
    return json.loads(data[20:20 + length]), data[28 + length:]


def accessor_values(gltf, binary, index):
    a = gltf['accessors'][index]
    view = gltf['bufferViews'][a['bufferView']]
    size = {'SCALAR': 1, 'VEC3': 3, 'VEC4': 4}[a['type']]
    code = {5126: 'f', 5123: 'H', 5125: 'I'}[a['componentType']]
    flat = struct.unpack_from(f'<{a["count"] * size}{code}', binary, view['byteOffset'])
    return [flat[i:i + size] for i in range(0, len(flat), size)]


def linear(colour):
    out = []
    for i in (1, 3, 5):
        c = int(colour[i:i + 2], 16) / 255
        out.append(c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4)
    return out


class Gltf:
    def __init__(self):
        self.binary = bytearray()
        self.views, self.accessors = [], []

    def add(self, values, code, component, kind, target, normalized=False, bounds=False):
        while len(self.binary) % 4:
            self.binary.append(0)
        flat = [c for value in values for c in value]
        data = struct.pack(f'<{len(flat)}{code}', *flat)
        self.views.append({'buffer': 0, 'byteOffset': len(self.binary), 'byteLength': len(data), 'target': target})
        self.binary += data
        accessor = {'bufferView': len(self.views) - 1, 'componentType': component, 'count': len(values), 'type': kind}
        if normalized:
            accessor['normalized'] = True
        if bounds:
            accessor['min'] = [min(v[i] for v in values) for i in range(3)]
            accessor['max'] = [max(v[i] for v in values) for i in range(3)]
        self.accessors.append(accessor)
        return len(self.accessors) - 1

    def mesh(self, source, offset, groups):
        """Re-packs an exported mesh, moved by offset, split into one primitive per material group."""
        gltf, binary = source
        attributes = gltf['meshes'][0]['primitives'][0]
        names = attributes['attributes']
        positions = [tuple(p[i] + offset[i] for i in range(3)) for p in accessor_values(gltf, binary, names['POSITION'])]
        normals = accessor_values(gltf, binary, names['NORMAL'])
        colours = accessor_values(gltf, binary, names['COLOR_0'])
        indices = [i[0] for i in accessor_values(gltf, binary, attributes['indices'])]
        primitives = []
        buckets = {}
        for at in range(0, len(indices), 6):
            rgb = [c / 65535 for c in colours[indices[at]][:3]]
            material = next((m for m, keys in groups if any(max(abs(a - b) for a, b in zip(rgb, k)) < 2e-4 for k in keys)), 0)
            buckets.setdefault(material, []).extend(indices[at:at + 6])
        for material, picked in sorted(buckets.items()):
            order = {old: new for new, old in enumerate(dict.fromkeys(picked))}
            primitives.append({
                'attributes': {
                    'POSITION': self.add([positions[i] for i in order], 'f', 5126, 'VEC3', 34962, bounds=True),
                    'NORMAL': self.add([normals[i] for i in order], 'f', 5126, 'VEC3', 34962),
                    'COLOR_0': self.add([colours[i] for i in order], 'H', 5123, 'VEC4', 34962, normalized=True),
                },
                'indices': self.add([(order[i],) for i in picked], 'H', 5123, 'SCALAR', 34963),
                'material': material,
            })
        return primitives


def assemble(body_path, wheel_path, body_voxels, output):
    """One .glb: rally_car > body, wheel_front_left, wheel_front_right, wheel_rear_left, wheel_rear_right."""
    xs, ys, zs = zip(*body_voxels)
    middle_z = (FRONT_AXLE + REAR_AXLE) / 2
    # The exporter centres a model on its own bounds; move the body so the origin is on the ground between the axles.
    offset = (((min(xs) + max(xs) + 1) / 2 - AXIS) * VOXEL, min(ys) * VOXEL, ((min(zs) + max(zs) + 1) / 2 - middle_z) * VOXEL)

    def material(name, glow=None):
        m = {'name': name, 'pbrMetallicRoughness': {'metallicFactor': 0, 'roughnessFactor': 0.75}}
        if glow:
            m['emissiveFactor'] = glow
        return m

    materials = [material('paint'), material('headlights', [0.75, 0.66, 0.35]), material('taillights', [0.35, 0.0, 0.01]),
                 material('indicators', [0.25, 0.07, 0.0]), material('reverse_lights', [0.0, 0.0, 0.0])]
    materials[0]['pbrMetallicRoughness']['roughnessFactor'] = 0.65
    materials.append(material('glass'))
    materials[-1]['extensions'] = {'KHR_materials_unlit': {}}
    groups = [(1, [linear(HEAD), linear(HEAD_HI)]), (2, [linear(TAIL), linear(TAIL_HI)]),
              (3, [linear(INDICATOR)]), (4, [linear(REVERSE)]),
              (5, [linear(GLASS), linear(GLASS_HI)])]

    out = Gltf()
    body = out.mesh(read_glb(body_path), offset, groups)
    wheel = out.mesh(read_glb(wheel_path), (0, -WHEEL_R * VOXEL, 0), [])   # pivot at the hub
    nodes = [{'name': 'rally_car', 'children': [1, 2, 3, 4, 5]}, {'name': 'body', 'mesh': 0}]
    for end, axle in (('front', FRONT_AXLE), ('rear', REAR_AXLE)):
        for side, sign in (('left', 1), ('right', -1)):
            nodes.append({'name': f'wheel_{end}_{side}', 'mesh': 1,
                          'translation': [sign * WHEEL_X * VOXEL, WHEEL_R * VOXEL, (axle - middle_z) * VOXEL]})
    while len(out.binary) % 4:
        out.binary.append(0)
    gltf = {
        'asset': {'version': '2.0', 'generator': 'Pixel Studio sprite stack + rally car assembler'},
        'extensionsUsed': ['KHR_materials_unlit'], 'scene': 0, 'scenes': [{'nodes': [0]}], 'nodes': nodes,
        'meshes': [{'name': 'body', 'primitives': body}, {'name': 'wheel', 'primitives': wheel}],
        'materials': materials, 'accessors': out.accessors, 'bufferViews': out.views,
        'buffers': [{'byteLength': len(out.binary)}],
    }
    text = json.dumps(gltf, separators=(',', ':')).encode()
    text += b' ' * (-len(text) % 4)
    glb = (struct.pack('<III', 0x46546C67, 2, 28 + len(text) + len(out.binary)) + struct.pack('<II', len(text), 0x4E4F534A) + text +
           struct.pack('<II', len(out.binary), 0x004E4942) + bytes(out.binary))
    open(output, 'wb').write(glb)
    triangles = lambda mesh: sum(out.accessors[p['indices']]['count'] // 3 for p in mesh)
    print(f'{os.path.basename(output)}: {len(glb) / 1024:.0f} KB, body {triangles(body)} triangles, wheel {triangles(wheel)} x 4, '
          f'total {triangles(body) + 4 * triangles(wheel)}')
    return glb


def export_car(name, folder, body, wheel, discard=False, keep_parts=True):
    """Draws the two parts in Pixel Studio, exports them and assembles folder/name.glb. Returns its bytes."""
    state = json.loads(call('get_state')[0]['text'])
    if state['dirty'] and not discard:
        sys.exit(f"'{state['name']}' has unsaved changes in Pixel Studio. Save it first.")
    with tempfile.TemporaryDirectory() as temp:
        parts = {}
        for part, voxels, width, depth in (('wheel', wheel, WHEEL_W, 2 * WHEEL_R), ('body', body, W, L)):
            send(voxels, width, depth, discard=part == 'wheel' and discard)
            kept = os.path.join(folder, f'{name}-{part}.pxs')
            call('save', path=kept if keep_parts else os.path.join(temp, f'{part}.pxs'))
            parts[part] = os.path.join(temp, part + '.glb')
            call('export_model', path=parts[part], voxel_size=VOXEL)
        glb = assemble(parts['body'], parts['wheel'], body, os.path.join(folder, name + '.glb'))
    send(build_full(body, wheel), W, L, discard=False)
    call('save', path=os.path.join(folder, name + '.pxs'))
    return glb


def main():
    gravel = 'gravel' in sys.argv[1:]
    name = 'rally-car-gravel' if gravel else 'rally-car'
    body, wheel = build_car(gravel)
    glb = export_car(name, HERE, body, wheel, discard='--discard' in sys.argv)

    template = open(os.path.join(HERE, 'demo-template.html'), encoding='utf-8').read()
    open(os.path.join(HERE, name + '-demo.html'), 'w', encoding='utf-8', newline='\n').write(
        template.replace('{{MODEL}}', base64.b64encode(glb).decode()))
    print('Done. The assembled car is open in Pixel Studio: press Ctrl+M to see it.')


if __name__ == '__main__':
    main()
