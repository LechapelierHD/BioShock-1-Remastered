"""Donne le logo AP au seul objet reserve a Archipelago (CureForCancer) dans sharedlibrary.swf.

Usage : python tools/build_icons.py             construit dist/icons/sharedlibrary.swf
        python tools/build_icons.py --install   construit puis installe (jeu ferme, original sauvegarde)
        python tools/build_icons.py --restore   remet le fichier d'origine
Necessite Pillow.
"""
import shutil
import struct
import subprocess
import sys
from pathlib import Path

from PIL import Image, ImageDraw

from ap_names import install_names, restore_names

ROOT = Path(__file__).resolve().parent.parent
GAME = Path(r"D:\SteamLibrary\steamapps\common\BioShock Remastered\ContentBaked\pc\FlashMovies")
LIVE = GAME / "sharedlibrary.swf"
BACKUP = GAME / "sharedlibrary.swf.original"
LOGO = ROOT / "assets" / "ap_item_icon.webp"
OUT = ROOT / "dist" / "icons"
ATLAS_ID, SIZE, CELL, TEX_TAG, HEADER = 40, 2048, 128, 512, 10
MARKER = "cureforcancer"  # meme classe que ap_marker_class() dans mod_src/bs1live.c


def tags(data, start):
    p = start
    while p + 2 <= len(data):
        h = struct.unpack_from("<H", data, p)[0]
        p += 2
        t, n = h >> 6, h & 63
        if n == 63:
            n = struct.unpack_from("<I", data, p)[0]
            p += 4
        yield t, p, data[p:p + n]
        p += n


class Bits:
    def __init__(self, d, byte):
        self.d, self.p = d, byte * 8

    def u(self, n):
        v = 0
        for _ in range(n):
            v = v * 2 + ((self.d[self.p >> 3] >> (7 - (self.p & 7))) & 1)
            self.p += 1
        return v

    def s(self, n):
        v = self.u(n)
        return v - (1 << n) if n and v >> (n - 1) else v

    def align(self):
        self.p = (self.p + 7) & ~7

    def rect(self):
        self.align()
        n = self.u(5)
        return [self.s(n) for _ in range(4)]  # twips

    def matrix(self):
        self.align()
        sx = sy = 65536
        if self.u(1):
            n = self.u(5)
            sx, sy = self.s(n), self.s(n)
        if self.u(1):
            n = self.u(5)
            self.s(n), self.s(n)
        n = self.u(5)
        tx, ty = self.s(n), self.s(n)
        return sx / 65536, sy / 65536, tx, ty


def parse(swf):
    assert swf[:3] == b"FWS", "SWF compresse ou inconnu"
    start = 8 + (5 + (swf[8] >> 3) * 4 + 7) // 8 + 4
    exports, defs = {}, {}
    for t, off, x in tags(swf, start):
        if t == 56:
            i = 2
            for _ in range(struct.unpack_from("<H", x)[0]):
                cid = struct.unpack_from("<H", x, i)[0]
                end = x.index(0, i + 2)
                exports[x[i + 2:end].decode("latin1").lower()] = cid
                i = end + 1
        elif t in (2, 22, 32, 39, TEX_TAG):
            defs[struct.unpack_from("<H", x)[0]] = (t, off, x)
    return exports, defs


def cells(defs, cid, depth=0):
    """Cases (x, y) de l'atlas utilisees par un symbole."""
    if cid not in defs or depth > 5:
        return set()
    t, _, x = defs[cid]
    found = set()
    if t == 39:
        for tt, _, y in tags(x, 4):
            if tt in (26, 70) and y[0] & 2:
                child = struct.unpack_from("<H", y, 3 if tt == 26 else 4)[0]
                found |= cells(defs, child, depth + 1)
    elif t != TEX_TAG:
        r = Bits(x, 2)
        x0, _, y0, _ = r.rect()
        r.align()
        i = r.p // 8
        count = x[i]
        i += 1
        for _ in range(count):
            if not x[i] & 0x40:
                break
            bitmap = struct.unpack_from("<H", x, i + 1)[0]
            r = Bits(x, i + 3)
            sx, sy, tx, ty = r.matrix()
            i = r.p // 8 + (1 if r.p % 8 else 0)
            if bitmap == ATLAS_ID:
                u, v = (x0 - tx) / sx, (y0 - ty) / sy
                found.add((round(u / CELL) * CELL, round(v / CELL) * CELL))
    return found


