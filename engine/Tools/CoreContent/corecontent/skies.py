# No sky here has a sun disc: a scene's directional light is its sun, and a disc in the sky as well is reflected twice.
import math
import numpy as np


def directions(width):
    h = width // 2
    v = (np.arange(h) + 0.5) / h
    u = (np.arange(width) + 0.5) / width
    theta = v[:, None] * math.pi
    phi = (0.5 - u[None, :]) * 2 * math.pi  # azimuth from +X toward +Y: decreasing to the right
    x = np.sin(theta) * np.cos(phi)
    y = np.sin(theta) * np.sin(phi)
    z = np.cos(theta) * np.ones_like(phi)
    return np.stack([x, y, z], axis=-1)


def sun_dir(elevation_deg, azimuth_deg):
    e, a = math.radians(elevation_deg), math.radians(azimuth_deg)
    return np.array([math.cos(e) * math.cos(a), math.cos(e) * math.sin(a), math.sin(e)])


def mix(a, b, t):
    t = np.clip(t, 0, 1)[..., None]
    return np.asarray(a) * (1 - t) + np.asarray(b) * t


def gradient_sky(d, zenith, horizon, ground, ground_horizon=None, sharpness=0.45, ground_falloff=0.15):
    z = d[..., 2]
    up = np.clip(z, 0, 1)
    sky = mix(horizon, zenith, np.power(up, sharpness))
    gh = horizon if ground_horizon is None else ground_horizon
    below = mix(gh, ground, np.clip(-z / ground_falloff, 0, 1))
    return np.where((z >= 0)[..., None], sky, below)


def add_sun(img, d, sdir, disk_radiance, glow_color, glow_power, disk_deg=1.4, glow_width=6.0):
    c = np.clip(d @ sdir, -1, 1)
    ang = np.degrees(np.arccos(c))
    edge = np.clip((disk_deg - ang) / 0.25 + 0.5, 0, 1)
    above = (d[..., 2] > -0.02)[..., None]
    glow = np.exp(-ang / glow_width)[..., None] * np.asarray(glow_color) * glow_power
    halo = np.exp(-ang / 30.0)[..., None] * np.asarray(glow_color) * glow_power * 0.15
    img = img + (glow + halo) * above
    img = img + edge[..., None] * disk_radiance * above
    return img


