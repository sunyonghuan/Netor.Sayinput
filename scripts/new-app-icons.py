"""Generate Sayinput application icon candidates.

Each candidate is drawn with Pillow at 4x supersampling, then exported as
PNG (1024 / 256) and multi-size ICO. Output goes to
resources/icons/candidates/ (ignored by git) so the owner can pick a design
before anything is wired into the build.

Usage (from the repository root):
    python scripts/new-app-icons.py
    python scripts/new-app-icons.py --out res/icons/candidates   # write into res
    python scripts/new-app-icons.py --check                      # verify only
"""

from __future__ import annotations

import argparse
import math
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

# 1024 logical canvas, drawn at 4x and reduced; keeps every curve clean.
SIZE = 1024
SCALE = 4
S = SIZE * SCALE

# Arc / capsule palette already used by the tray glyph and the overlay.
GREEN = (31, 107, 74, 255)        # #1F6B4A
GREEN_DARK = (18, 66, 45, 255)    # #12422D
GREEN_DEEP = (12, 42, 30, 255)    # #0C2A1E
GOLD = (196, 163, 90, 255)        # #C4A35A
BLUE = (61, 107, 153, 255)        # #3D6B99
INK = (16, 22, 20, 255)           # #101614
PAPER = (247, 250, 248, 255)      # #F7FAF8
WHITE = (255, 255, 255, 255)

ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


# ---------------------------------------------------------------- helpers


def blank() -> Image.Image:
    return Image.new("RGBA", (S, S), (0, 0, 0, 0))


def vertical_gradient(top, bottom) -> Image.Image:
    """Top-to-bottom gradient over the whole supersampled canvas."""
    image = Image.new("RGBA", (S, S))
    draw = ImageDraw.Draw(image)
    for y in range(S):
        t = y / (S - 1)
        color = tuple(round(top[i] + (bottom[i] - top[i]) * t) for i in range(4))
        draw.line([(0, y), (S, y)], fill=color)
    return image


def rounded_background(image: Image.Image, top, bottom, radius_ratio=0.225, pad_ratio=0.0) -> None:
    """Paste a gradient clipped to a rounded square (adaptive-icon safe area)."""
    pad = round(S * pad_ratio)
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        [pad, pad, S - pad - 1, S - pad - 1],
        radius=round(S * radius_ratio),
        fill=255,
    )
    image.paste(vertical_gradient(top, bottom), (0, 0), mask)


def circle_background(image: Image.Image, top, bottom) -> None:
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).ellipse([0, 0, S - 1, S - 1], fill=255)
    image.paste(vertical_gradient(top, bottom), (0, 0), mask)


def round_line(draw: ImageDraw.ImageDraw, p0, p1, width: int, fill) -> None:
    draw.line([p0, p1], fill=fill, width=width, joint="curve")
    r = width / 2
    for x, y in (p0, p1):
        draw.ellipse([x - r, y - r, x + r, y + r], fill=fill)


def round_arc(draw: ImageDraw.ImageDraw, box, start: float, end: float, width: int, fill) -> None:
    """Arc plus round caps; Pillow's arc has flat ends and looks clipped otherwise."""
    draw.arc(box, start=start, end=end, fill=fill, width=width)
    cx = (box[0] + box[2]) / 2
    cy = (box[1] + box[3]) / 2
    rx = (box[2] - box[0]) / 2
    ry = (box[3] - box[1]) / 2
    r = width / 2
    for angle in (start, end):
        rad = math.radians(angle)
        x = cx + rx * math.cos(rad)
        y = cy + ry * math.sin(rad)
        draw.ellipse([x - r, y - r, x + r, y + r], fill=fill)


def round_rect_outline(draw: ImageDraw.ImageDraw, box, radius: int, width: int, fill) -> None:
    draw.rounded_rectangle(box, radius=radius, outline=fill, width=width)


def round_polyline(draw: ImageDraw.ImageDraw, points, width: int, fill) -> None:
    """Thick smooth-joined polyline with round caps; Pillow alone leaves notches."""
    draw.line(points, fill=fill, width=width, joint="curve")
    r = width / 2
    for x, y in (points[0], points[-1]):
        draw.ellipse([x - r, y - r, x + r, y + r], fill=fill)