def logo_icon():
    im = Image.open(LOGO).convert("RGB")
    mark = (255, 0, 255)
    w, h = im.size
    for corner in ((0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1)):
        ImageDraw.floodfill(im, corner, mark, thresh=30)
    rgba = im.convert("RGBA")
    rgba.putdata([(0, 0, 0, 0) if p[:3] == mark else p for p in rgba.getdata()])
    size = 88  # les logos du jeu laissent une marge dans la case
    rgba = rgba.crop(rgba.getbbox()).resize((size, size), Image.LANCZOS)
    cell = Image.new("RGBA", (CELL, CELL))
    cell.paste(rgba, ((CELL - size) // 2, (CELL - size) // 2))
    return cell


def dxt1_block(px):
    solid = [p[:3] for p in px if p[3] >= 128]
    if not solid:
        return struct.pack("<HHI", 0, 0, 0xFFFFFFFF)
    lum = lambda c: 2 * c[0] + 4 * c[1] + c[2]
    pack = lambda c: (c[0] >> 3) << 11 | (c[1] >> 2) << 5 | c[2] >> 3
    unpack = lambda v: ((v >> 11) * 255 // 31, (v >> 5 & 63) * 255 // 63, (v & 31) * 255 // 31)
    a, b = pack(max(solid, key=lum)), pack(min(solid, key=lum))
    transparent = len(solid) < 16 or a == b
    if (a > b) == transparent:
        a, b = b, a
    ca, cb = unpack(a), unpack(b)
    if transparent:  # a <= b : 3 couleurs + transparent
        pal = [ca, cb, tuple((x + y) // 2 for x, y in zip(ca, cb))]
    else:
        pal = [ca, cb, tuple((2 * x + y) // 3 for x, y in zip(ca, cb)),
               tuple((x + 2 * y) // 3 for x, y in zip(ca, cb))]
    bits = 0
    for i, p in enumerate(px):
        k = 3 if p[3] < 128 else min(range(len(pal)), key=lambda j: sum((p[c] - pal[j][c]) ** 2 for c in range(3)))
        bits |= k << (2 * i)
    return struct.pack("<HHI", a, b, bits)


def free_cell(exports, defs):
    """Case de l'atlas qu'aucun symbole n'utilise (coordonnees repliees : l'atlas se repete)."""
    used = set()
    for cid in exports.values():
        used |= {(x % SIZE, y % SIZE) for x, y in cells(defs, cid)}
    atlas = decode(defs)
    for y in range(SIZE - 512, 0, -CELL):  # translation de la forme limitee a 1574 texels
        for x in range(0, SIZE - 512 + 1, CELL):
            inner = atlas.crop((x + 4, y + 4, x + CELL - 4, y + CELL - 4)).getdata()
            if (x, y) not in used and all(p[3] == 0 or max(p[:3]) < 24 for p in inner):
                return x, y
    sys.exit("aucune case libre dans l'atlas")


def decode(defs):
    _, _, tex = defs[ATLAS_ID]
    return Image.frombytes("RGBA", (SIZE, SIZE), bytes(tex[HEADER:]), "bcn", 1)


def sprite_shape(defs, cid):
    for t, _, y in tags(defs[cid][2], 4):
        if t == 26 and y[0] & 2:
            return struct.unpack_from("<H", y, 3)[0]
    sys.exit("symbole sans forme")


def shape_for_cell(template, shape_id, cx, cy):
    """Copie d'une forme ronde a un seul remplissage, pointee sur la case (cx, cy)."""
    r = Bits(template, 2)
    x0, _, y0, _ = r.rect()
    r.align()
    i = r.p // 8
    assert template[i] == 1 and template[i + 1] & 0x40
    r = Bits(template, i + 4)
    out = bytearray(template)
    struct.pack_into("<H", out, 0, shape_id)
    assert r.u(1) == 1
    n = r.u(5)
    sx = r.s(n)
    r.s(n)
    if r.u(1):
        k = r.u(5)
        r.u(2 * k)
    n = r.u(5)
    for value in (x0 - cx * sx // 65536, y0 - cy * sx // 65536):
        assert -(1 << (n - 1)) <= value < 1 << (n - 1), "translation trop grande"
        for bit in range(n - 1, -1, -1):
            mask = 128 >> (r.p & 7)
            out[r.p >> 3] = out[r.p >> 3] | mask if value >> bit & 1 else out[r.p >> 3] & ~mask
            r.p += 1
    return bytes(out)


def build():
    source = BACKUP if BACKUP.exists() else LIVE
    swf = bytearray(source.read_bytes())
    exports, defs = parse(bytes(swf))
    _, off, tex = defs[ATLAS_ID]
    assert struct.unpack_from("<HHH", tex) == (ATLAS_ID, SIZE, SIZE) and len(tex) == HEADER + SIZE * SIZE // 2
    cx, cy = free_cell(exports, defs)
    # le logo va dans la case libre
    px = list(logo_icon().getdata())
    n = CELL // 4
    for row in range(n):
        line = b"".join(dxt1_block([px[(row * 4 + y) * CELL + col * 4 + x] for y in range(4) for x in range(4)])
                        for col in range(n))
        pos = off + HEADER + ((cy // 4 + row) * (SIZE // 4) + cx // 4) * 8
        swf[pos:pos + n * 8] = line
    # seul l'objet reserve (CureForCancer) pointe sur cette case ; taille de balise inchangee
    shape_id = sprite_shape(defs, exports[MARKER])
    _, shape_off, shape = defs[shape_id]
    model = defs[sprite_shape(defs, exports["medhypo"])][2]
    new = shape_for_cell(model, shape_id, cx, cy)
    assert len(new) <= len(shape)
    swf[shape_off:shape_off + len(shape)] = new.ljust(len(shape), b"\0")
    new_exports, new_defs = parse(bytes(swf))
    assert cells(new_defs, new_exports[MARKER]) == {(cx, cy)}
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / "sharedlibrary.swf").write_bytes(swf)
    decode(new_defs).crop((cx, cy, cx + CELL, cy + CELL)).resize((256, 256)).save(OUT / "apercu.png")
    print(f"icone AP placee dans la case libre ({cx}, {cy}), utilisee par {MARKER} seulement")


def game_running():
    return "bioshockhd.exe" in subprocess.run(["tasklist"], capture_output=True, text=True,
                                              errors="ignore").stdout.lower()


if __name__ == "__main__":
    if "--restore" in sys.argv:
        if game_running():
            sys.exit("Ferme le jeu d'abord.")
        shutil.copy2(BACKUP, LIVE)
        restore_names()
        print("Fichier d'origine remis.")
    else:
        build()
        if "--install" in sys.argv:
            if game_running():
                sys.exit("Ferme le jeu d'abord : rien n'a ete installe.")
            if not BACKUP.exists():
                shutil.copy2(LIVE, BACKUP)
            shutil.copy2(OUT / "sharedlibrary.swf", LIVE)
            install_names()
            print("Installe. Original :", BACKUP)
