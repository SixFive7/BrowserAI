# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""Reduces each picture of a folder to a palette of 256 colours, which makes it about a third of its size.

uv run --no-project --with pillow --with imagequant python palette.py <folder> <out folder>
"""

import os
import sys

import imagequant
from PIL import Image

source, target = sys.argv[1], sys.argv[2]
os.makedirs(target, exist_ok=True)

for name in sorted(os.listdir(source)):
    if name.endswith(".png"):
        picture = Image.open(os.path.join(source, name)).convert("RGBA")
        small = imagequant.quantize_pil_image(picture, dithering_level=1.0, max_colors=256, min_quality=0, max_quality=100)
        small.save(os.path.join(target, name), optimize=True)
        print(name, os.path.getsize(os.path.join(source, name)), "->", os.path.getsize(os.path.join(target, name)))
