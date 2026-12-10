#!/usr/bin/env python3
"""
Подготовка кадров Hornet, нарисованных нейросетью, для мода.

Что делает с каждой картинкой (фон розовый #FF00FF):
  1. вырезает фон (хромакей) и убирает розовую кайму на краях;
  2. подгоняет размер так, чтобы тело (без иглы) было такого же размера, как у родного кадра игры;
  3. ставит тело в ту же точку холста, где у родного кадра игры его центр.
Результат: PNG 478x294, точка героя в пикселе (172, 167), 64 px на игровую единицу, лицом влево.

Нужны Pillow и numpy. Родные кадры игры берутся из папки выгрузки (needle-upthrow-frames),
они нужны только как мерка размера и положения и в результат не попадают.

Использование:
  python tools/prepare_frames.py <папка с картинками нейросети> <папка needle-upthrow-frames> <папка результата>
"""
import sys, os
import numpy as np
from PIL import Image, ImageFilter

W, H = 478, 294
# картинка нейросети -> родной кадр игры, по которому берём размер и положение
PAIRS = {
    "up_antic_1": "Harpoon_Antic_01_attack_harpoon_throw0001.png",
    "up_antic_2": "Harpoon_Antic_02_attack_harpoon_throw0002.png",
    "up_throw":   "Harpoon_Throw_01_attack_harpoon_throw0004.png",
    "up_dash":    "Harpoon_Dash_00_attack_harpoon_throw0007.png",
    "up_catch_1": "Harpoon_Catch_00_attack_harpoon_throw0008.png",
    "up_catch_2": "Harpoon_Catch_01_attack_harpoon_throw0009.png",
}


def chroma_key(img):
    a = np.asarray(img.convert("RGB")).astype(np.float32)
    # Цвет фона: медиана по «розовым» пикселям (по краю брать нельзя: у части картинок белая рамка).
    flat = a.reshape(-1, 3)
    pink = flat[(flat[:, 0] > 180) & (flat[:, 2] > 180) & (flat[:, 1] < 90)]
    if len(pink) == 0:
        raise SystemExit("не нашёл розовый фон")
    key = np.median(pink, axis=0)
    d = np.sqrt(((a - key) ** 2).sum(axis=2))
    alpha = np.clip((d - 45.0) / (120.0 - 45.0), 0.0, 1.0)
    rgb = a.copy()
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    # Размытие (след движения) и края: чёрный контур, смешанный с розовым фоном, даёт тёмно-розовый цвет.
    # Считаем такие пиксели чёрными с прозрачностью по яркости розового.
    pinkish = (r - g > 40) & (b - g > 40) & (b > 0.6 * r) & (r > 0.6 * b)
    k_level = (key[0] + key[2]) / 2.0
    a_black = np.clip(1.0 - ((r + b) / 2.0) / k_level, 0.0, 1.0)
    alpha = np.where(pinkish, np.minimum(alpha, a_black), alpha)
    for c in (0, 1, 2):
        rgb[..., c] = np.where(pinkish, 0.0, rgb[..., c])
    # остаточная розовая кайма на других полупрозрачных пикселях
    spill = np.clip(np.minimum(rgb[..., 0], rgb[..., 2]) - rgb[..., 1], 0, None)
    soft = alpha < 0.999
    rgb[..., 0] -= np.where(soft, spill, 0.0)
    rgb[..., 2] -= np.where(soft, spill, 0.0)
    # белая рамка по краю картинки (бывает у ChatGPT): персонаж до края не доходит
    m = 14
    alpha[:m] = 0
    alpha[-m:] = 0
    alpha[:, :m] = 0
    alpha[:, -m:] = 0
    out = np.dstack([np.clip(rgb, 0, 255), alpha * 255.0]).astype(np.uint8)
    return Image.fromarray(out, "RGBA")


def body_mask(img):
    """Тело без иглы и тонких деталей: прозрачность после «сжатия» (игла тонкая и пропадает)."""
    a = img.split()[3].point(lambda v: 255 if v > 128 else 0)
    return a.filter(ImageFilter.MinFilter(9)).filter(ImageFilter.MaxFilter(9))


def stats(mask):
    m = np.asarray(mask) > 0
    ys, xs = np.nonzero(m)
    if len(xs) == 0:
        raise SystemExit("пустая маска тела")
    return m.sum(), xs.mean(), ys.mean()


def main(src, ref, dst):
    os.makedirs(dst, exist_ok=True)
    for name, game_file in PAIRS.items():
        p = os.path.join(src, name + ".png")
        if not os.path.exists(p):
            print("нет файла", p)
            continue
        img = chroma_key(Image.open(p))
        bb = img.split()[3].point(lambda v: 255 if v > 20 else 0).getbbox()
        img = img.crop(bb)
        game = Image.open(os.path.join(ref, game_file)).convert("RGBA")
        g_area, g_cx, g_cy = stats(body_mask(game))
        i_area, i_cx, i_cy = stats(body_mask(img))
        scale = (g_area / i_area) ** 0.5
        new = img.resize((max(1, round(img.width * scale)), max(1, round(img.height * scale))), Image.LANCZOS)
        n_area, n_cx, n_cy = stats(body_mask(new))
        canvas = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        canvas.alpha_composite(new, (round(g_cx - n_cx), round(g_cy - n_cy)))
        canvas.save(os.path.join(dst, name + ".png"))
        print(f"{name}: scale {scale:.3f}, body centre ({g_cx:.0f},{g_cy:.0f})")


if __name__ == "__main__":
    if len(sys.argv) != 4:
        print(__doc__)
        sys.exit(1)
    main(*sys.argv[1:])
