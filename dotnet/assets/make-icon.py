"""把 assets/YuPOS.svg 烘成 assets/YuPOS.ico（多尺寸）。

为什么要这个脚本而不是手画一个 ico：
  图标要改的时候（改颜色、改字形）只改 SVG 一处，跑一遍这个脚本就重出 ico。
  只有一份"真相"，不会出现"svg 是新的、ico 还是上一版"。

为什么自己写光栅化而不是装 sharp/inkscape：
  这个图标只用「圆角矩形 + 圆头直线」两种图元，实现它们不到 100 行；
  为一张图标往构建链里塞一个带原生二进制的包不划算（本项目连 UI 库都只留一个）。

用法（在 dotnet/assets 目录下）：
    python make-icon.py

输出：
    YuPOS.ico   16/20/24/32/40/48/64/128/256 多尺寸，Windows 按 DPI 自己挑
    YuPOS.png   256px 单张，方便看效果 / 贴文档
"""

from pathlib import Path

from lxml import etree
from PIL import Image, ImageDraw

HERE = Path(__file__).parent
SVG = HERE / "YuPOS.svg"
ICO = HERE / "YuPOS.ico"
PNG = HERE / "YuPOS.png"

# 先按 4 倍尺寸画再缩：WPF/资源管理器不会替我们做抗锯齿，自己super-sampling 才干净
SUPERSAMPLE = 4
BASE = 256
ICO_SIZES = [(256, 256), (128, 128), (64, 64), (48, 48), (40, 40), (32, 32), (24, 24), (20, 20), (16, 16)]


def color(value: str) -> tuple[int, int, int, int]:
    """#RRGGBB / #RRGGBBAA → RGBA"""
    text = (value or "").strip().lstrip("#")
    if len(text) == 3:
        text = "".join(ch * 2 for ch in text)
    if len(text) == 6:
        text += "FF"
    if len(text) != 8:
        raise ValueError(f"看不懂的颜色：{value}")
    return tuple(int(text[i : i + 2], 16) for i in (0, 2, 4, 6))  # type: ignore[return-value]


def num(element, name: str, default: float = 0.0) -> float:
    return float(element.get(name, default))


def draw(svg_path: Path, size: int) -> Image.Image:
    root = etree.parse(str(svg_path)).getroot()
    scale = size / float(root.get("viewBox", "0 0 256 256").split()[2])

    image = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    pen = ImageDraw.Draw(image)

    for element in root:
        # XML 注释在 lxml 里也占一个"子节点"，它的 tag 不是字符串，直接跳过
        if not isinstance(element.tag, str):
            continue

        tag = etree.QName(element).localname

        if tag == "rect":
            x, y = num(element, "x") * scale, num(element, "y") * scale
            w, h = num(element, "width") * scale, num(element, "height") * scale
            radius = num(element, "rx") * scale
            pen.rounded_rectangle([x, y, x + w, y + h], radius=radius, fill=color(element.get("fill")))

        elif tag == "line":
            x1, y1 = num(element, "x1") * scale, num(element, "y1") * scale
            x2, y2 = num(element, "x2") * scale, num(element, "y2") * scale
            stroke = color(element.get("stroke"))
            width = max(1, round(num(element, "stroke-width") * scale))
            pen.line([(x1, y1), (x2, y2)], fill=stroke, width=width)

            # 圆头：Pillow 的 line 只有平头，端点补两个圆才算 stroke-linecap="round"
            if element.get("stroke-linecap") == "round":
                r = width / 2
                for cx, cy in ((x1, y1), (x2, y2)):
                    pen.ellipse([cx - r, cy - r, cx + r, cy + r], fill=stroke)

        elif tag == "circle":
            cx, cy, r = num(element, "cx") * scale, num(element, "cy") * scale, num(element, "r") * scale
            pen.ellipse([cx - r, cy - r, cx + r, cy + r], fill=color(element.get("fill")))

        # 注释节点在 lxml 里是 Comment，走不到这里

    return image


def main() -> None:
    big = draw(SVG, BASE * SUPERSAMPLE)

    # 每档单独缩，避免"用 256 缩 16"那种糊
    big.resize((BASE, BASE), Image.LANCZOS).save(PNG, format="PNG")

    frames = [big.resize(size, Image.LANCZOS) for size in ICO_SIZES]
    frames[0].save(ICO, format="ICO", sizes=ICO_SIZES)

    print(f"已生成 {ICO.name}（{len(ICO_SIZES)} 档）与 {PNG.name}（{BASE}px）")


if __name__ == "__main__":
    main()
