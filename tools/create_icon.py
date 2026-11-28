"""Create the application icon (requires Pillow)."""
from pathlib import Path
from PIL import Image, ImageDraw

size = 256
image = Image.new("RGBA", (size, size), (0, 0, 0, 0))
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((8, 8, 248, 248), radius=62, fill=(61, 83, 223, 255))
draw.rounded_rectangle((19, 19, 237, 237), radius=52, fill=(73, 104, 235, 255))
# A simple white pencil, with two small sparkle marks.
draw.polygon([(67, 169), (153, 83), (177, 107), (91, 193), (61, 199)], fill="white")
draw.polygon([(153, 83), (167, 69), (191, 93), (177, 107)], fill=(198, 218, 255, 255))
draw.line([(72, 169), (92, 189)], fill=(133, 163, 255, 255), width=6)
draw.polygon([(189, 36), (195, 53), (212, 59), (195, 65), (189, 82), (183, 65), (166, 59), (183, 53)], fill=(255, 224, 130, 255))
draw.polygon([(54, 72), (58, 83), (69, 87), (58, 91), (54, 102), (50, 91), (39, 87), (50, 83)], fill=(200, 218, 255, 255))
output = Path(__file__).resolve().parents[1] / "src" / "PromptPolisher" / "app.ico"
image.save(output, format="ICO", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
