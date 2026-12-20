import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont
import os, sys
OUT = os.path.dirname(os.path.abspath(__file__))
LOGO = r"D:\Work\AI Projects\Twindro\App\design\icons\a-1024.png"
W, H = 1080, 2408
rng = np.random.default_rng(7)

def hexc(h): return np.array([int(h[i:i+2], 16) for i in (1, 3, 5)], float)
NAVY, DEEP, BLUE, BRIGHT, CYAN = map(hexc, ["#04134A", "#0B2FA6", "#2E78FF", "#4A86FF", "#55CBFF"])

def base(stops):
    # vertical gradient with a slight diagonal tilt
    y, x = np.mgrid[0:H, 0:W]
    t = np.clip((y + (x - W / 2) * 0.12) / H, 0, 1)
    img = np.zeros((H, W, 3))
    for (p0, c0), (p1, c1) in zip(stops, stops[1:]):
        m = (t >= p0) & (t <= p1)
        u = ((t - p0) / (p1 - p0))[m, None]
        u = u * u * (3 - 2 * u)
        img[m] = c0 * (1 - u) + c1 * u
    return img

def glow(img, cx, cy, rx, ry, color, strength):
    y, x = np.mgrid[0:H, 0:W]
    d = ((x - cx) / rx) ** 2 + ((y - cy) / ry) ** 2
    a = np.exp(-d * 2.2)[..., None] * strength
    img += (color - img) * a
    return img

def layer(draw_fn, blur=0):
    im = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    draw_fn(ImageDraw.Draw(im))
    return im.filter(ImageFilter.GaussianBlur(blur)) if blur else im

def comp(img, im):
    base_im = Image.fromarray(np.clip(img, 0, 255).astype("uint8")).convert("RGBA")
    return Image.alpha_composite(base_im, im)

