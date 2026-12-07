# The core decals' descriptors are upstream's and name images the MIT tree lacks. Each decal here is our own drawing,
# written under the names its descriptor asks for.
import xml.etree.ElementTree as ET
from collections import namedtuple
import numpy as np
from . import images as im

# rough, metal: the roughness and metalness its surface takes. maps: which of a normal ("n") and a height ("h") map its
# descriptor also names. art: SVG shapes on a 256 canvas, painted in order (polygon, circle, polyline, line; fill and
# stroke with their opacities).
Decal = namedtuple("Decal", "rough metal maps art")

SIZE = 256
# Coverage is counted on a grid of sample points, not drawn by an image library, so every machine writes the same pixels.
SAMPLES = 8


def points(text):
    return [tuple(float(c) for c in p.split(",")) for p in text.split()]


def rows(ys, lo, hi):
    return slice(int(np.searchsorted(ys, lo, "left")), int(np.searchsorted(ys, hi, "right")))


def inside_polygon(xs, ys, pts):
    winding = np.zeros((len(ys), len(xs)), int)
    for (ax, ay), (bx, by) in zip(pts, pts[1:] + pts[:1]):
        if ay == by:
            continue
        band = rows(ys, min(ay, by), max(ay, by))
        x, y = xs[None, :], ys[band, None]
        side = (bx - ax) * (y - ay) - (x - ax) * (by - ay)
        winding[band] += ((ay <= y) & (by > y) & (side > 0)).astype(int) - ((ay > y) & (by <= y) & (side < 0)).astype(int)
    return winding != 0


def add_disc(hit, xs, ys, cx, cy, r):
    band, span = rows(ys, cy - r, cy + r), rows(xs, cx - r, cx + r)
    hit[band, span] |= (xs[None, span] - cx) ** 2 + (ys[band, None] - cy) ** 2 <= r * r


def inside_disc(xs, ys, cx, cy, r):
    hit = np.zeros((len(ys), len(xs)), bool)
    add_disc(hit, xs, ys, cx, cy, r)
    return hit


# Butt ends, as SVG strokes have unless told otherwise; a disc at each joint stands for the join.
def inside_stroke(xs, ys, pts, width, closed, round_ends):
    half = width / 2
    hit = np.zeros((len(ys), len(xs)), bool)
    for (ax, ay), (bx, by) in zip(pts, pts[1:] + (pts[:1] if closed else [])):
        band, span = rows(ys, min(ay, by) - half, max(ay, by) + half), rows(xs, min(ax, bx) - half, max(ax, bx) + half)
        x, y = xs[None, span], ys[band, None]
        dx, dy = bx - ax, by - ay
        length2 = dx * dx + dy * dy
        along = (x - ax) * dx + (y - ay) * dy
        across = (x - ax) * dy - (y - ay) * dx
        hit[band, span] |= (along >= 0) & (along <= length2) & (across * across <= half * half * length2)
    for px, py in (pts if closed or round_ends else pts[1:-1]):
        add_disc(hit, xs, ys, px, py, half)
    return hit


def coverage(inside, lo, hi):
    (x0, y0), (x1, y1) = lo, hi
    x0, y0, x1, y1 = max(int(np.floor(x0)), 0), max(int(np.floor(y0)), 0), min(int(np.ceil(x1)), SIZE), min(int(np.ceil(y1)), SIZE)
    full = np.zeros((SIZE, SIZE))
    if x1 <= x0 or y1 <= y0:
        return full
    xs = x0 + (np.arange((x1 - x0) * SAMPLES) + 0.5) / SAMPLES
    ys = y0 + (np.arange((y1 - y0) * SAMPLES) + 0.5) / SAMPLES
    full[y0:y1, x0:x1] = inside(xs, ys).reshape(y1 - y0, SAMPLES, x1 - x0, SAMPLES).mean(axis=(1, 3))
    return full


def paint(canvas, cover, color, opacity):
    a = (cover * opacity)[..., None]
    canvas[..., :3] = canvas[..., :3] * (1 - a) + np.array(im.hexrgb(color)) / 255 * a
    canvas[..., 3:] = canvas[..., 3:] * (1 - a) + a


def color(art):
    canvas = np.zeros((SIZE, SIZE, 4))  # premultiplied
    for e in ET.fromstring(f"<g>{art}</g>"):
        get = lambda name, default=None: e.attrib.get(name, default)
        if e.tag == "circle":
            cx, cy, r = float(get("cx")), float(get("cy")), float(get("r"))
            pts, closed = [(cx, cy)], True
            fill = lambda x, y: inside_disc(x, y, cx, cy, r)
            pad = r
        elif e.tag == "line":
            pts, closed, fill, pad = [(float(get("x1")), float(get("y1"))), (float(get("x2")), float(get("y2")))], False, None, 0
        else:
            pts, closed, pad = points(get("points")), e.tag == "polygon", 0
            fill = lambda x, y: inside_polygon(x, y, pts)
        xs, ys = [p[0] for p in pts], [p[1] for p in pts]
        if fill and get("fill", "none") != "none":
            paint(canvas, coverage(fill, (min(xs) - pad, min(ys) - pad), (max(xs) + pad, max(ys) + pad)), get("fill"), float(get("fill-opacity", 1)))
        if get("stroke", "none") != "none":
            width = float(get("stroke-width", 1))
            stroke = lambda x, y: inside_stroke(x, y, pts, width, closed, get("stroke-linecap") == "round")
            paint(canvas, coverage(stroke, (min(xs) - width, min(ys) - width), (max(xs) + width, max(ys) + width)), get("stroke"), float(get("stroke-opacity", 1)))
    alpha = canvas[..., 3:]
    rgb = np.divide(canvas[..., :3], alpha, out=np.zeros((SIZE, SIZE, 3)), where=alpha > 0)
    return np.rint(np.concatenate([rgb, alpha], axis=2) * 255).astype(np.uint8)


# The decal shader takes roughness, metalness and occlusion from red, green and blue. A normal of straight out and a height of
# all white leave the surface as it lies: white is the top of the parallax march, so nothing shifts and every pixel is covered.
def assets(tex):
    out = {}
    for base, decal in ART.items():
        out[f"{base}_color.png"] = tex(lambda decal=decal: color(decal.art))
        out[f"{base}_rmo.png"] = tex(lambda decal=decal: im.flat(16, (round(decal.rough * 255), decal.metal * 255, 255)))
        if "n" in decal.maps:
            out[f"{base}_normal.png"] = tex(lambda: im.flat(16, (128, 128, 255)))
        if "h" in decal.maps:
            out[f"{base}_height.png"] = tex(lambda: im.flat(16, (255, 255, 255)))
    return out


