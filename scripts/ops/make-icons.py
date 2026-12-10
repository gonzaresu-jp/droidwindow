import os
import sys
# DroidWindow のアイコン（https://droidwindow.honna-yuzuki.com/favicon.svg と同じ図柄）から app.ico と MSIX の Assets を作る。
# 使い方: python scripts/ops/make-icons.py <リポジトリのルート>（Pillow が要る）
from PIL import Image, ImageDraw
if len(sys.argv) != 2:
    sys.exit('usage: python scripts/ops/make-icons.py <repo root>')
out = sys.argv[1]  # repo root
S = 1024  # supersampled canvas for a 100-unit viewBox
k = S / 100

def bez(p0, p1, p2, p3, n=40):
    return [((1-t)**3*p0[0]+3*(1-t)**2*t*p1[0]+3*(1-t)*t**2*p2[0]+t**3*p3[0],
             (1-t)**3*p0[1]+3*(1-t)**2*t*p1[1]+3*(1-t)*t**2*p2[1]+t**3*p3[1]) for t in [i/n for i in range(n+1)]]

# outer D: M31,25 h23 c10.5,0 19,11.2 19,25 c0,13.8 -8.5,25 -19,25 h-23 z
outer = [(31,25),(54,25)] + bez((54,25),(64.5,25),(73,36.2),(73,50)) + bez((73,50),(73,63.8),(64.5,75),(54,75)) + [(31,75)]
# hole: M43,37.5 h10 c4.8,0 7.5,5.8 7.5,12.5 c0,6.7 -2.7,12.5 -7.5,12.5 h-10 z
hole = [(43,37.5),(53,37.5)] + bez((53,37.5),(57.8,37.5),(60.5,43.3),(60.5,50)) + bez((60.5,50),(60.5,56.7),(57.8,62.5),(53,62.5)) + [(43,62.5)]
sc = lambda pts: [(x*k, y*k) for x, y in pts]

def render(full_bg=True):
    img = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    if full_bg:
        d.rounded_rectangle([0, 0, S-1, S-1], radius=22*k, fill='#10172A')
    dm = Image.new('L', (S, S), 0); dd = ImageDraw.Draw(dm)
    dd.polygon(sc(outer), fill=255); dd.polygon(sc(hole), fill=0)
    white = Image.new('RGBA', (S, S), '#FFFFFF')
    img.paste(white, (0, 0), dm)
    gm = dm.copy(); ImageDraw.Draw(gm).rectangle([0, 32.5*k, S, S], fill=0)
    img.paste(Image.new('RGBA', (S, S), '#3DDA81'), (0, 0), gm)
    for cx in (37, 43, 49):
        r = 1.9*k; d.ellipse([cx*k-r, 28.75*k-r, cx*k+r, 28.75*k+r], fill='#10172A')
    return img

base = render()
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
base.resize((256, 256), Image.LANCZOS).save(out + '/windows/ScrcpyLauncher/app.ico', sizes=[(s, s) for s in sizes])
a = out + '/windows/msix/Assets'; os.makedirs(a, exist_ok=True)
for name, s in [('StoreLogo.png', 50), ('Square44.png', 44), ('Square150.png', 150)]:
    base.resize((s, s), Image.LANCZOS).save(a + '/' + name)

print('ok')
