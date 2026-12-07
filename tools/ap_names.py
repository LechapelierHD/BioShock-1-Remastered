"""Nom affiche pour l'objet reserve Archipelago : section [CureForCancer] dans les archives de langue (.lbf).

Appele par build_icons.py --install / --restore.
"""
import shutil
import struct
from pathlib import Path

LANG_DIR = Path(r"D:\SteamLibrary\steamapps\common\BioShock Remastered\ContentBaked\pc")
NAMES = {"int": ("Archipelago Item", "An item for the Archipelago multiworld."),
         "fra": ("Objet Archipelago", "Un objet pour le multimonde Archipelago."),
         "deu": ("Archipelago-Objekt", "Ein Objekt der Archipelago-Multiwelt."),
         "esp": ("Objeto Archipelago", "Un objeto del multimundo Archipelago."),
         "ita": ("Oggetto Archipelago", "Un oggetto del multimondo Archipelago.")}


def lbf_read(data):
    """Archive : [longueur compacte][nom UTF-16][taille u32][contenu], repete jusqu'a la fin."""
    out, p = [], 0
    while p < len(data):
        start, c = p, data[p]
        p += 1
        n = c & 63
        if c & 64:
            shift = 6
            while True:
                c = data[p]
                p += 1
                n |= (c & 127) << shift
                shift += 7
                if not c & 128:
                    break
        name = data[p:p + 2 * n].decode("utf-16le").rstrip("\0")
        p += 2 * n
        head = data[start:p]
        size = struct.unpack_from("<I", data, p)[0]
        out.append([head, name, data[p + 4:p + 4 + size]])
        p += 4 + size
    assert p == len(data), "archive de langue inconnue"
    return out


def lbf_write(entries):
    return b"".join(h + struct.pack("<I", len(d)) + d for h, _, d in entries)


def add_name(data, lang):
    entries = lbf_read(data)
    assert lbf_write(entries) == data
    title, text = NAMES[lang]
    section = "\r\n".join(["", "[CureForCancer]", f'FriendlyName="{title.ljust(63)}"', f'Description="{text}"', ""])
    wanted = f"ShockDesignerClasses.{lang}"
    for e in entries:
        if e[1].lower() == wanted.lower():
            e[2] += section.encode("utf-16-le" if e[2][:2] == b"\xff\xfe" else "latin1")
            break
    else:  # l'anglais n'a pas ce fichier : on l'ajoute
        name = wanted + "\0"
        assert len(name) < 64
        entries.append([bytes([len(name)]) + name.encode("utf-16le"), wanted, section.lstrip().encode("latin1")])
    return lbf_write(entries)


def language_files():
    return [(lang, LANG_DIR / f"Localized{lang}.lbf") for lang in NAMES if (LANG_DIR / f"Localized{lang}.lbf").exists()]


def install_names():
    for lang, live in language_files():
        backup = live.with_name(live.name + ".original")
        if not backup.exists():
            shutil.copy2(live, backup)
        live.write_bytes(add_name(backup.read_bytes(), lang))
        print("nom installe :", live.name)


def restore_names():
    for _, live in language_files():
        backup = live.with_name(live.name + ".original")
        if backup.exists():
            shutil.copy2(backup, live)


if __name__ == "__main__":
    # Verification sans rien ecrire dans le jeu.
    for lang, live in language_files():
        backup = live.with_name(live.name + ".original")
        source = (backup if backup.exists() else live).read_bytes()
        new = lbf_read(add_name(source, lang))
        print(lang, "OK", len(lbf_read(source)), "->", len(new), "fichiers")