ART = {
    "decals/blood/decal_blood_splatter_01": Decal(0.85, 0, "nh", """
<polygon points="175.9,128.0 179.3,140.6 155.6,142.5 168.4,163.8 147.1,155.7 140.9,162.0 133.1,170.0 120.6,188.8 116.7,157.9 100.6,167.8 94.4,157.7 81.3,152.5 96.8,135.7 66.7,128.0 89.3,118.5 86.6,106.3 97.3,100.8 103.5,92.5 112.2,86.4 123.5,91.0 133.8,80.4 149.0,72.7 152.4,92.7 161.1,98.6 176.6,102.5 170.4,117.6" fill="#6e0a0a" fill-opacity="0.9"/>
<circle cx="78.5" cy="194.7" r="8.2" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="71.8" cy="168.1" r="10.4" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="69.4" cy="38.3" r="5.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="193.9" cy="155.9" r="7.1" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="60.0" cy="197.1" r="9.6" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="157.3" cy="229.9" r="4.4" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="119.7" cy="188.2" r="10.7" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="174.1" cy="168.4" r="7.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="149.1" cy="73.8" r="8.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="165.6" cy="206.8" r="5.5" fill="#6e0a0a" fill-opacity="0.85"/>
<polygon points="154.6,128.0 151.5,141.6 136.7,143.1 128.0,145.8 117.1,146.9 107.5,139.9 110.8,128.0 104.7,114.5 116.5,108.0 128.0,103.1 136.5,113.4 145.2,118.1" fill="#3a0404" fill-opacity="0.6"/>
"""),
    "decals/blood/decal_blood_splatter_02": Decal(0.85, 0, "nh", """
<polygon points="169.4,128.0 170.2,138.4 157.6,143.6 155.8,152.6 149.6,159.4 149.7,185.2 131.4,156.2 124.4,157.8 115.6,160.6 94.0,177.2 81.2,169.4 87.6,149.2 84.6,138.7 90.0,128.0 92.0,119.1 79.4,102.5 94.9,98.7 99.1,86.1 114.4,92.0 122.7,84.5 135.0,70.7 139.1,98.8 150.1,96.0 150.8,107.8 183.7,98.8 179.9,115.2" fill="#6e0a0a" fill-opacity="0.9"/>
<circle cx="172.0" cy="58.6" r="9.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="129.7" cy="184.0" r="11.3" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="204.7" cy="113.8" r="6.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="189.4" cy="210.1" r="9.1" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="227.5" cy="116.4" r="4.7" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="145.2" cy="202.3" r="9.5" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="133.2" cy="186.2" r="7.3" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="48.8" cy="57.6" r="5.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="73.2" cy="160.0" r="4.2" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="196.7" cy="128.6" r="6.2" fill="#6e0a0a" fill-opacity="0.85"/>
<polygon points="153.3,128.0 149.0,140.1 138.4,146.0 128.0,147.6 115.5,149.6 105.8,140.8 99.9,128.0 106.3,115.4 116.7,108.4 128.0,100.1 137.5,111.5 147.2,116.9" fill="#3a0404" fill-opacity="0.6"/>
"""),
    "decals/blood/decal_blood_splatter_03": Decal(0.85, 0, "nh", """
<polygon points="161.9,128.0 168.0,137.9 172.4,151.3 176.1,170.6 162.5,178.0 144.5,171.4 132.4,164.1 122.6,172.2 115.2,161.8 91.9,180.3 105.5,147.9 79.2,153.6 88.9,137.6 99.1,128.0 101.0,121.4 99.7,113.1 100.4,103.5 92.2,76.1 113.8,90.6 121.9,78.1 132.0,94.8 141.2,93.1 144.4,104.2 174.5,86.8 181.2,100.1 182.2,114.6" fill="#6e0a0a" fill-opacity="0.9"/>
<circle cx="46.9" cy="166.3" r="6.7" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="166.0" cy="214.1" r="5.9" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="178.7" cy="105.7" r="11.9" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="70.5" cy="113.5" r="7.4" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="108.0" cy="183.1" r="6.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="50.3" cy="187.4" r="11.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="131.4" cy="198.6" r="10.5" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="125.4" cy="48.5" r="4.7" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="190.5" cy="137.9" r="6.6" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="193.0" cy="163.2" r="9.1" fill="#6e0a0a" fill-opacity="0.85"/>
<polygon points="144.4,128.0 152.0,141.8 138.3,145.9 128.0,144.0 114.4,151.5 106.2,140.6 100.3,128.0 104.6,114.5 118.9,112.2 128.0,100.3 140.3,106.7 145.6,117.8" fill="#3a0404" fill-opacity="0.6"/>
"""),
    "decals/blood/decal_blood_splatter_04": Decal(0.85, 0, "nh", """
<polygon points="159.4,128.0 169.8,138.3 159.5,144.5 159.6,156.0 154.6,166.6 141.6,164.0 135.6,190.2 123.8,162.4 109.5,176.8 102.9,164.3 85.7,165.4 96.9,144.3 93.8,136.4 84.7,128.0 66.3,112.8 99.9,113.3 101.8,104.8 106.5,96.9 115.2,94.4 120.6,66.8 133.2,84.9 147.2,77.4 156.0,87.5 174.9,86.4 184.2,98.5 178.3,115.6" fill="#6e0a0a" fill-opacity="0.9"/>
<circle cx="191.8" cy="58.0" r="9.0" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="88.3" cy="185.6" r="10.9" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="211.9" cy="134.1" r="5.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="189.5" cy="148.3" r="10.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="191.0" cy="161.8" r="7.1" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="87.1" cy="200.1" r="5.8" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="214.5" cy="107.9" r="9.0" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="90.3" cy="176.5" r="9.2" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="142.1" cy="53.1" r="6.6" fill="#6e0a0a" fill-opacity="0.85"/>
<circle cx="165.0" cy="185.0" r="4.7" fill="#6e0a0a" fill-opacity="0.85"/>
<polygon points="147.7,128.0 142.0,136.1 140.5,149.7 128.0,143.5 114.1,152.2 108.5,139.3 112.4,128.0 108.0,116.5 115.4,106.2 128.0,108.5 140.3,106.8 144.0,118.8" fill="#3a0404" fill-opacity="0.6"/>
"""),
    "decals/impact/ceramic/decal_impact_ceramic_01": Decal(0.85, 0, "nh", """
<polygon points="175.0,128.0 183.8,144.4 188.1,166.7 157.2,161.7 148.0,171.8 135.1,177.3 121.1,175.6 107.1,173.8 92.8,168.7 85.0,155.6 68.5,145.5 50.2,128.0 62.5,108.8 65.0,87.5 93.3,88.0 110.6,89.9 118.3,60.8 136.2,71.3 156.4,65.7 160.7,90.3 162.9,105.6 179.7,112.8" fill="#d8d3c8" fill-opacity="0.85"/>
<polygon points="151.6,128.0 148.1,137.7 144.6,148.8 133.6,152.5 123.0,149.9 112.9,146.9 107.2,138.0 101.4,128.0 105.3,117.1 114.2,110.6 120.8,96.3 135.2,96.6 140.6,112.2 155.1,115.0" fill="#2b2927" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/ceramic/decal_impact_ceramic_02": Decal(0.85, 0, "nh", """
<polygon points="186.5,128.0 171.2,140.7 180.1,161.5 152.8,156.6 158.8,195.4 137.8,196.4 121.2,175.4 101.9,185.1 99.6,160.8 74.0,162.7 83.3,141.1 63.3,128.0 67.5,110.3 66.5,88.5 79.5,72.1 100.7,68.3 121.3,81.1 136.6,67.8 144.8,91.1 178.3,70.0 172.9,99.1 186.7,110.8" fill="#d8d3c8" fill-opacity="0.85"/>
<polygon points="151.3,128.0 147.4,137.4 140.3,143.4 133.5,152.2 121.2,157.8 110.3,150.2 98.8,142.1 100.1,128.0 103.1,116.0 114.8,111.4 121.1,97.6 132.6,107.7 143.9,108.1 156.3,114.4" fill="#2b2927" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/ceramic/decal_impact_ceramic_03": Decal(0.85, 0, "nh", """
<polygon points="190.1,128.0 179.3,143.1 186.6,165.7 178.0,185.8 151.5,179.5 134.3,172.1 119.6,186.4 107.9,172.1 102.4,157.6 93.7,150.0 61.4,147.5 66.4,128.0 58.7,107.6 92.8,105.4 97.9,93.3 97.4,61.0 118.1,58.9 134.2,84.9 150.2,79.3 177.1,71.4 180.4,94.3 168.3,116.2" fill="#d8d3c8" fill-opacity="0.85"/>
<polygon points="155.6,128.0 147.9,137.6 144.1,148.2 134.8,157.7 121.8,155.2 108.8,152.0 100.3,141.3 96.7,128.0 99.9,114.5 109.1,104.3 121.5,99.6 133.1,105.6 141.2,111.4 147.3,118.7" fill="#2b2927" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/concrete/decal_impact_concrete_01": Decal(0.85, 0, "nh", """
<polygon points="205.9,128.0 200.2,149.2 176.6,159.2 167.8,174.0 146.3,168.1 138.6,201.6 119.3,188.2 108.7,170.3 94.5,166.7 68.1,166.5 75.7,143.3 70.0,128.0 73.3,111.9 74.2,93.4 80.0,72.7 108.4,85.0 118.4,61.1 135.9,72.9 147.4,85.5 152.9,99.2 181.9,93.4 185.7,111.0" fill="#77736b" fill-opacity="0.85"/>
<polygon points="148.9,128.0 146.8,137.1 143.2,147.1 134.8,158.0 121.9,154.8 115.7,143.4 107.5,137.9 102.1,128.0 103.4,116.1 115.1,111.8 122.3,103.1 134.4,99.8 143.2,108.9 145.8,119.4" fill="#1d1c1a" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/concrete/decal_impact_concrete_02": Decal(0.85, 0, "nh", """
<polygon points="188.6,128.0 195.2,147.7 184.3,164.2 160.6,165.7 155.0,187.0 138.4,200.3 119.0,190.6 104.0,180.6 99.9,160.5 62.9,169.9 74.9,143.6 89.0,128.0 74.1,112.2 65.3,87.7 87.8,81.7 98.2,62.7 117.5,55.1 135.0,79.2 159.5,59.0 167.9,82.0 177.1,96.5 196.1,108.0" fill="#77736b" fill-opacity="0.85"/>
<polygon points="157.9,128.0 149.1,138.2 143.5,147.4 132.5,147.6 120.9,159.1 108.2,152.9 109.8,136.8 105.1,128.0 107.2,118.0 110.1,105.5 122.7,104.8 132.8,106.9 147.5,103.6 156.6,114.2" fill="#1d1c1a" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/concrete/decal_impact_concrete_03": Decal(0.85, 0, "nh", """
<polygon points="176.9,128.0 179.2,143.0 168.5,154.0 154.9,159.0 152.6,181.8 133.8,168.2 117.4,201.7 97.1,195.6 85.9,176.6 68.1,166.5 53.5,149.9 52.5,128.0 59.2,107.8 67.7,89.2 80.7,73.4 97.0,60.2 118.6,62.9 135.8,74.1 153.9,71.2 154.8,97.1 176.5,96.8 186.1,110.9" fill="#77736b" fill-opacity="0.85"/>
<polygon points="156.7,128.0 156.4,141.7 146.3,150.9 133.0,150.1 121.2,157.6 109.3,151.4 99.3,141.8 101.9,128.0 106.0,117.4 108.3,103.3 123.6,108.9 132.5,108.5 141.5,111.1 155.6,114.7" fill="#1d1c1a" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/concrete/decal_impact_concrete_04": Decal(0.85, 0, "nh", """
<polygon points="171.2,128.0 176.7,142.3 175.0,158.2 169.1,175.5 157.5,192.6 135.6,181.1 121.4,173.6 108.3,171.2 83.7,179.1 84.0,156.3 57.4,148.7 78.8,128.0 74.4,112.3 78.7,96.3 99.3,94.9 99.1,64.7 122.4,89.1 135.7,74.5 156.5,65.6 166.3,83.8 189.1,88.7 174.7,114.3" fill="#77736b" fill-opacity="0.85"/>
<polygon points="147.7,128.0 148.6,137.9 145.0,149.4 134.5,156.5 122.3,152.8 112.0,148.0 108.4,137.5 105.3,128.0 104.3,116.6 108.3,103.2 122.2,102.8 134.7,98.8 140.7,112.1 150.4,117.2" fill="#1d1c1a" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/dirt/decal_impact_dirt_01": Decal(0.85, 0, "nh", """
<polygon points="184.7,128.0 187.7,145.5 180.2,161.6 174.5,181.7 153.7,184.4 137.9,196.6 117.3,202.5 104.0,180.5 78.9,184.7 74.5,162.4 56.7,148.9 59.9,128.0 84.6,115.3 75.8,94.4 84.5,77.8 109.7,87.9 122.6,90.4 138.9,52.2 149.5,80.9 175.6,73.1 168.5,102.0 193.1,108.9" fill="#4b3a28" fill-opacity="0.85"/>
<polygon points="148.3,128.0 148.2,137.7 141.4,144.8 133.0,149.9 121.2,157.9 107.8,153.4 106.9,138.2 98.8,128.0 99.8,114.4 114.0,110.4 121.5,99.6 133.8,102.7 146.4,105.0 153.9,115.6" fill="#1b140d" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/dirt/decal_impact_dirt_02": Decal(0.85, 0, "nh", """
<polygon points="181.0,128.0 177.2,142.5 165.3,152.0 173.7,180.8 150.7,177.6 134.9,176.0 117.0,204.2 97.5,194.9 84.7,177.9 83.5,156.6 60.5,147.8 66.0,128.0 79.1,113.7 79.5,96.9 83.1,76.1 105.6,78.9 118.4,61.4 135.7,74.7 153.4,72.3 166.2,83.9 164.7,104.4 173.5,114.6" fill="#4b3a28" fill-opacity="0.85"/>
<polygon points="152.1,128.0 151.9,139.5 141.2,144.5 134.9,158.4 122.6,151.8 113.6,146.0 107.1,138.1 104.1,128.0 108.9,118.8 110.7,106.3 123.1,106.7 134.9,97.7 142.0,110.4 147.4,118.7" fill="#1b140d" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/fabric/decal_impact_fabric_01": Decal(0.85, 0, "nh", """
<polygon points="148.3,128.0 166.2,139.2 152.2,143.5 154.5,158.5 144.3,163.8 132.1,156.7 123.3,160.4 117.9,150.0 106.4,152.9 102.5,144.4 90.8,138.9 89.9,128.0 108.6,122.3 107.0,114.5 114.0,111.9 118.7,107.6 123.3,95.5 132.1,99.6 138.1,105.9 145.9,107.4 146.3,116.2 166.2,116.8" fill="#3a3836" fill-opacity="0.85"/>
<polygon points="141.8,128.0 138.8,133.2 134.6,136.3 131.4,142.7 124.8,142.1 119.1,139.1 116.0,133.8 116.3,128.0 113.7,121.1 119.3,117.1 124.7,113.8 130.9,115.1 137.0,116.7 141.1,121.7" fill="#121110" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="5.4" fill="#000000"/>
"""),
    "decals/impact/fabric/decal_impact_fabric_02": Decal(0.85, 0, "nh", """
<polygon points="163.4,128.0 165.2,138.9 151.0,142.8 142.2,144.3 138.8,151.7 133.5,166.5 125.1,148.4 118.3,149.3 103.7,156.1 94.9,149.3 93.7,138.1 91.2,128.0 95.2,118.4 103.7,112.4 101.5,97.5 118.3,106.7 123.6,97.6 131.1,106.2 141.8,97.7 153.8,98.3 150.2,113.8 164.4,117.3" fill="#3a3836" fill-opacity="0.85"/>
<polygon points="140.1,128.0 141.3,134.4 136.7,138.9 131.0,141.2 125.4,139.4 118.2,140.3 116.1,133.7 116.5,128.0 116.4,122.4 119.4,117.2 125.2,115.9 130.7,116.2 134.6,119.7 138.9,122.7" fill="#121110" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="5.4" fill="#000000"/>
"""),
    "decals/impact/fabric/decal_impact_fabric_03": Decal(0.85, 0, "nh", """
<polygon points="161.7,128.0 147.4,133.7 158.2,147.4 151.6,155.2 140.7,155.7 133.7,167.7 124.6,151.7 111.3,164.6 108.6,150.3 98.7,146.8 98.4,136.7 89.6,128.0 100.1,119.8 107.5,114.8 114.4,112.3 118.8,107.8 124.1,100.9 131.6,102.7 136.8,108.6 150.9,101.6 158.2,108.6 152.9,120.7" fill="#3a3836" fill-opacity="0.85"/>
<polygon points="140.4,128.0 141.7,134.6 137.1,139.4 131.4,142.8 125.5,138.7 118.7,139.7 115.2,134.2 114.6,128.0 115.8,122.1 119.0,116.7 125.7,118.0 131.0,115.0 135.0,119.2 137.9,123.3" fill="#121110" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="5.4" fill="#000000"/>
"""),
    "decals/impact/flesh/decal_impact_flesh_01": Decal(0.85, 0, "nh", """
<polygon points="165.3,128.0 159.1,135.7 183.8,157.3 172.9,167.7 162.2,177.5 143.6,169.2 132.9,168.7 121.6,181.0 107.1,183.1 97.0,173.0 106.7,146.9 89.4,148.2 86.3,138.3 85.6,128.0 87.8,118.1 84.4,105.1 101.1,104.2 101.8,90.1 110.7,82.3 123.6,92.1 133.6,82.2 149.0,72.5 146.9,100.7 152.5,106.3 176.6,102.5 165.5,118.7" fill="#7a1010" fill-opacity="0.9"/>
<circle cx="159.4" cy="205.4" r="5.0" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="73.2" cy="141.7" r="6.6" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="64.1" cy="132.5" r="5.4" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="160.1" cy="212.3" r="11.2" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="71.2" cy="56.5" r="11.5" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="156.4" cy="32.9" r="11.7" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="62.5" cy="202.6" r="10.2" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="95.1" cy="176.9" r="8.2" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="189.5" cy="104.6" r="9.0" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="171.4" cy="218.9" r="11.9" fill="#7a1010" fill-opacity="0.85"/>
<polygon points="155.3,128.0 145.3,138.0 136.7,143.0 128.0,144.1 114.6,151.3 113.9,136.1 106.0,128.0 111.0,118.2 120.2,114.4 128.0,104.7 139.0,108.9 144.9,118.3" fill="#2a0303" fill-opacity="0.6"/>
"""),
    "decals/impact/flesh/decal_impact_flesh_02": Decal(0.85, 0, "nh", """
<polygon points="170.4,128.0 164.6,137.0 179.6,155.1 165.0,160.7 155.1,167.2 145.0,172.9 133.4,172.9 124.2,159.6 110.9,173.0 112.1,151.1 102.5,150.6 94.9,145.4 95.1,136.1 72.0,128.0 100.8,121.3 82.2,103.9 102.7,105.6 99.9,87.3 109.3,78.8 121.0,70.2 134.8,72.0 143.1,88.3 147.9,99.1 163.3,96.8 162.7,109.8 172.2,117.1" fill="#7a1010" fill-opacity="0.9"/>
<circle cx="39.7" cy="112.5" r="10.7" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="206.9" cy="81.2" r="10.4" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="169.5" cy="216.9" r="9.8" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="124.2" cy="28.2" r="5.9" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="63.2" cy="132.2" r="5.5" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="205.6" cy="162.5" r="8.9" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="173.8" cy="209.5" r="6.4" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="70.1" cy="104.1" r="11.4" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="111.4" cy="198.1" r="11.5" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="216.9" cy="150.6" r="8.1" fill="#7a1010" fill-opacity="0.85"/>
<polygon points="152.1,128.0 147.6,139.3 142.2,152.5 128.0,145.4 115.9,149.0 107.6,139.8 105.4,128.0 105.4,115.0 115.0,105.5 128.0,105.1 137.0,112.5 146.3,117.4" fill="#2a0303" fill-opacity="0.6"/>
"""),
    "decals/impact/flesh/decal_impact_flesh_03": Decal(0.85, 0, "nh", """
<polygon points="162.1,128.0 187.7,142.7 182.6,156.7 153.3,150.4 144.4,151.7 145.4,174.0 133.8,175.5 121.7,179.7 113.6,166.0 96.6,173.5 106.2,147.3 92.4,146.7 70.9,142.1 89.6,128.0 100.3,121.2 100.9,113.8 101.5,104.5 105.7,95.8 111.5,84.4 121.0,70.0 134.9,71.4 141.5,92.4 158.3,84.1 158.2,101.3 175.0,103.4 189.9,112.7" fill="#7a1010" fill-opacity="0.9"/>
<circle cx="156.5" cy="184.4" r="8.4" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="26.6" cy="109.0" r="10.1" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="171.3" cy="90.6" r="9.1" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="152.7" cy="183.4" r="7.2" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="182.5" cy="168.1" r="8.2" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="160.3" cy="61.8" r="8.8" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="38.6" cy="149.5" r="6.2" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="20.1" cy="142.6" r="5.1" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="156.2" cy="192.5" r="11.5" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="218.7" cy="74.5" r="11.4" fill="#7a1010" fill-opacity="0.85"/>
<polygon points="147.0,128.0 141.4,135.7 140.7,150.0 128.0,148.5 114.4,151.5 110.4,138.1 99.4,128.0 113.6,119.7 117.9,110.4 128.0,106.6 138.9,109.2 147.1,117.0" fill="#2a0303" fill-opacity="0.6"/>
"""),
    "decals/impact/flesh/decal_impact_flesh_04": Decal(0.85, 0, "n", """
<polygon points="155.6,128.0 155.7,134.8 166.5,148.2 171.8,166.8 155.7,168.1 138.4,155.4 133.2,170.7 121.5,181.1 112.1,169.8 94.6,176.3 98.6,154.0 83.5,151.3 98.2,135.3 89.0,128.0 72.7,114.4 78.4,102.0 89.3,93.7 91.8,75.6 109.1,78.0 122.4,82.0 133.1,86.1 144.8,83.7 156.4,86.9 155.2,103.9 174.1,103.8 165.5,118.8" fill="#7a1010" fill-opacity="0.9"/>
<circle cx="113.9" cy="193.4" r="10.0" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="96.4" cy="173.2" r="7.0" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="116.7" cy="73.4" r="4.6" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="62.8" cy="142.4" r="8.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="150.3" cy="229.7" r="4.6" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="191.6" cy="129.8" r="9.0" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="69.3" cy="49.2" r="9.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="179.2" cy="32.6" r="9.0" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="38.5" cy="140.8" r="8.7" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="192.8" cy="41.9" r="9.4" fill="#7a1010" fill-opacity="0.85"/>
<polygon points="149.6,128.0 148.8,140.0 140.2,149.1 128.0,152.5 113.8,152.6 112.7,136.8 102.6,128.0 114.0,119.9 116.1,107.3 128.0,99.6 141.9,103.9 146.1,117.6" fill="#2a0303" fill-opacity="0.6"/>
"""),
    "decals/impact/flesh/decal_impact_flesh_05": Decal(0.85, 0, "nh", """
<polygon points="160.5,128.0 167.8,137.8 158.3,143.9 167.5,163.0 153.7,165.3 139.5,158.3 133.2,171.0 121.2,184.4 114.8,162.8 104.6,161.9 92.6,159.4 101.1,142.1 95.3,136.1 89.9,128.0 78.6,115.8 71.7,98.4 97.0,100.6 106.5,96.8 108.9,77.7 124.6,99.7 133.2,85.1 142.8,89.1 149.8,96.5 166.7,93.7 182.0,99.7 185.2,113.9" fill="#7a1010" fill-opacity="0.9"/>
<circle cx="198.9" cy="127.1" r="10.5" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="221.9" cy="156.2" r="10.4" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="213.9" cy="147.4" r="8.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="195.4" cy="210.4" r="8.9" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="40.8" cy="120.3" r="4.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="163.6" cy="65.6" r="9.4" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="184.0" cy="90.7" r="5.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="57.8" cy="114.4" r="5.7" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="129.7" cy="47.3" r="6.9" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="121.2" cy="58.9" r="8.4" fill="#7a1010" fill-opacity="0.85"/>
<polygon points="143.6,128.0 143.2,136.8 140.2,149.1 128.0,151.6 120.2,141.5 104.2,141.7 108.0,128.0 106.6,115.7 114.4,104.5 128.0,107.6 141.2,105.1 151.5,114.4" fill="#2a0303" fill-opacity="0.6"/>
"""),
    "decals/impact/flesh/decal_impact_flesh_06": Decal(0.85, 0, "nh", """
<polygon points="185.1,128.0 163.7,136.8 180.5,155.5 161.4,157.6 155.3,167.5 146.2,176.0 134.8,184.1 122.0,177.7 117.0,156.9 101.4,166.6 89.9,161.8 80.1,153.2 68.3,142.7 73.7,128.0 93.0,119.4 92.2,109.2 84.8,89.7 98.6,85.5 108.5,76.6 122.1,79.2 134.2,77.1 145.6,81.6 157.2,85.8 163.7,96.4 157.7,112.4 167.7,118.2" fill="#7a1010" fill-opacity="0.9"/>
<circle cx="163.0" cy="80.7" r="8.8" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="79.9" cy="87.8" r="8.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="169.1" cy="196.3" r="6.8" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="120.7" cy="189.0" r="5.1" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="154.6" cy="179.5" r="12.0" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="226.5" cy="137.8" r="8.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="76.4" cy="34.4" r="9.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="115.2" cy="18.9" r="8.4" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="193.5" cy="153.8" r="6.0" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="72.2" cy="221.9" r="10.0" fill="#7a1010" fill-opacity="0.85"/>
<polygon points="155.6,128.0 148.6,139.9 140.0,148.8 128.0,145.8 115.9,148.9 114.3,135.9 101.0,128.0 114.2,120.0 116.1,107.3 128.0,102.1 141.4,104.9 144.3,118.6" fill="#2a0303" fill-opacity="0.6"/>
"""),
    "decals/impact/flesh/decal_impact_flesh_07": Decal(0.85, 0, "nh", """
<polygon points="185.2,128.0 165.6,137.3 160.8,145.2 174.5,169.2 148.9,158.3 139.6,158.7 135.2,187.5 123.7,163.2 115.0,162.2 108.1,156.9 103.5,149.7 87.3,149.3 81.1,139.6 92.5,128.0 76.9,115.4 92.1,109.2 82.5,87.7 93.4,77.9 114.5,92.5 120.3,64.6 132.4,91.7 144.9,83.5 146.0,101.9 165.4,94.8 161.2,110.6 168.8,117.9" fill="#7a1010" fill-opacity="0.9"/>
<circle cx="66.5" cy="124.7" r="5.7" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="175.5" cy="213.7" r="5.1" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="40.1" cy="128.3" r="9.2" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="73.7" cy="141.5" r="4.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="72.0" cy="98.5" r="10.3" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="214.0" cy="164.9" r="7.5" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="49.2" cy="167.4" r="9.1" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="224.8" cy="121.3" r="8.0" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="55.5" cy="109.7" r="8.8" fill="#7a1010" fill-opacity="0.85"/>
<circle cx="172.6" cy="177.5" r="6.2" fill="#7a1010" fill-opacity="0.85"/>
<polygon points="150.3,128.0 143.8,137.1 137.1,143.8 128.0,148.9 120.0,141.8 114.7,135.7 103.3,128.0 104.5,114.4 118.2,111.0 128.0,107.1 139.8,107.6 142.8,119.4" fill="#2a0303" fill-opacity="0.6"/>
"""),
    "decals/impact/glass/decal_impact_glass_01": Decal(0.1, 0, "nh", """
<polyline points="128,128 155.3,134.3 183.1,137.4 210.8,133.1 236.1,121.2" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 101.4,136.6 77.6,151.5 60.6,173.7 49.4,199.3" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 148.8,146.7 167.9,167.2 191.5,182.3 218.0,191.2" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 140.7,103.0 153.7,78.3 167.0,53.6 182.5,30.3" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 135.8,154.9 151.7,177.9 165.6,202.2 186.3,221.1" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 120.6,101.0 112.1,74.3 100.8,48.7 96.0,21.1" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 149.0,109.5 171.0,92.1 189.1,70.8 213.3,56.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 131.4,155.8 133.1,183.7 135.0,211.7 139.8,239.3" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 137.7,101.7 138.9,73.7 137.1,45.8 134.0,18.0" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polygon points="147.4,128.0 147.5,142.2 133.9,146.2 120.2,152.0 107.8,142.7 104.5,128.0 109.1,114.3 120.5,104.8 134.7,107.3 147.8,113.6" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<polygon points="169.6,128.0 162.9,153.4 143.9,176.9 114.3,170.2 97.7,150.0 88.0,128.0 92.4,102.1 116.7,93.1 143.8,79.4 168.2,98.8" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<circle cx="128" cy="128" r="7" fill="#5d6a70"/>
"""),
    "decals/impact/glass/decal_impact_glass_02": Decal(0.1, 0, "nh", """
<polyline points="128,128 100.2,131.2 72.2,131.2 45.3,123.2 22.1,107.6" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 143.5,151.3 158.4,175.0 175.8,197.0 191.1,220.4" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 124.9,155.8 127.6,183.7 136.7,210.2 154.4,231.9" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 106.1,110.6 81.0,98.2 60.9,78.7 35.4,67.0" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 143.0,151.7 162.1,172.1 181.8,192.0 205.6,206.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 118.5,154.3 103.9,178.2 98.5,205.7 88.3,231.8" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 102.6,139.9 74.8,143.0 46.8,143.4 19.6,150.1" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 137.9,101.8 136.9,73.8 145.4,47.1 156.6,21.5" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 140.2,153.2 155.4,176.7 172.2,199.1 187.7,222.4" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polygon points="153.1,128.0 146.0,141.0 136.1,153.0 121.3,148.7 113.2,138.7 108.8,128.0 113.6,117.6 122.5,111.2 134.3,108.6 148.0,113.5" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<polygon points="178.7,128.0 169.4,158.0 138.9,161.6 112.3,176.2 92.8,153.6 92.4,128.0 97.9,106.1 113.6,83.8 142.0,85.0 162.1,103.2" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<circle cx="128" cy="128" r="7" fill="#5d6a70"/>
"""),
    "decals/impact/glass/decal_impact_glass_03": Decal(0.1, 0, "nh", """
<polyline points="128,128 126.2,100.1 117.3,73.5 113.3,45.8 114.5,17.8" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 150.1,110.9 172.6,94.1 196.0,78.8 222.8,70.5" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 132.4,100.4 135.0,72.5 145.8,46.6 165.5,26.8" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 101.6,137.3 80.7,156.0 56.5,170.1 31.9,183.3" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 100.0,128.1 73.1,120.2 48.1,107.8 22.5,96.3" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 116.1,153.3 111.9,181.0 105.0,208.2 96.0,234.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 139.7,102.6 154.3,78.7 174.6,59.4 196.4,41.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 105.3,144.4 81.7,159.5 54.3,165.1 27.4,173.0" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 150.4,111.2 177.0,102.4 202.2,90.2 229.9,86.1" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polygon points="153.9,128.0 143.5,139.3 136.0,152.6 120.8,150.1 108.3,142.3 103.3,128.0 109.8,114.8 120.1,103.6 134.8,107.0 145.2,115.5" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<polygon points="167.7,128.0 160.1,151.3 141.5,169.5 115.9,165.3 97.4,150.2 92.1,128.0 89.4,100.0 111.7,77.9 143.4,80.5 163.2,102.4" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<circle cx="128" cy="128" r="7" fill="#5d6a70"/>
"""),
    "decals/impact/glass/decal_impact_glass_04": Decal(0.1, 0, "nh", """
<polyline points="128,128 115.7,153.2 102.0,177.6 81.2,196.3 65.5,219.5" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 150.2,110.9 176.4,101.2 204.4,102.3 232.4,103.2" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 105.3,144.4 84.1,162.7 62.6,180.6 45.2,202.6" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 108.5,148.1 87.8,166.9 67.8,186.5 53.3,210.5" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 140.6,103.0 148.6,76.2 157.3,49.5 156.4,21.5" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 151.6,143.1 173.2,160.9 194.6,179.0 210.8,201.8" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 155.4,133.6 182.6,140.2 209.9,146.5 237.2,152.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 112.7,151.4 103.1,177.8 86.5,200.3 64.9,218.1" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 154.9,120.2 182.8,121.9 210.4,116.9 238.3,118.6" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polygon points="149.1,128.0 145.9,141.0 133.9,146.2 121.2,149.0 108.6,142.1 106.3,128.0 110.3,115.1 120.0,103.4 135.1,106.1 145.9,115.0" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<polygon points="167.7,128.0 159.0,150.5 141.7,170.1 115.7,166.0 91.5,154.5 84.6,128.0 85.5,97.1 115.2,88.5 144.2,78.1 161.7,103.5" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<circle cx="128" cy="128" r="7" fill="#5d6a70"/>
"""),
    "decals/impact/glass/decal_impact_glass_05": Decal(0.1, 0, "nh", """
<polyline points="128,128 121.0,100.9 121.4,72.9 112.2,46.4 104.2,19.6" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 109.7,149.2 93.5,172.0 76.8,194.5 53.3,209.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 151.4,143.4 176.6,155.7 201.4,168.6 227.0,180.0" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 100.8,121.4 76.1,108.2 56.5,88.1 35.7,69.4" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 135.1,155.1 142.4,182.1 144.7,210.0 153.8,236.5" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 115.7,102.9 107.0,76.2 97.5,49.9 95.4,22.0" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 114.7,103.4 109.1,75.9 98.1,50.2 86.3,24.8" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 100.1,125.6 72.4,121.6 44.5,118.8 19.5,106.3" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 130.6,155.9 134.4,183.6 141.1,210.8 144.0,238.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polygon points="148.5,128.0 146.4,141.4 136.0,152.6 120.8,150.2 113.6,138.5 108.6,128.0 108.9,114.1 120.2,103.9 134.9,106.6 144.2,116.2" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<polygon points="180.3,128.0 159.9,151.2 144.1,177.5 113.4,172.9 90.9,154.9 90.1,128.0 93.8,103.1 113.5,83.4 144.0,78.8 158.1,106.2" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<circle cx="128" cy="128" r="7" fill="#5d6a70"/>
"""),
    "decals/impact/glass/decal_impact_glass_06": Decal(0.1, 0, "nh", """
<polyline points="128,128 153.1,115.6 181.1,113.8 208.5,108.2 236.4,110.5" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 136.0,101.2 135.4,73.2 136.3,45.2 127.2,18.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 114.6,152.6 96.9,174.3 80.0,196.6 59.4,215.6" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 155.7,131.9 182.9,138.7 210.9,138.0 238.6,142.0" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 113.8,152.1 109.2,179.7 110.6,207.7 105.1,235.1" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 148.4,147.2 168.6,166.6 192.3,181.5 209.3,203.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 138.1,154.1 155.4,176.2 175.9,195.1 199.8,209.8" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 148.0,147.6 172.6,161.0 196.4,175.7 221.7,187.7" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polyline points="128,128 126.5,100.0 131.2,72.4 146.1,48.7 154.0,21.9" fill="none" stroke="#eef4f7" stroke-width="2.5" stroke-opacity="0.9"/>
<polygon points="148.4,128.0 142.5,138.6 135.3,150.5 119.8,153.1 111.7,139.9 104.4,128.0 112.2,116.5 121.0,106.3 134.0,109.7 143.4,116.8" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<polygon points="178.6,128.0 157.1,149.1 143.3,175.0 112.2,176.6 91.1,154.8 88.9,128.0 92.1,101.9 116.1,91.3 141.4,86.7 168.2,98.8" fill="none" stroke="#eef4f7" stroke-width="1.5" stroke-opacity="0.7"/>
<circle cx="128" cy="128" r="7" fill="#5d6a70"/>
"""),
    "decals/impact/metal/decal_impact_metal_01": Decal(0.35, 1, "nh", """
<polygon points="176.7,128.0 162.9,138.2 172.7,156.7 161.5,166.6 140.0,154.4 133.5,166.6 123.8,157.5 106.8,174.3 105.3,154.3 91.2,151.6 77.5,142.8 86.0,128.0 102.6,120.5 101.1,110.7 103.9,100.2 106.5,81.0 123.4,96.1 133.3,91.0 142.9,95.3 147.2,105.8 167.5,102.6 169.9,115.7" fill="#b9bec4" fill-opacity="0.85"/>
<polygon points="143.3,128.0 142.2,134.8 139.3,142.2 132.7,148.6 124.9,141.4 115.0,144.4 112.4,135.5 106.2,128.0 114.7,121.6 116.2,113.2 123.9,109.9 132.3,109.0 138.6,114.7 143.9,120.3" fill="#26292c" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="7.2" fill="#000000"/>
"""),
    "decals/impact/metal/decal_impact_metal_02": Decal(0.35, 1, "nh", """
<polygon points="169.3,128.0 156.9,136.5 172.2,156.4 156.5,160.8 146.0,167.4 133.6,166.9 121.5,173.2 117.0,152.2 108.8,150.2 105.4,142.5 92.3,138.5 76.1,128.0 93.6,117.9 98.0,108.7 98.4,93.8 108.4,85.0 122.3,88.2 134.8,80.7 139.3,103.2 159.5,91.6 169.4,101.4 177.3,113.5" fill="#b9bec4" fill-opacity="0.85"/>
<polygon points="148.9,128.0 142.2,134.8 138.1,140.6 131.5,143.2 124.1,145.2 116.1,143.0 108.4,137.4 114.0,128.0 115.2,121.8 116.3,113.3 124.8,113.8 131.5,112.5 139.1,114.1 141.5,121.5" fill="#26292c" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="7.2" fill="#000000"/>
"""),
    "decals/impact/plaster/decal_impact_plaster_01": Decal(0.85, 0, "nh", """
<polygon points="189.6,128.0 184.9,144.7 181.9,162.6 158.4,163.1 145.7,166.8 135.9,182.6 121.1,175.8 100.9,187.3 86.4,176.1 86.5,154.7 86.7,140.1 74.5,128.0 86.3,115.8 89.0,102.9 92.1,86.6 97.6,61.4 120.2,74.0 135.1,78.7 155.0,68.9 163.9,86.6 188.6,89.0 188.2,110.3" fill="#a7a399" fill-opacity="0.85"/>
<polygon points="157.2,128.0 153.3,140.2 140.7,143.9 135.0,158.8 122.8,150.8 108.8,152.1 108.3,137.5 107.5,128.0 105.5,117.2 113.0,109.2 121.4,99.2 134.5,99.6 142.2,110.2 156.3,114.4" fill="#2a2825" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/plaster/decal_impact_plaster_02": Decal(0.85, 0, "nh", """
<polygon points="180.5,128.0 168.1,139.8 178.9,160.7 161.2,166.4 152.1,180.9 139.0,204.2 121.5,173.1 112.3,162.5 76.9,187.0 95.3,149.0 79.2,142.3 79.4,128.0 78.6,113.5 93.8,106.0 86.2,79.7 99.1,64.8 118.8,63.7 138.8,52.9 144.7,91.5 156.2,95.4 191.6,87.1 195.7,108.1" fill="#a7a399" fill-opacity="0.85"/>
<polygon points="148.4,128.0 152.5,139.8 140.8,144.1 133.8,153.5 122.0,154.3 108.0,153.1 104.8,139.2 97.0,128.0 100.3,114.6 113.4,109.7 122.2,102.7 134.4,99.9 144.4,107.4 147.7,118.5" fill="#2a2825" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/plaster/decal_impact_plaster_03": Decal(0.85, 0, "nh", """
<polygon points="198.7,128.0 195.1,147.7 160.6,149.0 174.2,181.3 150.3,176.9 134.5,173.3 117.4,201.9 108.9,169.7 96.6,164.2 85.0,155.7 89.8,139.2 50.8,128.0 72.4,111.7 78.8,96.4 77.1,69.2 100.3,67.3 120.1,73.2 134.0,85.9 156.8,65.0 173.5,75.4 175.7,97.4 196.7,107.8" fill="#a7a399" fill-opacity="0.85"/>
<polygon points="149.0,128.0 154.5,140.8 146.6,151.4 132.9,149.6 122.1,153.9 113.5,146.1 105.5,138.9 107.4,128.0 104.1,116.5 112.1,108.1 121.4,99.3 133.8,102.4 147.7,103.3 148.3,118.2" fill="#2a2825" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="10.4" fill="#000000"/>
"""),
    "decals/impact/plastic/decal_impact_plastic_01": Decal(0.85, 0, "nh", """
<polygon points="164.2,128.0 160.7,137.6 158.9,147.8 146.5,149.3 142.6,160.0 132.5,159.6 124.1,155.1 116.1,154.0 113.7,144.5 99.0,146.7 99.2,136.4 98.8,128.0 89.9,116.8 94.5,106.5 106.9,103.7 115.4,100.4 123.8,98.5 131.0,107.4 142.6,96.1 150.7,101.8 144.8,117.2 163.3,117.6" fill="#4a4a4c" fill-opacity="0.85"/>
<polygon points="138.1,128.0 142.3,134.9 136.7,138.9 131.5,143.5 124.4,143.7 119.1,139.2 115.6,134.0 116.4,128.0 112.9,120.7 119.1,116.8 124.7,113.3 131.4,113.0 135.6,118.5 137.7,123.3" fill="#141415" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="5.4" fill="#000000"/>
"""),
    "decals/impact/plastic/decal_impact_plastic_02": Decal(0.85, 0, "nh", """
<polygon points="150.2,128.0 152.8,135.3 157.4,146.9 153.5,157.5 140.9,156.2 132.7,160.8 123.3,160.4 115.0,156.4 104.9,154.6 99.4,146.4 107.5,134.0 104.7,128.0 108.6,122.3 108.6,115.5 103.3,99.6 111.9,92.7 122.9,92.4 131.6,103.1 137.8,106.5 143.8,109.7 148.8,114.6 157.2,119.4" fill="#4a4a4c" fill-opacity="0.85"/>
<polygon points="143.5,128.0 142.2,134.9 134.5,136.2 131.6,143.7 124.5,143.2 118.8,139.6 114.5,134.5 111.7,128.0 113.3,120.9 118.3,115.8 125.6,117.5 130.6,116.5 134.7,119.6 139.6,122.4" fill="#141415" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="5.4" fill="#000000"/>
"""),
    "decals/impact/plastic/decal_impact_plastic_03": Decal(0.85, 0, "nh", """
<polygon points="168.4,128.0 148.8,134.1 161.2,149.4 140.8,142.8 137.9,149.7 132.4,158.3 123.7,158.1 113.6,159.5 102.2,157.7 95.4,148.9 101.5,135.8 92.9,128.0 91.9,117.4 109.3,116.0 107.9,104.8 113.1,95.5 122.8,91.9 132.2,98.8 141.8,97.8 145.4,107.9 151.5,112.9 160.8,118.4" fill="#4a4a4c" fill-opacity="0.85"/>
<polygon points="140.1,128.0 138.4,133.0 137.6,140.1 131.2,142.0 124.4,143.8 121.6,136.0 117.3,133.1 116.2,128.0 117.0,122.7 117.9,115.3 124.9,114.5 130.6,116.7 134.3,120.1 137.9,123.2" fill="#141415" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="5.4" fill="#000000"/>
"""),
    "decals/impact/wood/decal_impact_wood_01": Decal(0.85, 0, "nh", """
<polygon points="180.9,128.0 197.9,148.5 173.5,157.2 168.0,174.2 155.0,187.2 134.1,170.2 121.3,174.6 99.6,190.3 91.6,170.1 90.7,151.9 71.0,144.7 62.7,128.0 86.6,115.8 81.3,98.0 88.0,81.8 102.8,72.9 122.9,92.3 137.7,60.8 154.8,69.4 154.8,97.0 188.4,89.2 167.7,116.3" fill="#6b4a2b" fill-opacity="0.85"/>
<line x1="128" y1="128" x2="208.3" y2="127.9" stroke="#6b4a2b" stroke-width="5.6" stroke-linecap="round"/>
<line x1="128" y1="128" x2="59.3" y2="82.8" stroke="#6b4a2b" stroke-width="6.8" stroke-linecap="round"/>
<line x1="128" y1="128" x2="201.6" y2="171.5" stroke="#6b4a2b" stroke-width="5.9" stroke-linecap="round"/>
<line x1="128" y1="128" x2="189.9" y2="64.4" stroke="#6b4a2b" stroke-width="3.9" stroke-linecap="round"/>
<line x1="128" y1="128" x2="159.3" y2="213.1" stroke="#6b4a2b" stroke-width="6.4" stroke-linecap="round"/>
<line x1="128" y1="128" x2="188.5" y2="167.3" stroke="#6b4a2b" stroke-width="4.4" stroke-linecap="round"/>
<line x1="128" y1="128" x2="133.4" y2="42.8" stroke="#6b4a2b" stroke-width="4.9" stroke-linecap="round"/>
<polygon points="152.7,128.0 146.3,136.8 143.5,147.5 134.0,154.3 123.0,149.9 110.6,149.8 104.9,139.1 99.7,128.0 104.8,116.8 115.6,112.5 121.5,99.6 133.4,104.5 142.4,110.0 148.6,118.1" fill="#1c120a" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="9.7" fill="#000000"/>
"""),
    "decals/impact/wood/decal_impact_wood_02": Decal(0.85, 0, "nh", """
<polygon points="195.6,128.0 195.3,147.8 184.3,164.2 174.9,182.2 151.1,178.7 134.9,175.7 122.1,168.9 100.2,188.9 97.1,163.7 72.1,163.9 66.1,146.2 85.3,128.0 67.0,110.1 90.6,104.0 86.7,80.3 109.1,86.6 122.4,89.4 136.3,70.1 147.1,86.1 170.0,79.6 168.0,102.3 187.9,110.4" fill="#6b4a2b" fill-opacity="0.85"/>
<line x1="128" y1="128" x2="92.9" y2="72.3" stroke="#6b4a2b" stroke-width="4.4" stroke-linecap="round"/>
<line x1="128" y1="128" x2="187.2" y2="166.4" stroke="#6b4a2b" stroke-width="5.9" stroke-linecap="round"/>
<line x1="128" y1="128" x2="69.7" y2="92.7" stroke="#6b4a2b" stroke-width="6.8" stroke-linecap="round"/>
<line x1="128" y1="128" x2="151.4" y2="224.4" stroke="#6b4a2b" stroke-width="6.1" stroke-linecap="round"/>
<line x1="128" y1="128" x2="101.3" y2="186.6" stroke="#6b4a2b" stroke-width="5.9" stroke-linecap="round"/>
<line x1="128" y1="128" x2="89.2" y2="79.8" stroke="#6b4a2b" stroke-width="5.2" stroke-linecap="round"/>
<line x1="128" y1="128" x2="134.1" y2="46.7" stroke="#6b4a2b" stroke-width="6.7" stroke-linecap="round"/>
<polygon points="157.8,128.0 152.6,139.8 140.3,143.4 133.1,150.5 122.5,152.1 109.5,151.1 109.0,137.2 103.0,128.0 102.4,115.7 111.2,107.0 123.2,107.1 133.2,105.0 140.7,112.1 149.5,117.6" fill="#1c120a" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="9.7" fill="#000000"/>
"""),
    "decals/impact/wood/decal_impact_wood_03": Decal(0.85, 0, "nh", """
<polygon points="171.5,128.0 188.2,145.7 179.6,161.1 174.0,181.0 153.4,183.7 137.7,195.2 120.7,178.6 102.3,184.4 100.0,160.3 80.1,158.8 93.9,138.0 79.3,128.0 89.0,116.5 89.1,103.0 100.5,96.3 102.7,72.6 120.9,78.3 137.0,65.3 157.5,63.4 162.6,88.1 175.4,97.5 163.1,117.7" fill="#6b4a2b" fill-opacity="0.85"/>
<line x1="128" y1="128" x2="56.4" y2="177.4" stroke="#6b4a2b" stroke-width="5.3" stroke-linecap="round"/>
<line x1="128" y1="128" x2="154.7" y2="197.1" stroke="#6b4a2b" stroke-width="3.7" stroke-linecap="round"/>
<line x1="128" y1="128" x2="69.0" y2="116.3" stroke="#6b4a2b" stroke-width="6.6" stroke-linecap="round"/>
<line x1="128" y1="128" x2="161.0" y2="66.9" stroke="#6b4a2b" stroke-width="6.0" stroke-linecap="round"/>
<line x1="128" y1="128" x2="108.3" y2="205.0" stroke="#6b4a2b" stroke-width="6.5" stroke-linecap="round"/>
<line x1="128" y1="128" x2="83.1" y2="46.8" stroke="#6b4a2b" stroke-width="4.4" stroke-linecap="round"/>
<line x1="128" y1="128" x2="169.0" y2="57.0" stroke="#6b4a2b" stroke-width="4.0" stroke-linecap="round"/>
<polygon points="146.4,128.0 147.9,137.6 145.8,150.3 133.7,152.9 122.9,150.4 115.9,143.2 111.3,136.0 105.1,128.0 104.1,116.5 112.9,109.1 122.8,105.4 132.6,107.9 146.3,105.1 154.0,115.5" fill="#1c120a" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="9.7" fill="#000000"/>
"""),
    "decals/impact/wood/decal_impact_wood_04": Decal(0.85, 0, "nh", """
<polygon points="182.4,128.0 165.2,138.9 177.2,159.6 157.6,162.2 150.2,176.6 135.6,180.7 121.8,170.8 108.4,170.8 94.1,167.2 96.0,148.6 74.2,143.8 88.8,128.0 91.5,117.3 98.4,109.0 84.6,77.9 100.5,67.7 119.1,66.4 137.5,61.9 156.0,66.6 154.1,97.8 174.5,98.1 173.5,114.6" fill="#6b4a2b" fill-opacity="0.85"/>
<line x1="128" y1="128" x2="174.7" y2="183.5" stroke="#6b4a2b" stroke-width="6.8" stroke-linecap="round"/>
<line x1="128" y1="128" x2="133.5" y2="195.4" stroke="#6b4a2b" stroke-width="5.0" stroke-linecap="round"/>
<line x1="128" y1="128" x2="67.5" y2="163.1" stroke="#6b4a2b" stroke-width="4.7" stroke-linecap="round"/>
<line x1="128" y1="128" x2="219.0" y2="108.4" stroke="#6b4a2b" stroke-width="4.2" stroke-linecap="round"/>
<line x1="128" y1="128" x2="221.7" y2="135.8" stroke="#6b4a2b" stroke-width="4.1" stroke-linecap="round"/>
<line x1="128" y1="128" x2="40.1" y2="151.5" stroke="#6b4a2b" stroke-width="3.2" stroke-linecap="round"/>
<line x1="128" y1="128" x2="93.2" y2="57.4" stroke="#6b4a2b" stroke-width="3.5" stroke-linecap="round"/>
<polygon points="154.7,128.0 144.8,136.1 140.4,143.5 132.5,147.9 123.4,148.1 116.5,142.4 105.0,139.1 100.1,128.0 106.2,117.5 112.9,109.1 121.8,100.8 132.4,108.8 145.6,106.0 151.4,116.7" fill="#1c120a" fill-opacity="0.9"/>
<circle cx="128" cy="128" r="9.7" fill="#000000"/>
"""),
    "decals/scorchmarks/decal_scorchmark_01": Decal(0.85, 0, "", """
<polygon points="257.8,128.0 233.2,150.4 233.5,175.0 219.9,194.8 204.7,213.2 191.6,238.1 164.1,239.1 141.0,251.8 114.2,259.0 89.3,247.1 63.9,239.0 55.8,208.2 30.1,199.1 16.0,177.8 18.7,151.2 0.5,128.0 9.1,102.7 7.8,74.5 25.7,53.7 46.3,37.2 69.7,27.0 90.7,13.2 114.5,-0.1 141.6,-1.8 163.9,17.5 185.4,28.6 215.5,30.8 230.0,53.9 245.5,75.7 234.1,105.5" fill="#151413" fill-opacity="0.15"/>
<polygon points="213.3,128.0 223.3,148.2 221.7,169.7 200.9,180.9 185.7,192.1 181.2,220.2 154.3,208.8 138.6,228.7 118.1,222.5 99.1,217.0 81.0,209.3 62.8,200.4 46.6,187.1 43.3,165.7 41.6,146.4 36.4,128.0 37.5,108.8 36.6,87.3 43.2,66.4 60.6,53.2 82.1,48.6 96.6,31.3 117.5,28.4 137.4,38.3 156.5,40.3 170.6,54.2 198.2,50.0 197.6,77.4 210.0,91.5 220.7,108.3" fill="#151413" fill-opacity="0.3"/>
<polygon points="194.8,128.0 201.2,143.6 196.6,158.5 191.9,174.5 181.6,187.5 160.1,183.5 151.5,200.3 135.3,197.0 121.0,194.2 107.0,192.6 91.6,191.1 80.7,180.5 65.0,173.8 69.1,154.2 60.7,142.3 50.8,128.0 52.7,112.0 59.3,97.4 70.2,86.0 82.8,77.8 91.5,64.8 107.5,65.0 120.3,54.5 135.4,57.7 152.3,53.3 167.8,59.1 179.1,71.3 193.0,80.8 194.1,98.6 194.1,113.9" fill="#151413" fill-opacity="0.5"/>
<polygon points="169.1,128.0 172.7,137.5 166.5,145.2 165.6,155.3 157.5,160.8 150.8,167.4 140.8,167.3 132.7,173.2 123.0,175.3 113.2,173.6 103.4,170.6 95.3,164.3 89.2,156.2 88.7,145.5 81.8,137.8 85.8,128.0 80.3,117.9 90.2,111.2 93.9,103.2 99.4,96.3 103.0,84.7 112.8,81.2 123.5,84.9 132.5,85.5 143.4,80.7 153.3,84.2 159.6,92.9 167.7,99.1 169.1,109.7 168.3,119.4" fill="#151413" fill-opacity="0.75"/>
"""),
    "decals/scorchmarks/decal_scorchmark_02": Decal(0.85, 0, "", """
<polygon points="259.0,128.0 240.2,151.8 225.7,171.5 226.1,199.3 213.8,223.3 188.5,232.8 162.0,232.7 139.1,233.5 116.0,242.3 88.3,250.3 74.1,221.3 56.2,207.8 21.5,205.4 19.3,176.4 23.6,150.2 18.0,128.0 8.9,102.7 27.8,83.4 28.5,55.7 40.9,31.3 70.3,28.1 95.1,26.8 114.8,2.7 139.6,17.4 163.5,18.8 188.4,23.5 205.9,41.5 234.8,50.4 244.0,76.3 243.4,103.5" fill="#151413" fill-opacity="0.15"/>
<polygon points="232.7,128.0 225.0,148.6 207.7,163.5 200.7,180.8 185.6,192.0 179.5,217.2 158.0,220.3 138.2,225.5 118.0,223.5 95.2,228.9 85.1,202.2 56.4,207.5 55.5,180.7 43.1,165.8 34.7,147.8 22.7,128.0 30.1,107.2 47.7,92.2 59.0,77.9 66.1,59.2 84.7,53.1 95.3,27.4 118.5,37.9 138.0,33.3 155.5,43.4 172.4,51.2 191.5,57.4 204.9,72.1 208.2,92.3 227.7,106.8" fill="#151413" fill-opacity="0.3"/>
<polygon points="205.9,128.0 193.0,141.8 194.2,157.5 190.1,173.1 181.4,187.3 166.1,194.0 152.9,204.7 135.3,197.5 119.9,205.5 105.3,197.8 93.5,187.7 74.5,187.4 74.2,167.1 64.2,156.4 52.1,144.1 57.6,128.0 54.0,112.3 63.7,99.4 64.6,81.9 76.8,71.2 93.1,67.6 107.0,63.5 121.0,61.8 136.2,49.7 151.2,56.7 163.2,67.1 176.4,74.2 190.6,82.5 200.6,95.7 199.8,112.7" fill="#151413" fill-opacity="0.5"/>
<polygon points="172.4,128.0 175.9,138.2 167.7,145.7 161.0,152.0 161.6,165.3 148.6,163.6 142.1,171.5 132.4,170.0 123.0,176.0 112.9,174.6 102.5,172.2 95.0,164.6 92.0,154.2 89.1,145.3 88.1,136.5 77.0,128.0 78.3,117.4 87.7,110.1 88.1,99.0 95.4,91.8 105.3,88.6 114.8,87.2 123.8,87.6 133.3,77.9 143.2,81.3 150.5,89.0 155.9,97.0 162.1,103.2 166.3,110.9 176.6,117.7" fill="#151413" fill-opacity="0.75"/>
"""),
}
