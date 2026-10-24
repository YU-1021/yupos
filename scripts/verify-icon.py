"""校验生成的图标内容是否符合预期（无法直接用眼睛看，就用像素断言）。

注意：输出仅用 ASCII，避免 Windows 控制台 GBK 编码报错。
"""

from PIL import Image

im = Image.open("resources/icon.png").convert("RGBA")
w, h = im.size
px = im.load()

center_white = sum(
    1 for x in range(w // 2 - 4, w // 2 + 5) for y in range(60, 200)
    if px[x, y][:3] == (255, 255, 255)
)
top = px[30, 28][:3]
bottom = px[30, w - 28][:3]
corners = [px[1, 1][3], px[w - 2, 1][3], px[1, h - 2][3], px[w - 2, h - 2][3]]

white = 0
opaque = 0
for y in range(h):
    for x in range(w):
        p = px[x, y]
        if p[3] > 200:
            opaque += 1
            if p[:3] == (255, 255, 255):
                white += 1

print(f"vertical white stroke pixels : {center_white}  (expect > 200)")
print(f"top color                    : {top}  (expect R >> G,B: warm red)")
print(f"bottom color                 : {bottom}  (expect G higher than top)")
print(f"corner alpha                 : {corners}  (expect all 0: rounded)")
print(f"white glyph coverage         : {white / opaque:.1%}  (expect 3%~15%)")

ok = (
    center_white > 200
    and top[0] > top[1] + 50
    and bottom[1] > top[1] + 30
    and corners == [0, 0, 0, 0]
    and 0.03 < white / opaque < 0.15
)
print("\nicon check:", "PASS" if ok else "FAIL")
raise SystemExit(0 if ok else 1)