def logo_and_text(im, cy_logo, scale=0.64, fs=64, gap=70, clean=False):
    lg = Image.open(LOGO).convert("RGBA")
    if clean:  # drop the PNG's baked-in soft shadow (alpha < ~200) so no boxy shadow shows
        r, g, b, a = lg.split()
        lg = Image.merge("RGBA", (r, g, b, a.point(lambda v: 0 if v < 200 else min(255, (v - 200) * 5))))
    lg = lg.crop(lg.getbbox())
    lg = lg.resize((int(lg.width * scale), int(lg.height * scale)), Image.LANCZOS)
    # soft shadow under logo
    sh = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    a = lg.split()[3].point(lambda v: int(v * 0.55))
    sh.paste(Image.new("RGBA", lg.size, (2, 10, 50, 255)), ((W - lg.width) // 2, cy_logo - lg.height // 2 + 34), a)
    im = Image.alpha_composite(im, sh.filter(ImageFilter.GaussianBlur(34)))
    im.alpha_composite(lg, ((W - lg.width) // 2, cy_logo - lg.height // 2))
    d = ImageDraw.Draw(im)
    f = ImageFont.truetype("C:/Windows/Fonts/seguisb.ttf", fs)
    txt, sp = "Twindro", 6
    ws = [d.textlength(c, font=f) for c in txt]
    x = (W - (sum(ws) + sp * (len(txt) - 1))) / 2
    y = cy_logo + lg.height // 2 + gap
    t = Image.new("RGBA", (W, H), (0, 0, 0, 0)); td = ImageDraw.Draw(t)
    for c, w in zip(txt, ws):
        td.text((x, y), c, font=f, fill=(255, 255, 255, 235)); x += w + sp
    return Image.alpha_composite(im, t)

def finish(im, name):
    # film grain to prevent banding
    arr = np.asarray(im.convert("RGB")).astype(float)
    arr += rng.normal(0, 1.1, arr.shape[:2])[..., None]
    out = Image.fromarray(np.clip(arr, 0, 255).astype("uint8"))
    assert out.size == (W, H)
    out.save(os.path.join(OUT, name), optimize=True)

def rrect(d, box, r, **kw): d.rounded_rectangle(box, r, **kw)

# ---------- Variant A: deep navy->blue, large faint logo outline (monitor + phone) ----------
def variant_a():
    img = base([(0, NAVY), (0.45, hexc("#082585")), (0.8, hexc("#0A2B9A")), (1, hexc("#06185F"))])
    img = glow(img, 540, 780, 620, 620, CYAN, 0.30)
    img = glow(img, 900, 300, 560, 520, BRIGHT, 0.22)
    img = glow(img, 120, 1500, 700, 600, DEEP, 0.35)
    def outlines(d):
        # oversized monitor + phone silhouette, faint strokes
        rrect(d, (-380, 120, 900, 1330), 150, outline=(150, 200, 255, 34), width=5)
        rrect(d, (-300, 200, 820, 1250), 110, outline=(150, 200, 255, 20), width=3)
        rrect(d, (520, 700, 1330, 2050), 170, outline=(120, 190, 255, 30), width=5)
    im = comp(img, layer(outlines, 1.2))
    im = logo_and_text(im, 770)
    finish(im, "twindro-wallpaper-a.png")

# ---------- Variant B: aurora curves, brighter cyan top-right, calm dark bottom ----------
def variant_b():
    img = base([(0, hexc("#061A66")), (0.4, hexc("#0B2FA6")), (0.75, hexc("#08226F")), (1, hexc("#04134A"))])
    img = glow(img, 880, 420, 700, 640, CYAN, 0.30)
    img = glow(img, 200, 1000, 560, 520, BRIGHT, 0.25)
    img = glow(img, 540, 2100, 800, 500, hexc("#020A30"), 0.45)
    def curves(d):
        for i, a in enumerate([30, 22, 16, 11, 7]):
            r = 520 + i * 190
            d.ellipse((540 - r, 790 - r, 540 + r, 790 + r), outline=(170, 215, 255, a), width=3)
        # soft sweeping ribbon
        for k, a in enumerate([40, 26, 14]):
            d.arc((-700 + k * 40, 1000 + k * 40, 1500 - k * 40, 2900), 215, 322, fill=(85, 203, 255, a), width=4)
    im = comp(img, layer(curves, 1.0))
    # extra soft ribbon glow
    rib = layer(lambda d: d.arc((-700, 1000, 1500, 2900), 215, 322, fill=(85, 203, 255, 55), width=26), 30)
    im = Image.alpha_composite(im, rib)
    im = logo_and_text(im, 770)
    finish(im, "twindro-wallpaper-b.png")

# ---------- Variant C: B's style, logo+wordmark packed in y150-640 above the widgets ----------
def variant_c(cy=330, name="twindro-wallpaper-c.png", scale=0.37, fs=58, gap=36, ldy=-30):
    img = base([(0, hexc("#061A66")), (0.4, hexc("#0B2FA6")), (0.75, hexc("#08226F")), (1, hexc("#04134A"))])
    img = glow(img, 540, cy, 600, 420, CYAN, 0.26)
    img = glow(img, 940, 150, 420, 360, BRIGHT, 0.18)
    img = glow(img, 540, 2150, 800, 500, hexc("#020A30"), 0.45)
    def rings(d):
        for i, a in enumerate([30, 22, 16, 11, 7]):
            r = 330 + i * 150
            d.ellipse((540 - r, cy - r, 540 + r, cy + r), outline=(170, 215, 255, a), width=3)
    im = comp(img, layer(rings, 1.0))
    im = logo_and_text(im, cy + ldy, scale=scale, fs=fs, gap=gap, clean=True)
    finish(im, name)

variant_a(); variant_b(); variant_c()
# D: Samsung zooms ~12%, so everything ends by y~470
variant_c(cy=270, name="twindro-wallpaper-d.png", scale=0.29, fs=46, gap=6, ldy=0)