def smoothstep(a, b, x):
    t = np.clip((x - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def value_noise(x, y, table):
    n = table.shape[0]
    xi, yi = np.floor(x).astype(np.int64), np.floor(y).astype(np.int64)
    fx, fy = x - xi, y - yi
    sx, sy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
    x0, x1, y0, y1 = xi % n, (xi + 1) % n, yi % n, (yi + 1) % n
    top = table[y0, x0] * (1 - sx) + table[y0, x1] * sx
    bottom = table[y1, x0] * (1 - sx) + table[y1, x1] * sx
    return top * (1 - sy) + bottom * sy


def fbm(x, y, seed, octaves=6, gain=0.5):
    total, amp, norm, f = 0.0, 1.0, 0.0, 1.0
    for i in range(octaves):
        table = np.random.default_rng(seed * 101 + i).random((256, 256))
        total = total + amp * value_noise(x * f + i * 17.3, y * f - i * 9.1, table)
        norm += amp
        amp *= gain
        f *= 2.0
    return total / norm


def cloud_layer(d, seed, threshold, scale, softness=0.06, horizon_fade=0.12):
    z = d[..., 2]
    k = scale / (np.maximum(z, 0.0) + 0.3)
    n = fbm(d[..., 0] * k, d[..., 1] * k, seed)
    cover = smoothstep(threshold - softness, threshold + softness, n) * np.clip(z / horizon_fade, 0, 1)
    thick = np.clip((n - threshold) / 0.18, 0, 1)
    return cover, thick


def with_clouds(img, d, cover, thick, lit, shade):
    col = mix(lit, shade, thick)
    return img * (1 - cover[..., None]) + col * cover[..., None]


def soft_box(img, d, center, half_w_deg, half_h_deg, radiance):
    c = center / np.linalg.norm(center)
    up = np.array([0.0, 0.0, 1.0])
    right = np.cross(up, c); right /= np.linalg.norm(right)
    up2 = np.cross(c, right)
    fwd = d @ c
    x = np.degrees(np.arctan2(d @ right, fwd))
    y = np.degrees(np.arctan2(d @ up2, fwd))
    m = (fwd > 0) & (np.abs(x) < half_w_deg) & (np.abs(y) < half_h_deg)
    soft = np.clip(1.0 - np.maximum(np.abs(x) / half_w_deg, np.abs(y) / half_h_deg), 0, 0.15) / 0.15
    return img + (m * soft)[..., None] * np.asarray(radiance)


def day(width, sun=True):
    d = directions(width)
    img = gradient_sky(d, zenith=(0.12, 0.30, 0.72), horizon=(0.50, 0.66, 0.86), ground=(0.04, 0.07, 0.13),
                       ground_horizon=(0.22, 0.34, 0.52), sharpness=0.5, ground_falloff=0.5)
    cover, thick = cloud_layer(d, 11, 0.63, 2.6)
    img = with_clouds(img, d, cover * 0.85, thick, (1.25, 1.27, 1.32), (0.72, 0.76, 0.84))
    if not sun:
        return img
    return add_sun(img, d, sun_dir(52, 35), disk_radiance=np.zeros(3), glow_color=(1.0, 0.95, 0.85), glow_power=0.6)


def sunrise(width):
    # Despite its name, s&box shows skybox_sunrise_01 as a clear day.
    d = directions(width)
    img = gradient_sky(d, zenith=(0.20, 0.48, 1.00), horizon=(1.00, 1.04, 1.06), ground=(0.36, 0.40, 0.46),
                       ground_horizon=(0.85, 0.89, 0.94), sharpness=0.55, ground_falloff=0.5)
    cover, thick = cloud_layer(d, 23, 0.66, 5.0, softness=0.05)
    return with_clouds(img, d, cover * 0.9, thick, (1.45, 1.45, 1.45), (0.78, 0.80, 0.86))


def sunny(width, hazy=False):
    d = directions(width)
    if hazy:
        img = gradient_sky(d, zenith=(0.22, 0.42, 0.80), horizon=(0.78, 0.82, 0.88), ground=(0.10, 0.12, 0.16),
                           ground_horizon=(0.45, 0.50, 0.58), sharpness=0.5, ground_falloff=0.5)
    else:
        img = gradient_sky(d, zenith=(0.10, 0.28, 0.75), horizon=(0.55, 0.70, 0.90), ground=(0.04, 0.07, 0.13),
                           ground_horizon=(0.25, 0.36, 0.52), sharpness=0.45, ground_falloff=0.5)
    cover, thick = cloud_layer(d, 47 if hazy else 53, 0.70, 4.0, softness=0.05)
    img = with_clouds(img, d, cover * 0.85, thick, (1.35, 1.36, 1.40), (0.78, 0.80, 0.86))
    return add_sun(img, d, sun_dir(40, 60), disk_radiance=np.zeros(3), glow_color=(1.0, 0.95, 0.85), glow_power=0.8)


def dark(width):
    d = directions(width)
    s = sun_dir(2, 168)
    img = gradient_sky(d, zenith=(0.40, 0.54, 0.88), horizon=(0.55, 0.56, 0.60), ground=(0.10, 0.10, 0.11),
                       ground_horizon=(0.52, 0.52, 0.55), sharpness=0.6, ground_falloff=0.4)
    toward = np.clip(d @ np.array([s[0], s[1], 0.0]) / max(1e-6, math.hypot(s[0], s[1])), 0, 1)
    low = np.exp(-np.abs(d[..., 2]) / 0.12)
    img = img + (toward ** 10 * low)[..., None] * np.array([1.2, 0.95, 0.7])
    cover, thick = cloud_layer(d, 37, 0.45, 3.2, softness=0.07)
    lit = mix((1.25, 1.30, 1.38), (1.9, 1.5, 1.1), toward ** 12)
    img = with_clouds(img, d, cover * 0.9, thick, lit, (0.88, 0.92, 1.0))
    img = add_sun(img, d, s, disk_radiance=np.zeros(3), glow_color=(1.0, 0.85, 0.65), glow_power=0.6, glow_width=5.0)
    # Its material darkens it by two stops (skybox_dark_01.vmat's exposure biases): this is as bright as s&box shows it after them
    return img * 2.3


def overcast(width, tone=(1.0, 1.0, 1.0), level=1.0):
    d = directions(width)
    t = np.asarray(tone) * level
    img = gradient_sky(d, zenith=t * 0.78, horizon=t * 0.62, ground=t * 0.10, ground_horizon=t * 0.30, sharpness=0.8)
    c = np.clip(d @ sun_dir(45, 20), 0, 1)
    return img + (c ** 6)[..., None] * t * 0.35


def studio(width, warm=False):
    d = directions(width)
    base = np.array([0.20, 0.19, 0.17]) if warm else np.array([0.16, 0.16, 0.17])
    img = gradient_sky(d, zenith=base * 1.4, horizon=base, ground=base * 0.35, ground_horizon=base * 0.6, sharpness=1.0, ground_falloff=0.3)
    key = np.array([7.0, 6.4, 5.6]) if warm else np.array([6.0, 6.0, 6.2])
    img = soft_box(img, d, sun_dir(35, 45), 22, 16, key)
    img = soft_box(img, d, sun_dir(25, -70), 18, 14, key * 0.45)
    img = soft_box(img, d, sun_dir(70, 180), 30, 12, key * 0.30)
    return img


def workshop(width):
    d = directions(width)
    img = gradient_sky(d, zenith=(0.12, 0.10, 0.08), horizon=(0.22, 0.18, 0.14), ground=(0.06, 0.05, 0.045), ground_horizon=(0.12, 0.10, 0.08), sharpness=1.0, ground_falloff=0.3)
    for az in (-150, -90, -30, 30, 90, 150):
        img = soft_box(img, d, sun_dir(60, az), 6, 20, (5.0, 4.6, 3.8))
    img = soft_box(img, d, sun_dir(10, 0), 25, 10, (1.6, 1.8, 2.2))
    return img


def black(width):
    return np.zeros((width // 2, width, 3), dtype=np.float32)
