# Written from the published OpenEXR file layout (openexr.com, "OpenEXR File Layout").
import struct, zlib
import numpy as np

ZIP_LINES = 16
# Where each of R, G, B (and A) is among a file's channels, and so also which of ours each stored channel is
STORED = {3: (2, 1, 0), 4: (3, 2, 1, 0)}


def _attr(name, type_, data):
    return name.encode() + b"\0" + type_.encode() + b"\0" + struct.pack("<i", len(data)) + data


def _zip(raw):
    # Interleave even and odd bytes, then delta-encode (the "predictor"), then deflate.
    b = np.frombuffer(raw, dtype=np.uint8)
    t = np.concatenate([b[0::2], b[1::2]])
    d = t.astype(np.int16)
    d[1:] = (t[1:].astype(np.int16) - t[:-1].astype(np.int16) + 128 + 256) & 0xFF
    return zlib.compress(d.astype(np.uint8).tobytes(), 9)


def read(path):
    data = open(path, "rb").read()
    pos = 8
    attrs = {}
    while data[pos] != 0:
        name_end = data.index(b"\0", pos)
        type_end = data.index(b"\0", name_end + 1)
        size = struct.unpack_from("<i", data, type_end + 1)[0]
        attrs[data[pos:name_end].decode()] = data[type_end + 5:type_end + 5 + size]
        pos = type_end + 5 + size
    pos += 1
    assert attrs["compression"] == bytes([3]), "only ZIP"
    x0, y0, x1, y1 = struct.unpack("<iiii", attrs["dataWindow"])
    w, h = x1 - x0 + 1, y1 - y0 + 1
    chunks = (h + ZIP_LINES - 1) // ZIP_LINES
    offsets = struct.unpack_from(f"<{chunks}Q", data, pos)
    c = (len(attrs["channels"]) - 1) // 18  # each a one-letter name, its terminator and 16 bytes
    out = np.zeros((h, w, c), np.float32)
    for off in offsets:
        y, size = struct.unpack_from("<ii", data, off)
        raw = data[off + 8:off + 8 + size]
        lines = min(ZIP_LINES, h - y)
        expect = lines * w * c * 2
        if size < expect:
            d = np.frombuffer(zlib.decompress(raw), np.uint8).astype(np.int32)
            t = (np.cumsum(np.concatenate([[d[0]], d[1:] - 128])) & 0xFF).astype(np.uint8)
            half = len(t) // 2 + len(t) % 2
            b = np.empty_like(t)
            b[0::2], b[1::2] = t[:half], t[half:]
            raw = b.tobytes()
        v = np.frombuffer(raw, "<f2").reshape(lines, c, w)
        out[y:y + lines] = v[:, STORED[c], :].transpose(0, 2, 1)
    return out


def write(path, rgb):
    rgb = np.asarray(rgb, dtype=np.float32)
    h, w, c = rgb.shape
    assert c in (3, 4)
    half = np.clip(rgb, 0, 65504).astype("<f2")

    channels = b""
    for name in ("A", "B", "G", "R")[4 - c:]:  # stored in alphabetical order
        channels += name.encode() + b"\0" + struct.pack("<iBBBBii", 1, 0, 0, 0, 0, 1, 1)
    channels += b"\0"
    box = struct.pack("<iiii", 0, 0, w - 1, h - 1)
    header = b"\x76\x2f\x31\x01" + struct.pack("<i", 2)
    header += _attr("channels", "chlist", channels)
    header += _attr("compression", "compression", bytes([3]))
    header += _attr("dataWindow", "box2i", box)
    header += _attr("displayWindow", "box2i", box)
    header += _attr("lineOrder", "lineOrder", bytes([0]))
    header += _attr("pixelAspectRatio", "float", struct.pack("<f", 1.0))
    header += _attr("screenWindowCenter", "v2f", struct.pack("<ff", 0.0, 0.0))
    header += _attr("screenWindowWidth", "float", struct.pack("<f", 1.0))
    header += b"\0"

    chunks = []
    for y0 in range(0, h, ZIP_LINES):
        block = half[y0:y0 + ZIP_LINES]
        # Per scanline: all of one channel's values, then the next's, in the stored order.
        raw = b"".join(line[:, ch].tobytes() for line in block for ch in STORED[c])
        data = _zip(raw)
        if len(data) >= len(raw):
            data = raw
        chunks.append(struct.pack("<ii", y0, len(data)) + data)

    offset = len(header) + 8 * len(chunks)
    table = b""
    for ch in chunks:
        table += struct.pack("<Q", offset)
        offset += len(ch)
    with open(path, "wb") as f:
        f.write(header + table + b"".join(chunks))
