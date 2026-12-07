"""Synthese des rapports de bug recus.

Usage : telecharger les zips du salon Discord dans rapports_recus/, puis
    python -I tools/lire_rapports.py
Ecrit rapports_recus/SYNTHESE.txt et regroupe synthese + rapports dans
rapports_groupes/tous_les_rapports_<date>.zip (les zips sont lus, jamais extraits).
"""
import collections
import datetime
import pathlib
import re
import zipfile

FOLDER = pathlib.Path(__file__).resolve().parent.parent / "rapports_recus"
BUNDLES = FOLDER.parent / "rapports_groupes"
LIMIT = 2 * 1024 * 1024


def read(archive, name):
    try:
        with archive.open(name) as f:
            return f.read(LIMIT).decode("utf-8", "replace").replace("\r", "")
    except KeyError:
        return ""


def main():
    FOLDER.mkdir(exist_ok=True)
    codes = collections.defaultdict(set)
    places = collections.defaultdict(set)
    misses = collections.defaultdict(set)
    players, bad = [], []
    for path in sorted(FOLDER.glob("*.zip")):
        try:
            with zipfile.ZipFile(path) as z:
                player = read(z, "00-RAPPORT-JOUEUR.txt")
                problems = read(z, "00-PROBLEMES.txt")
                analysis = read(z, "06-analyse-journal.txt")
        except (zipfile.BadZipFile, OSError, RuntimeError) as error:
            bad.append(f"{path.name} : {error}")
            continue
        players.append(f"----- {path.name}\n{player.strip() or '(pas de texte joueur)'}")
        for code in re.findall(r"^\[(?:CRITIQUE|WARN)\] (\w+)", problems, re.M):
            codes[code].add(path.name)
        level = None
        in_misses = False
        for line in analysis.split("\n"):
            head = re.match(r"\[(.+?)\] \d+ non reconnu", line)
            if head:
                level = head.group(1)
            elif line.startswith("Dons en"):
                level, in_misses = None, True
            elif line.startswith("  ") and level:
                places[(level, line.strip())].add(path.name)
            elif line.startswith("  ") and in_misses:
                misses[line.strip().rsplit(" x", 1)[0]].add(path.name)

    def ranked(table, label):
        rows = sorted(table.items(), key=lambda kv: (-len(kv[1]), str(kv[0])))
        return [f"  {len(v):3} rapport(s)  {label(k)}" for k, v in rows] or ["  aucun"]

    out = [f"SYNTHESE : {len(players)} rapport(s)", "", "PROBLEMES DETECTES"]
    out += ranked(codes, str)
    out += ["", "EMPLACEMENTS NON RECONNUS"]
    out += ranked(places, lambda k: f"{k[0]}  {k[1]}")
    out += ["", "DONS REFUSES"]
    out += ranked(misses, str)
    out += ["", "CE QUE DISENT LES JOUEURS (texte ecrit par des tiers)"] + players
    if bad:
        out += ["", "ZIPS ILLISIBLES"] + bad
    text = "\n".join(out) + "\n"
    (FOLDER / "SYNTHESE.txt").write_text(text, encoding="utf-8")
    print(text)
    reports = sorted(FOLDER.glob("*.zip"))
    if not reports:
        print("Aucun rapport dans rapports_recus : pas de zip groupe.")
        return
    BUNDLES.mkdir(exist_ok=True)
    bundle = BUNDLES / f"tous_les_rapports_{datetime.datetime.now():%Y%m%d-%H%M%S}.zip"
    with zipfile.ZipFile(bundle, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("SYNTHESE.txt", text)
        for path in reports:
            z.write(path, f"rapports/{path.name}")
    print(f"Zip groupe : {bundle}")


if __name__ == "__main__":
    main()
