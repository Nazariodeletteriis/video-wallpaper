#!/usr/bin/env python3
"""Genera src/app.ico (PNG dentro ICO, 16/24/32/48/256). Uso: python3 tools/make-icon.py  (serve Pillow)."""
import io, os, struct
from PIL import Image, ImageDraw, ImageFilter

SIZES = [16, 24, 32, 48, 256]
SS = 4                                   # supersampling
TOP, BOTTOM = (0x4E, 0xE6, 0xFF), (0x2F, 0xD2, 0xF2)   # tile ciano del nuovo design (Opzione B)
A = (0x08, 0x14, 0x1E)                                 # onda: blu notte piatta

def bez(p0, p1, p2, p3, n=60):
    return [tuple((1-t)**3*a + 3*(1-t)**2*t*b + 3*(1-t)*t*t*c + t**3*d for a, b, c, d in zip(p0, p1, p2, p3))
            for t in (i/(n-1) for i in range(n))]

# stessa curva del logo in titlebar: M2,10 C8,1 15,1 19,7 S29,13 35,5
WAVE = bez((2,10),(8,1),(15,1),(19,7)) + bez((19,7),(23,13),(29,13),(35,5))
XS, YS = [p[0] for p in WAVE], [p[1] for p in WAVE]
X0, X1, Y0, Y1 = min(XS), max(XS), min(YS), max(YS)

def render(n):
    s = n * SS
    tile = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    grad = Image.new("RGBA", (s, s))
    gd = ImageDraw.Draw(grad)
    for y in range(s):
        k = y / (s - 1)
        gd.line([(0, y), (s, y)], fill=tuple(round(a + (b - a) * k) for a, b in zip(TOP, BOTTOM)) + (255,))
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, s - 1, s - 1], radius=round(s * 0.22), fill=255)
    tile.paste(grad, (0, 0), mask)

    sw = s * (0.17 if n <= 24 else 0.10)          # tratto piu' spesso a 16-24px
    span = s * (0.72 if n > 16 else 0.80)
    scale = span / (X1 - X0)
    ox, oy = (s - span) / 2, s / 2 - (Y0 + Y1) / 2 * scale

    def wave_mask(dy=0.0):
        m = Image.new("L", (s, s), 0)
        d = ImageDraw.Draw(m)
        pts = [(ox + (x - X0) * scale, oy + y * scale + dy) for x, y in WAVE]
        r = sw / 2                                   # cerchi lungo la curva: bordi lisci, niente giunture
        for (x0, y0), (x1, y1) in zip(pts, pts[1:]):
            for k in range(8):
                x, y = x0 + (x1 - x0) * k / 8, y0 + (y1 - y0) * k / 8
                d.ellipse([x-r, y-r, x+r, y+r], fill=255)
        d.ellipse([pts[-1][0]-r, pts[-1][1]-r, pts[-1][0]+r, pts[-1][1]+r], fill=255)
        return m

    tile.alpha_composite(Image.composite(Image.new("RGBA", (s, s), A + (255,)), Image.new("RGBA", (s, s)), wave_mask()))
    # bordo interno sottile per staccare dal desktop scuro
    ring = Image.new("L", (s, s), 0)
    ImageDraw.Draw(ring).rounded_rectangle([0, 0, s - 1, s - 1], radius=round(s * 0.22), outline=255, width=max(1, SS))
    tile.alpha_composite(Image.composite(Image.new("RGBA", (s, s), (255, 255, 255, 60)), Image.new("RGBA", (s, s)), ring))
    return tile.resize((n, n), Image.LANCZOS)

pngs = []
for n in SIZES:
    buf = io.BytesIO(); render(n).save(buf, "PNG", optimize=True); pngs.append(buf.getvalue())
out = struct.pack("<HHH", 0, 1, len(SIZES))
off = 6 + 16 * len(SIZES)
for n, p in zip(SIZES, pngs):
    out += struct.pack("<BBBBHHII", n % 256, n % 256, 0, 0, 1, 32, len(p), off); off += len(p)
dst = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "app.ico")
with open(dst, "wb") as f:
    f.write(out + b"".join(pngs))
print("scritto", os.path.normpath(dst), len(out) + sum(map(len, pngs)), "byte")
