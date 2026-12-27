#!/usr/bin/env python3
"""Windows 11 Fluent style installer bitmaps for Sharaf Downloader (English, Light).
Sidebar 164x314 + header 150x57, rendered at 4x and downscaled for AA."""
from PIL import Image, ImageDraw, ImageFont
import os

S = 4
ROOT = os.path.expanduser('~/workspace/sharaf-downloader')
OUT = os.path.join(ROOT, 'setup-build/installer-ui')
NAVY = (10, 26, 51); GOLD = (176, 132, 40); GOLD_L = (212, 175, 55)
MICA_TOP = (250, 247, 238); MICA_BOT = (238, 229, 208)
CARD = (255, 255, 255); PILL_OFF = (233, 228, 216); MUTED = (110, 104, 92)

def font(size, bold=False):
    names = ['/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf' if bold
             else '/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf']
    return ImageFont.truetype(names[0], size * S)

def gradient(w, h, top, bot):
    im = Image.new('RGB', (w * S, h * S))
    d = ImageDraw.Draw(im)
    for y in range(h * S):
        t = y / (h * S - 1)
        d.line([(0, y), (w * S, y)], fill=tuple(int(top[i] + (bot[i] - top[i]) * t) for i in range(3)))
    return im

def paste_fit(base, path, box):
    im = Image.open(path).convert('RGBA')
    x, y, w, h = [v * S for v in box]
    im.thumbnail((w, h), Image.LANCZOS)
    base.paste(im, (x + (w - im.width) // 2, y + (h - im.height) // 2), im)

def center_text(d, cx, y, text, fnt, fill):
    bb = d.textbbox((0, 0), text, font=fnt)
    d.text((cx * S - (bb[2] - bb[0]) // 2, y * S), text, font=fnt, fill=fill)

STEPS = ['Welcome', 'Location', 'Install', 'Finish']

def sidebar(active, name):
    im = gradient(164, 314, MICA_TOP, MICA_BOT)
    d = ImageDraw.Draw(im)
    # Win11 rounded card
    d.rounded_rectangle([7*S, 7*S, 157*S, 307*S], radius=10*S, fill=CARD,
                        outline=(222, 214, 196), width=1*S)
    paste_fit(im, f'{ROOT}/assets/topstrip-light.png', (12, 12, 140, 26))
    paste_fit(im, f'{ROOT}/assets/icon-light-512.png', (47, 44, 70, 70))
    center_text(d, 82, 120, 'SHARAF', font(15, True), NAVY)
    center_text(d, 82, 140, 'DOWNLOADER', font(13, True), NAVY)
    d.line([(52*S, 166*S), (112*S, 166*S)], fill=GOLD_L, width=2*S)
    paste_fit(im, f'{ROOT}/assets/eye-of-horus-light.png', (62, 172, 40, 36))
    # Win11 step tabs (pills)
    y = 218
    for i, label in enumerate(STEPS):
        on = i == active
        d.rounded_rectangle([22*S, y*S, 142*S, (y+17)*S], radius=8*S,
                            fill=NAVY if on else PILL_OFF)
        center_text(d, 82, y + 3, f'{i+1}  {label}', font(8, on),
                    (255, 255, 255) if on else MUTED)
        y += 21
    im.resize((164, 314), Image.LANCZOS).save(os.path.join(OUT, name))
    print(name)

def header(active, name):
    im = gradient(150, 57, (255, 255, 255), MICA_TOP)
    d = ImageDraw.Draw(im)
    paste_fit(im, f'{ROOT}/assets/topstrip-light.png', (4, 2, 142, 24))
    # tab pills with step numbers
    x = 18
    for i in range(4):
        on = i == active
        d.rounded_rectangle([x*S, 34*S, (x+24)*S, 50*S], radius=8*S,
                            fill=NAVY if on else PILL_OFF)
        center_text(d, x + 12, 37, str(i + 1), font(8, True),
                    (255, 255, 255) if on else MUTED)
        x += 29
    d.line([(0, 56*S), (150*S, 56*S)], fill=GOLD_L, width=1*S)
    im.resize((150, 57), Image.LANCZOS).save(os.path.join(OUT, name))
    print(name)

sidebar(0, 'welcome-win11.bmp')
sidebar(3, 'finish-win11.bmp')
header(1, 'header-win11-location.bmp')
header(2, 'header-win11-install.bmp')
header(0, 'header-win11.bmp')

# --- Mock preview of the four pages (proof image, not shipped) ---
def mock():
    W, H = 560, 380
    pages = []
    titles = [('Welcome', 'Welcome to the Sharaf Downloader\ninstaller.\n\nThe program, all download tools\nand the browser extension will be\ninstalled on your computer.'),
              ('Location', 'Choose the install location.\n\nC:\\Users\\You\\AppData\\Local\\\nPrograms\\Sharaf Downloader'),
              ('Install', 'Installing Sharaf Downloader...\n\nExtracting program and tools.'),
              ('Finish', 'Installation complete.\n\nSharaf Downloader has been\ninstalled successfully.')]
    for i, (t, body) in enumerate(titles):
        im = Image.new('RGB', (W, H), (243, 240, 230))
        d = ImageDraw.Draw(im)
        d.rounded_rectangle([6, 6, W-6, H-6], radius=12, fill=(250, 247, 238), outline=(210, 202, 182))
        if i in (0, 3):
            side = Image.open(os.path.join(OUT, 'welcome-win11.bmp' if i == 0 else 'finish-win11.bmp'))
            im.paste(side, (18, 28))
            tx = 205
        else:
            hdr = Image.open(os.path.join(OUT, 'header-win11-location.bmp' if i == 1 else 'header-win11-install.bmp'))
            im.paste(hdr.resize((300, 114), Image.LANCZOS), (18, 18))
            tx = 40
        ty = 70 if i in (0, 3) else 160
        d.text((tx, ty), t, font=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf', 24), fill=NAVY)
        d.multiline_text((tx, ty + 45), body, font=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf', 14), fill=(50, 50, 50), spacing=6)
        if i == 2:
            d.rounded_rectangle([tx, ty + 130, W - 60, ty + 146], radius=8, fill=PILL_OFF)
            d.rounded_rectangle([tx, ty + 130, tx + 300, ty + 146], radius=8, fill=GOLD_L)
        for j, b in enumerate(['Back', 'Next', 'Cancel'] if i < 3 else ['', 'Finish', '']):
            if not b: continue
            bx = W - 300 + j * 92
            d.rounded_rectangle([bx, H - 52, bx + 82, H - 20], radius=8,
                                fill=NAVY if b in ('Next', 'Finish') else (255, 255, 255),
                                outline=(200, 192, 172))
            bb = d.textbbox((0, 0), b, font=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf', 13))
            d.text((bx + 41 - (bb[2]-bb[0])//2, H - 44), b,
                   font=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf', 13),
                   fill=(255, 255, 255) if b in ('Next', 'Finish') else NAVY)
        pages.append(im)
    sheet = Image.new('RGB', (W * 2 + 12, H * 2 + 12), (220, 214, 198))
    for i, p in enumerate(pages):
        sheet.paste(p, ((i % 2) * (W + 6) + 3, (i // 2) * (H + 6) + 3))
    out = os.path.expanduser('~/workspace/sharaf-downloader/fluent-evidence/installer-win11-pages-mock.png')
    sheet.save(out); print(out)

mock()
