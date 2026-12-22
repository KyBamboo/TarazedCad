# The Welcome dialog's banner (the top of the dialog, in the manner of the social preview picture, tools/make_social.py):
# left, the icon with the name, the motto in italics on three lines and two grey lines; right, the sample rocket as the
# page rendered it, fading into the dialog's own background on every side, so that no edge of the photograph shows. It is drawn at twice the size it is shown at (1280 x 340 for 640 x 170), for sharp screens, and written to
# assets/welcome/banner.png, which the UI assembly carries (TarazedCad.UI.csproj) and Chrome.cs draws.
# The background is the light theme's dialog colour exactly (#FAFAFA: Theme.cs, FloatingPanel).
#   python3 tools/make_welcome_banner.py        (needs Pillow and the DejaVu fonts)
import os
from PIL import Image, ImageDraw, ImageFont
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, '..', 'assets', 'welcome', 'banner.png')
W, H = 1280, 340
PANEL = (250, 250, 250)
F = '/usr/share/fonts/truetype/dejavu/'
bold = lambda s: ImageFont.truetype(F + 'DejaVuSans-Bold.ttf', s)
reg = lambda s: ImageFont.truetype(F + 'DejaVuSans.ttf', s)
ital = lambda s: ImageFont.truetype(F + 'DejaVuSans-Oblique.ttf', s)
im = Image.new('RGB', (W, H), PANEL)
# Right: the rocket (assets/social/rocket_render.png, 1280 x 800), cropped round the model and scaled to the banner's height.
r = Image.open(os.path.join(HERE, '..', 'assets', 'social', 'rocket_render.png')).convert('RGB')
r = r.crop((190, 46, 1090, 786))                     # 900 x 740 round the rocket, with its studio to both sides
r = r.resize((int(900 * H / 740), H), Image.LANCZOS)
x0 = W - r.width
# The photograph goes over into the panel's colour on every side, so that none of its edges shows as a line: across
# its left 190, softly over the bottom quarter of its height (the studio's floor; steep only at the very end, so the
# rocket's fins stay), and over a few pixels at the top and at the right.
def weight(x, y):                                    # how much of the panel's colour stands at (x, y) of the picture
    left = (1 - x / 190) ** 2 if x < 190 else 0
    bottom = ((y - 0.75 * H) / (0.25 * H)) ** 2.2 if y > 0.75 * H else 0
    top = (1 - y / 14) ** 2 if y < 14 else 0
    right = (1 - (r.width - 1 - x) / 18) ** 2 if x > r.width - 19 else 0
    return 1 - (1 - left) * (1 - bottom) * (1 - top) * (1 - right)
mask = Image.new('L', r.size)
mask.putdata([int(round(255 * (1 - weight(x, y)))) for y in range(H) for x in range(r.width)])
im.paste(r, (x0, 0), mask)
# Left: the name, the motto, one grey line.
logo = Image.open(os.path.join(HERE, '..', 'assets', 'icon', 'tarazedcad-256.png')).convert('RGBA').resize((88, 88), Image.LANCZOS)
im.paste(logo, (48, 26), logo)
d = ImageDraw.Draw(im)
ink, dim = (27, 39, 51), (92, 104, 118)
d.text((154, 34), 'TarazedCad', font=bold(60), fill=ink)
y = 130
for line in ['CAD should be as easy to reach', 'as finding a star without a telescope', 'in the night sky.']:
    d.text((50, y), line, font=ital(29), fill=ink); y += 40
# Two grey lines: what it is and who made it, and that what one designs with it is one's own for any use (the author,
# 20 Dec 2026: "need to state all designs can be used for their commercial use").
d.text((50, y + 10), 'Free and easy 3D CAD. Open source. By Kyle Tucker.', font=reg(22), fill=dim)
d.text((50, y + 40), 'Free for any use, commercial too: what you design is yours.', font=reg(22), fill=dim)
im.save(OUT)
print(im.size, x0)
