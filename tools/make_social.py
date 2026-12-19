# The social preview picture (1280 x 640): what a link to the project shows on GitHub, in chats and on search pages.
# It is drawn from the program's icon and a picture of the sample rocket rendered in the page
# (assets/social/rocket_render.png, 1280 x 800), and written to assets/social/tarazedcad-social.png, which web/pack.py
# puts in the site as social.png and which is uploaded by hand as the repository's social preview.
#   python3 tools/make_social.py        (needs Pillow and the DejaVu fonts)
import os
from PIL import Image, ImageDraw, ImageFont
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, '..', 'assets', 'social', 'tarazedcad-social.png')
W, H = 1280, 640
F = '/usr/share/fonts/truetype/dejavu/'
bold = lambda s: ImageFont.truetype(F + 'DejaVuSans-Bold.ttf', s)
reg = lambda s: ImageFont.truetype(F + 'DejaVuSans.ttf', s)
ital = lambda s: ImageFont.truetype(F + 'DejaVuSans-Oblique.ttf', s)
im = Image.new('RGB', (W, H), (247, 248, 250))
# Right: the rocket as the page rendered it (its own light grey studio), cropped to the model.
r = Image.open(os.path.join(HERE, '..', 'assets', 'social', 'rocket_render.png')).convert('RGB')
r = r.crop((330, 20, 950, 780))                      # 620 x 760 round the rocket
r = r.resize((int(620 * H / 760), H), Image.LANCZOS)  # full height
x0 = W - r.width
im.paste(r, (x0, 0))
# A soft join between the flat left side and the picture.
d = ImageDraw.Draw(im, 'RGBA')
edge = r.getpixel((2, H // 2))
for i in range(160):
    a = int(255 * (1 - i / 160) ** 2)
    d.line([(x0 + i, 0), (x0 + i, H)], fill=(247, 248, 250, a))
d.rectangle([0, 0, x0, H], fill=(247, 248, 250, 255))
# Left: the name, the motto, what it is, where it is.
logo = Image.open(os.path.join(HERE, '..', 'assets', 'icon', 'tarazedcad-256.png')).convert('RGBA').resize((112, 112), Image.LANCZOS)
im.paste(logo, (72, 84), logo)
d = ImageDraw.Draw(im)
ink, dim, blue = (27, 39, 51), (92, 104, 118), (47, 127, 214)
d.text((204, 96), 'TarazedCad', font=bold(76), fill=ink)
motto = ['CAD should be as easy to reach', 'as finding a star without a telescope', 'in the night sky.']
y = 250
for line in motto:
    d.text((74, y), line, font=ital(34), fill=ink); y += 48
y += 26
d.text((74, y), 'Free and easy 3D CAD. Runs in your browser.', font=reg(27), fill=dim); y += 40
d.text((74, y), 'Nothing to install. Open source. By Kyle Tucker.', font=reg(27), fill=dim)
d.rounded_rectangle([72, 536, 72 + 330, 536 + 58], radius=10, fill=blue)
d.text((72 + 165, 536 + 29), 'tarazedcad.com', font=bold(30), fill=(255, 255, 255), anchor='mm')
im.save(OUT)
print(im.size, x0)
