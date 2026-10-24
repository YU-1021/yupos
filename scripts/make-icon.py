"""生成应用图标 resources/icon.ico 与 icon.png。

设计：暖色圆角方块（大排档的灶火气息）+ 白色 ¥ 符号 + 底部三段"灶头"横条。
输出 256/128/64/48/32/16 多尺寸 ICO，供 electron-builder 与窗口/托盘使用。
"""

from PIL import Image, ImageDraw

SIZE = 256
SS = 4  # 超采样倍数，让圆角与笔画边缘平滑
W = SIZE * SS

# 颜色：深红 → 橙 的竖向渐变，贴近餐饮招牌
TOP = (198, 40, 40)
BOTTOM = (245, 124, 0)

img = Image.new("RGBA", (W, W), (0, 0, 0, 0))

# 渐变底板
grad = Image.new("RGB", (1, W))
for y in range(W):
    t = y / (W - 1)
    grad.putpixel(
        (0, y),
        (
            int(TOP[0] + (BOTTOM[0] - TOP[0]) * t),
            int(TOP[1] + (BOTTOM[1] - TOP[1]) * t),
            int(TOP[2] + (BOTTOM[2] - TOP[2]) * t),
        ),
    )
grad = grad.resize((W, W))

# 圆角遮罩
mask = Image.new("L", (W, W), 0)
ImageDraw.Draw(mask).rounded_rectangle([0, 0, W - 1, W - 1], radius=int(W * 0.22), fill=255)
img.paste(grad, (0, 0), mask)

d = ImageDraw.Draw(img)

# 白色 ¥ 符号：两条斜撇 + 两横 + 一竖
white = (255, 255, 255, 255)
stroke = int(W * 0.055)
cx = W // 2
top_y = int(W * 0.17)
mid_y = int(W * 0.53)

# 两条斜撇（从顶部汇聚到中部）
d.line([(cx - int(W * 0.20), top_y), (cx, mid_y)], fill=white, width=stroke, joint="curve")
d.line([(cx + int(W * 0.20), top_y), (cx, mid_y)], fill=white, width=stroke, joint="curve")

# 竖笔（从中部往下）
d.line([(cx, mid_y - stroke), (cx, int(W * 0.76))], fill=white, width=stroke)

# 两横
d.line(
    [(cx - int(W * 0.20), int(W * 0.445)), (cx + int(W * 0.20), int(W * 0.445))],
    fill=white,
    width=stroke,
)
d.line(
    [(cx - int(W * 0.20), int(W * 0.575)), (cx + int(W * 0.20), int(W * 0.575))],
    fill=white,
    width=stroke,
)

img = img.resize((SIZE, SIZE), Image.LANCZOS)

sizes = [256, 128, 64, 48, 32, 16]
img.save("resources/icon.ico", format="ICO", sizes=[(s, s) for s in sizes])
img.save("resources/icon.png", format="PNG")

# 校验 ICO 内含的尺寸
with Image.open("resources/icon.ico") as ico:
    print("icon.ico sizes:", sorted(ico.info.get("sizes", [])))
    print("icon.ico mode :", ico.mode)
print("icon.png size :", Image.open("resources/icon.png").size)