def catmull_rom(points, samples_per_span: int = 24):
    """Interpolate a smooth curve through every control point."""
    pts = [points[0], *points, points[-1]]
    curve = []
    for i in range(1, len(pts) - 2):
        p0, p1, p2, p3 = pts[i - 1], pts[i], pts[i + 1], pts[i + 2]
        for step in range(samples_per_span):
            t = step / samples_per_span
            t2, t3 = t * t, t * t * t
            curve.append(
                (
                    0.5 * ((2 * p1[0]) + (-p0[0] + p2[0]) * t
                           + (2 * p0[0] - 5 * p1[0] + 4 * p2[0] - p3[0]) * t2
                           + (-p0[0] + 3 * p1[0] - 3 * p2[0] + p3[0]) * t3),
                    0.5 * ((2 * p1[1]) + (-p0[1] + p2[1]) * t
                           + (2 * p0[1] - 5 * p1[1] + 4 * p2[1] - p3[1]) * t2
                           + (-p0[1] + 3 * p1[1] - 3 * p2[1] + p3[1]) * t3),
                )
            )
    curve.append(points[-1])
    return curve


def microphone(draw: ImageDraw.ImageDraw, center_x: float, center_y: float, unit: float, color, width: int) -> None:
    """Outline microphone: capsule head, half-ring yoke, stem, base."""
    head_w = unit * 0.40
    head_h = unit * 0.56
    head_box = [
        center_x - head_w / 2,
        center_y - unit * 0.52,
        center_x + head_w / 2,
        center_y - unit * 0.52 + head_h,
    ]
    round_rect_outline(draw, head_box, round(head_w / 2), width, color)

    yoke_r = unit * 0.30
    yoke_box = [
        center_x - yoke_r,
        center_y - unit * 0.52 + head_h - yoke_r * 2 + unit * 0.10,
        center_x + yoke_r,
        center_y - unit * 0.52 + head_h + unit * 0.10,
    ]
    round_arc(draw, yoke_box, 15, 165, width, color)

    stem_top = (center_x, yoke_box[3] - unit * 0.02)
    stem_bottom = (center_x, yoke_box[3] + unit * 0.17)
    round_line(draw, stem_top, stem_bottom, width, color)
    base_w = unit * 0.30
    round_line(
        draw,
        (center_x - base_w / 2, stem_bottom[1]),
        (center_x + base_w / 2, stem_bottom[1]),
        width,
        color,
    )

def text_rows(draw: ImageDraw.ImageDraw, left: float, top: float, width: float, count: int, unit: float, color, weight: int) -> None:
    """Stacked written lines, last one shorter: the 'already formatted text' idea."""
    lengths = [1.0, 0.92, 0.78, 0.55]
    step = unit / max(count - 1, 1) if count > 1 else 0
    for index in range(count):
        y = top + index * step
        round_line(draw, (left, y), (left + width * lengths[index], y), weight, color)


def wave_arcs(draw: ImageDraw.ImageDraw, center_x: float, center_y: float, count: int, unit: float, color, width: int) -> None:
    """Concentric sound arcs opening to the right."""
    for index in range(count):
        r = unit * (0.22 + index * 0.17)
        box = [center_x - r, center_y - r, center_x + r, center_y + r]
        round_arc(draw, box, -52, 52, width, color)


# ---------------------------------------------------------------- candidates


def icon_mic_caret() -> Image.Image:
    """A: microphone plus an I-beam caret. Speaking in, text out."""
    image = blank()
    rounded_background(image, GREEN, GREEN_DEEP)
    draw = ImageDraw.Draw(image)
    unit = S * 0.62
    microphone(draw, S * 0.42, S * 0.50, unit * 0.92, WHITE, round(S * 0.030))
    caret = round(S * 0.028)
    caret_x, caret_top, caret_bottom = S * 0.745, S * 0.255, S * 0.745
    round_line(draw, (caret_x, caret_top), (caret_x, caret_bottom), caret, GOLD)
    round_line(draw, (caret_x - S * 0.055, caret_top), (caret_x + S * 0.055, caret_top), caret, GOLD)
    round_line(draw, (caret_x - S * 0.055, caret_bottom), (caret_x + S * 0.055, caret_bottom), caret, GOLD)
    return image


def icon_wave_text() -> Image.Image:
    """B: sound waves turning into written lines. Light card, ink strokes."""
    image = blank()
    rounded_background(image, PAPER, (222, 232, 227, 255))
    draw = ImageDraw.Draw(image)
    wave_arcs(draw, S * 0.215, S * 0.50, 3, S * 0.42, GREEN, round(S * 0.030))
    round_line(draw, (S * 0.505, S * 0.32), (S * 0.505, S * 0.68), round(S * 0.026), GOLD)
    text_rows(draw, S * 0.575, S * 0.330, S * 0.305, 4, S * 0.40, GREEN, round(S * 0.032))
    return image


