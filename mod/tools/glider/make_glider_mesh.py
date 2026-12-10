"""The glider's canopy mesh for PZA's WASD & Controller Support for Meitou (2026-11-23). Author: PZA. Licence: GPLv3 or later.

Writes a static Ogre binary mesh ([MeshSerializer_v1.8], one submesh, positions + normals + one UV set, 16-bit indices, a triangle list):
an arched, slightly cambered wing over the grip, two pairs of struts from the grip to the wing, and the grip bar. Every face is written
twice (both windings), so it shows from below and above. Units are the game's (decimetres); the mesh's origin is the grip, +Y up,
+Z forward (the leading edge), X across the span. GlideSystem hangs it on Bip01 Spine2 with the game's own Tiling_Cloth_diffuse.dds.
Standard library only.  Usage: python -I make_glider_mesh.py <out.mesh>
"""
import math, struct, sys

SPAN, CHORD, LIFT, ARCH, CAMBER, BACK = 24.0, 9.0, 9.0, 3.0, 0.8, 4.0   # wing: span, chord, height over the grip, droop at the tips, camber, chord behind the grip
NX, NZ = 16, 5
STRUT = 0.25   # half the struts' and grip's thickness


def wing_point(u, w):
    """u, w in 0..1 across the span and the chord (w = 0 trailing edge, 1 leading edge)."""
    x = (u - 0.5) * SPAN
    z = -BACK + w * CHORD
    y = LIFT - ARCH * (2 * u - 1) ** 2 + CAMBER * math.sin(math.pi * w)
    return (x, y, z)


def sub(a, b): return tuple(p - q for p, q in zip(a, b))
def cross(a, b): return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])
def norm(a):
    l = math.sqrt(sum(c * c for c in a)) or 1.0
    return tuple(c / l for c in a)


class Builder:
    def __init__(self):
        self.v, self.i = [], []

    def vert(self, p, n, uv):
        self.v.append((p, n, uv)); return len(self.v) - 1

    def quad(self, a, b, c, d, uvs=((0, 0), (1, 0), (1, 1), (0, 1))):
        """a b c d counter-clockwise seen from the front; written for both sides."""
        n = norm(cross(sub(b, a), sub(d, a)))
        back = tuple(-c for c in n)
        f = [self.vert(p, n, uv) for p, uv in zip((a, b, c, d), uvs)]
        r = [self.vert(p, back, uv) for p, uv in zip((a, b, c, d), uvs)]
        self.i += [f[0], f[1], f[2], f[0], f[2], f[3]]
        self.i += [r[0], r[2], r[1], r[0], r[3], r[2]]

    def rod(self, p0, p1):
        """A thin square rod from p0 to p1 (four sides)."""
        d = norm(sub(p1, p0))
        side = norm(cross(d, (0, 1, 0))) if abs(d[1]) < 0.95 else (1, 0, 0)
        up = norm(cross(side, d))
        def off(p, s, t): return tuple(p[k] + side[k] * s * STRUT + up[k] * t * STRUT for k in range(3))
        corners = [(1, 1), (-1, 1), (-1, -1), (1, -1)]
        for k in range(4):
            s0, t0 = corners[k]; s1, t1 = corners[(k + 1) % 4]
            self.quad(off(p0, s0, t0), off(p0, s1, t1), off(p1, s1, t1), off(p1, s0, t0), ((0, 0), (0.05, 0), (0.05, 1), (0, 1)))


def build():
    b = Builder()
    for ix in range(NX):
        for iz in range(NZ):
            u0, u1, w0, w1 = ix / NX, (ix + 1) / NX, iz / NZ, (iz + 1) / NZ
            uv = ((u0 * 2, w0), (u1 * 2, w0), (u1 * 2, w1), (u0 * 2, w1))
            # seen from above: +x then +z is counter-clockwise when looking down -y... order so the front normal points up
            b.quad(wing_point(u0, w0), wing_point(u0, w1), wing_point(u1, w1), wing_point(u1, w0), (uv[0], uv[3], uv[2], uv[1]))
    mid = 0.45   # the struts meet the wing at 45 % of the chord
    for sgn in (-1, 1):
        grip_end = (sgn * 3.0, 0.0, 0.0)
        b.rod(grip_end, wing_point(0.5 + sgn * 0.42, mid))
        b.rod(grip_end, wing_point(0.5 + sgn * 0.16, mid))
    b.rod((-4.0, 0.0, 0.0), (4.0, 0.0, 0.0))
    return b


def chunk(cid, payload):
    return struct.pack('<HI', cid, 6 + len(payload)) + payload


def write(path, b, material='pza_glider'):
    vb = b''.join(struct.pack('<8f', *p, *n, *uv) for p, n, uv in b.v)
    decl = b''.join(chunk(0x5110, struct.pack('<5H', 0, t, sem, off, 0)) for t, sem, off in ((2, 1, 0), (2, 4, 12), (1, 7, 24)))
    geom = chunk(0x5000, struct.pack('<I', len(b.v)) + chunk(0x5100, decl)
                 + chunk(0x5200, struct.pack('<HH', 0, 32) + chunk(0x5210, vb)))
    assert len(b.v) < 65536
    sub_payload = (material.encode() + b'\n' + struct.pack('<B', 0) + struct.pack('<I', len(b.i)) + struct.pack('<B', 0)
                   + struct.pack('<%dH' % len(b.i), *b.i) + geom + chunk(0x4010, struct.pack('<H', 4)))
    pts = [p for p, _, _ in b.v]
    lo = [min(p[k] for p in pts) for k in range(3)]
    hi = [max(p[k] for p in pts) for k in range(3)]
    radius = max(math.sqrt(sum(c * c for c in p)) for p in pts)
    mesh = chunk(0x3000, struct.pack('<B', 0) + chunk(0x4000, sub_payload) + chunk(0x9000, struct.pack('<7f', *lo, *hi, radius)))
    data = struct.pack('<H', 0x1000) + b'[MeshSerializer_v1.8]\n' + mesh
    with open(path, 'wb') as f:
        f.write(data)
    return len(b.v), len(b.i) // 3, lo, hi


if __name__ == '__main__':
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    nv, nt, lo, hi = write(sys.argv[1], build())
    print('wrote %s: %d vertices, %d triangles, bounds %s .. %s' % (sys.argv[1], nv, nt,
          tuple(round(c, 2) for c in lo), tuple(round(c, 2) for c in hi)))
