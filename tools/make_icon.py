"""Generates src/camra.ico (CAMRA hexagon mark) without external deps."""
import math, struct, zlib, sys, os

def hexdist(x, y):
    # distance-like metric for a pointy-top hexagon of "radius" 1
    x, y = abs(x), abs(y)
    return max(y * 1.0, (x * math.sqrt(3) / 2 + y * 0.5))

def color(u, v):
    # u, v in [-1, 1]
    # rounded square background
    q = max(abs(u), abs(v))
    rr = 0.36
    ax, ay = max(abs(u) - (1 - rr), 0), max(abs(v) - (1 - rr), 0)
    if math.hypot(ax, ay) > rr or q > 1:
        return None
    bg = (14, 12, 22)
    d = hexdist(u, v)
    ang = math.atan2(v, u)
    t = (math.sin(ang * 1.0 + 0.6) + 1) / 2
    violet, cyan = (139, 92, 246), (34, 211, 238)
    ring = tuple(int(violet[i] * (1 - t * 0.55) + cyan[i] * t * 0.55) for i in range(3))
    if 0.50 < d < 0.70:
        return ring
    if d <= 0.30:
        return tuple(int(c * 0.8) for c in violet)
    # soft glow
    g = max(0.0, 1 - abs(d - 0.6) / 0.35) ** 2 * 0.35
    return tuple(int(bg[i] * (1 - g) + violet[i] * g) for i in range(3))

def render(size, ss=4):
    rows = []
    for y in range(size):
        row = bytearray([0])
        for x in range(size):
            acc = [0, 0, 0, 0]
            for sy in range(ss):
                for sx in range(ss):
                    u = ((x + (sx + .5) / ss) / size) * 2 - 1
                    v = ((y + (sy + .5) / ss) / size) * 2 - 1
                    c = color(u, v)
                    if c:
                        acc[0] += c[0]; acc[1] += c[1]; acc[2] += c[2]; acc[3] += 255
            n = ss * ss
            a = acc[3] / n
            if a > 0:
                k = 255 / acc[3] * n if acc[3] else 0
                row += bytes([int(acc[0] / n * 255 / a) if a else 0, int(acc[1] / n * 255 / a), int(acc[2] / n * 255 / a), int(a)])
            else:
                row += bytes([0, 0, 0, 0])
        rows.append(bytes(row))
    raw = b"".join(rows)
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")

sizes = [256, 64, 48, 32, 16]
pngs = [render(s) for s in sizes]
out = struct.pack("<HHH", 0, 1, len(sizes))
offset = 6 + 16 * len(sizes)
for s, p in zip(sizes, pngs):
    out += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(p), offset)
    offset += len(p)
out += b"".join(pngs)
dst = sys.argv[1]
open(dst, "wb").write(out)
open(os.path.splitext(dst)[0] + ".png", "wb").write(pngs[0])
print("ok", len(out))