def icon_bubble_mic() -> Image.Image:
    """C: speech bubble holding a microphone. Chat-sized, friendly."""
    image = blank()
    circle_background(image, GREEN, GREEN_DEEP)
    draw = ImageDraw.Draw(image)
    bubble = [S * 0.16, S * 0.20, S * 0.84, S * 0.70]
    draw.rounded_rectangle(bubble, radius=round(S * 0.13), fill=WHITE)
    draw.polygon(
        [
            (S * 0.34, S * 0.69),
            (S * 0.62, S * 0.69),
            (S * 0.42, S * 0.84),
        ],
        fill=WHITE,
    )
    microphone(draw, S * 0.50, S * 0.47, S * 0.40, GREEN, round(S * 0.028))
    return image


def icon_s_wave() -> Image.Image:
    """D: monogram S drawn as one smooth stroke. Works at 16 px."""
    image = blank()
    circle_background(image, GREEN_DEEP, INK)
    draw = ImageDraw.Draw(image)
    controls = [
        (0.690, 0.255),
        (0.560, 0.185),
        (0.430, 0.225),
        (0.395, 0.335),
        (0.470, 0.430),
        (0.585, 0.510),
        (0.630, 0.610),
        (0.555, 0.705),
        (0.415, 0.760),
        (0.300, 0.710),
    ]
    curve = catmull_rom([(x * S, y * S) for x, y in controls], samples_per_span=18)
    round_polyline(draw, curve, round(S * 0.078), WHITE)
    for index in range(3):
        x = S * (0.790 + index * 0.062)
        height = S * (0.085 + index * 0.042)
        round_line(draw, (x, S * 0.50 - height), (x, S * 0.50 + height), round(S * 0.026), GOLD)
    return image
    return image


def icon_capsule() -> Image.Image:
    """E: the floating capsule itself, with a mic and level bars inside."""
    image = blank()
    rounded_background(image, INK, GREEN_DEEP)
    draw = ImageDraw.Draw(image)
    capsule = [S * 0.10, S * 0.36, S * 0.90, S * 0.64]
    draw.rounded_rectangle(capsule, radius=round(S * 0.14), fill=GREEN)
    round_rect_outline(draw, capsule, round(S * 0.14), round(S * 0.018), GOLD)
    microphone(draw, S * 0.30, S * 0.50, S * 0.24, WHITE, round(S * 0.020))
    for index, factor in enumerate((0.5, 0.85, 1.0, 0.7, 0.45)):
        x = S * 0.52 + index * S * 0.075
        half = S * 0.115 * factor
        round_line(draw, (x, S * 0.50 - half), (x, S * 0.50 + half), round(S * 0.024), WHITE)
    return image


def icon_bars_caret() -> Image.Image:
    """F: flat single-colour mark, transparent background. Taskbar-safe."""
    image = blank()
    draw = ImageDraw.Draw(image)
    for index, factor in enumerate((0.42, 0.78, 1.0, 0.78, 0.42)):
        x = S * 0.20 + index * S * 0.115
        half = S * 0.30 * factor
        round_line(draw, (x, S * 0.44 - half), (x, S * 0.44 + half), round(S * 0.048), GREEN)
    round_line(draw, (S * 0.795, S * 0.16), (S * 0.795, S * 0.72), round(S * 0.042), INK)
    return image


CANDIDATES = [
    ("A-mic-caret", icon_mic_caret, "麦克风 + 金色文字光标：说话进、文字出，最贴近主链路"),
    ("B-wave-text", icon_wave_text, "声波转文字行：浅色卡片，语义最直白"),
    ("C-bubble-mic", icon_bubble_mic, "圆形对话气泡 + 麦克风：聊天场景联想强"),
    ("D-s-wave", icon_s_wave, "声波构成字母 S：品牌首字母，小尺寸最稳"),
    ("E-capsule", icon_capsule, "悬浮胶囊 + 电平条：呼应界面里的胶囊形态"),
    ("F-bars-caret", icon_bars_caret, "纯色电平条 + 光标：透明底，任务栏与浅深主题通用"),
]


# ---------------------------------------------------------------- export


def export(name: str, image: Image.Image, out_dir: Path) -> list[Path]:
    out_dir.mkdir(parents=True, exist_ok=True)
    written: list[Path] = []
    for target, box in ((1024, (SIZE, SIZE)), (256, (256, 256))):
        suffix = "" if target == 1024 else f"-{target}"
        png = image.resize(box, Image.LANCZOS)
        path = out_dir / f"{name}{suffix}.png"
        png.save(path, "PNG", optimize=True)
        written.append(path)

    ico_source = image.resize((256, 256), Image.LANCZOS)
    ico_path = out_dir / f"{name}.ico"
    ico_source.save(ico_path, "ICO", sizes=[(s, s) for s in ICO_SIZES])
    written.append(ico_path)
    return written


def load_font(px: int) -> ImageFont.ImageFont:
    for candidate in ("arial.ttf", "segoeui.ttf", "DejaVuSans.ttf"):
        try:
            return ImageFont.truetype(candidate, px)
        except OSError:
            continue
    return ImageFont.load_default()


