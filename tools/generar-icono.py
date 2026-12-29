"""Genera todos los iconos de RemoteSoc (Windows, Android y tiendas) con el mismo dibujo: anexo E.6 de la constitución.
Uso: python tools/generar-icono.py   (necesita Pillow)"""
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
TOP, BOTTOM, MINT, WHITE = (0x63, 0x5B, 0xF2), (0x2A, 0x1C, 0xB8), (0x7C, 0xF0, 0xC8, 255), (255, 255, 255, 255)
SS = 4  # se dibuja a cuatro veces el tamaño y se reduce


def background(n):
    small = Image.new("RGB", (64, 64))
    small.putdata([tuple(round(a + (b - a) * (x + y) / 126) for a, b in zip(TOP, BOTTOM)) for y in range(64) for x in range(64)])
    return small.resize((n, n), Image.BICUBIC).convert("RGBA")


def glyph(n, size, bold=1.0):
    """Pantalla con el puntero del ratón; `size` es el ancho del dibujo respecto al lienzo."""
    big = n * SS
    im = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    u = big * size / 100                      # el dibujo mide 100 x 84 unidades
    ox, oy = big / 2 - 50 * u, big / 2 - 42 * u
    p = lambda x, y: (ox + x * u, oy + y * u)
    w = 8 * bold
    d.rounded_rectangle([*p(0, 0), *p(100, 66)], radius=11 * u, outline=WHITE, width=round(w * u))
    d.rectangle([*p(50 - w / 2, 64), *p(50 + w / 2, 80)], fill=WHITE)
    d.rounded_rectangle([*p(28, 84 - w), *p(72, 84)], radius=w / 2 * u, fill=WHITE)
    arrow = [(0, 0), (0, 32), (7.6, 25), (13, 37), (19, 34.3), (13.8, 22.6), (24, 22)]
    k = 1.08 + (bold - 1) * 0.5
    d.polygon([p(38 + x * k, 13.5 + y * k) for x, y in arrow], fill=MINT)
    return im.resize((n, n), Image.LANCZOS)


def tile(n, size=0.62, rounded=True):
    im = Image.alpha_composite(background(n), glyph(n, size, 1.25 if n <= 24 else 1.1 if n <= 48 else 1.0))
    if rounded:
        mask = Image.new("L", (n * SS, n * SS), 0)
        ImageDraw.Draw(mask).rounded_rectangle([0, 0, n * SS - 1, n * SS - 1], radius=n * SS * 0.22, fill=255)
        im.putalpha(mask.resize((n, n), Image.LANCZOS))
    return im


sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
icons = [tile(n, 0.74 if n <= 24 else 0.66) for n in sizes]
icons[-1].save(ROOT / "client-windows/RemoteSoc.WindowsApp/remotesoc.ico", sizes=[(n, n) for n in sizes], append_images=icons[:-1])

res = ROOT / "client-android/RemoteSoc.Android/Resources"
for name, k in dict(mdpi=1, hdpi=1.5, xhdpi=2, xxhdpi=3, xxxhdpi=4).items():
    tile(int(48 * k)).save(res / f"mipmap-{name}/appicon.png")
    background(int(108 * k)).convert("RGB").save(res / f"mipmap-{name}/appicon_background.png")
    glyph(int(108 * k), 0.42).save(res / f"mipmap-{name}/appicon_foreground.png")   # dentro de la zona segura

(ROOT / "assets").mkdir(exist_ok=True)
tile(512, rounded=False).convert("RGB").save(ROOT / "assets/play_store_icon.png")
tile(1024).save(ROOT / "assets/appicon.png")
