import sys
from PIL import Image, ImageDraw, ImageFont
out, S = sys.argv[1], 1024
def font(n): return ImageFont.truetype(r'C:\Windows\Fonts\YuGothB.ttc', n)
def vgrad(a, b):
    g = Image.new('RGB', (1, S)); [g.putpixel((0, y), tuple(int(a[i] + (b[i] - a[i]) * y / S) for i in range(3))) for y in range(S)]
    return g.resize((S, S))
def base():
    m = Image.new('L', (S, S), 0); ImageDraw.Draw(m).rounded_rectangle((24, 24, S - 24, S - 24), 220, fill=255)
    im = Image.new('RGBA', (S, S)); im.paste(vgrad((143, 224, 184), (63, 160, 120)), (0, 0), m); return im
def glyph(d, box, size):
    cx, cy = (box[0] + box[2]) / 2, (box[1] + box[3]) / 2
    d.text((cx, cy), 'あ', font=font(size), fill=(143, 224, 184), anchor='mm', stroke_width=size // 40, stroke_fill=(143, 224, 184))
def big():
    im = base(); d = ImageDraw.Draw(im); dark = (24, 27, 31)
    scr = (150, 130, 874, 640); d.rounded_rectangle(scr, 70, fill=dark); glyph(d, scr, 430)
    d.rounded_rectangle((190, 765, 410, 835), 18, fill=dark); d.rounded_rectangle((265, 690, 335, 910), 18, fill=dark)
    d.ellipse((745, 690, 865, 810), fill=dark); d.ellipse((600, 780, 720, 900), fill=dark); return im
def small():
    im = base(); d = ImageDraw.Draw(im); scr = (120, 120, 904, 904); d.rounded_rectangle(scr, 150, fill=(24, 27, 31)); glyph(d, scr, 690); return im
b, sm = big(), small(); sizes = (256, 128, 64, 48, 32, 24, 16)
ims = [(b if n >= 48 else sm).resize((n, n), Image.LANCZOS) for n in sizes]
ims[0].save(out + r'\icono.ico', format='ICO', sizes=[(n, n) for n in sizes], append_images=ims[1:]); ims[0].save(out + r'\icono.png')
p = Image.new('RGB', (640, 280), (32, 32, 32)); x = 8
for i in ims: p.paste(i, (x, 12), i); x += i.width + 10
p.save(sys.argv[2])