def export_board(items: list[tuple[str, Image.Image]], out_dir: Path) -> Path:
    """Contact sheet: each candidate at 256 px over a light card, plus real 32 px and 16 px renders.

    Small sizes are drawn from the 256 px master the same way the ICO entries are,
    so what the board shows is what the shell will actually display in the taskbar.
    """
    cell, pad, label = 256, 28, 34
    small = 44
    columns = 3
    rows = (len(items) + columns - 1) // columns
    width = columns * (cell + pad) + pad
    height = rows * (cell + pad + label + small + 8) + pad
    board = Image.new("RGB", (width, height), (250, 250, 250))
    draw = ImageDraw.Draw(board)
    font = load_font(22)
    small_font = load_font(15)
    for index, (name, image) in enumerate(items):
        col, row = index % columns, index // columns
        x = pad + col * (cell + pad)
        y = pad + row * (cell + pad + label + small + 8)
        tile = image.resize((cell, cell), Image.LANCZOS)
        backdrop = Image.new("RGB", (cell, cell), (255, 255, 255))
        backdrop.paste(tile, (0, 0), tile)
        board.paste(backdrop, (x, y))
        draw.text((x, y + cell + 6), name, fill=(30, 30, 30), font=font)

        small_y = y + cell + label
        for size, caption in ((32, "32"), (16, "16")):
            icon = image.resize((size, size), Image.LANCZOS)
            board.paste(icon, (x, small_y + (32 - size) // 2), icon)
            draw.text((x + 46, small_y + 8), "px " + caption, fill=(90, 90, 90), font=small_font)
            small_y += 22
    path = out_dir / "preview-board.png"
    board.save(path, "PNG", optimize=True)
    return path


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate Sayinput icon candidates.")
    parser.add_argument(
        "--out",
        default="resources/icons/candidates",
        help="output directory (default: resources/icons/candidates, git-ignored)",
    )
    parser.add_argument("--check", action="store_true", help="render into memory only, write nothing")
    parser.add_argument(
        "--promote",
        metavar="NAME",
        default="",
        help="also install NAME.ico as the shipped icon res/icons/app.ico",
    )
    args = parser.parse_args()

    root = Path(__file__).resolve().parent.parent
    out_dir = Path(args.out) if Path(args.out).is_absolute() else (root / args.out).resolve()

    rendered: list[tuple[str, Image.Image]] = []
    for name, factory, _ in CANDIDATES:
        image = factory()
        if image.size != (S, S):
            print(f"FAIL {name}: canvas is {image.size}, expected {(S, S)}", file=sys.stderr)
            return 1
        rendered.append((name, image.resize((SIZE, SIZE), Image.LANCZOS)))

    if args.check:
        print(f"OK  {len(rendered)} candidates rendered, nothing written")
        return 0

    for name, image in rendered:
        for path in export(name, image, out_dir):
            print(f"OK  {relative(path, root)}")
    print(f"OK  {relative(export_board(rendered, out_dir), root)}")

    print("\nCandidates:")
    for name, _, description in CANDIDATES:
        print(f"  {name:14s} {description}")

    if args.promote:
        known = dict(rendered)
        if args.promote not in known:
            print(f"FAIL --promote {args.promote}: unknown candidate", file=sys.stderr)
            return 1
        icon_dir = root / "res" / "icons"
        icon_dir.mkdir(parents=True, exist_ok=True)
        chosen = known[args.promote]
        ico_path = icon_dir / "app.ico"
        png_path = icon_dir / "app.png"
        icns_path = icon_dir / "app.icns"
        chosen.resize((256, 256), Image.LANCZOS).save(
            ico_path, "ICO", sizes=[(size, size) for size in ICO_SIZES]
        )
        chosen.save(png_path, "PNG", optimize=True)
        # macOS 需要 .icns（ic07~ic14）。Pillow 会按需缩放，源图必须是 1024 主稿。
        chosen.save(icns_path, "ICNS")
        print(f"\nOK  已选定 {args.promote}")
        print(f"    {relative(ico_path, root)}  PE 图标（Windows 任务栏 / 资源管理器）")
        print(f"    {relative(png_path, root)}  窗口图标（Avalonia 运行时，三平台）")
        print(f"    {relative(icns_path, root)}  macOS 图标（.app bundle）")
    else:
        print("\n选定后执行（把图标接入构建）：")
        print("  python scripts/new-app-icons.py --promote <name>")
    return 0


def relative(path: Path, root: Path) -> str:
    try:
        return str(path.relative_to(root))
    except ValueError:
        return str(path)


if __name__ == "__main__":
    raise SystemExit(main())
