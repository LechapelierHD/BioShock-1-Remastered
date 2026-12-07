"""Genere une seed reelle par valeur d'option YAML et verifie son effet dans le multidata.

Usage : python tools/test_yaml.py [dossier_de_travail]
Utilise l'Archipelago installe et son custom_worlds/bioshock.apworld. Ne teste pas le jeu lui-meme.
"""
import concurrent.futures, io, json, pathlib, pickle, re, shutil, subprocess, sys, tempfile, zipfile, zlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
AP = pathlib.Path(r"C:\ProgramData\Archipelago")
WORK = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else tempfile.mkdtemp(prefix="bs1yaml_"))
DATA = ROOT / "apworld/bioshock/data"
LOCS = {l["id"]: l for l in json.loads((DATA / "locations.json").read_text("utf-8"))["locations"]}
for _l in [l for l in LOCS.values() if l["className"].startswith(("PlaceableVendingStation", "PlaceableGrowthStation",
                                                          "PlaceablePlasmidEquipStation", "PlaceableCraftingStation"))]:
    for _k in (2, 3):
        _c = _l["id"] + 100000 + (_k - 2) * 10000
        LOCS[_c] = dict(_l, id=_c, path=f"{_l['path']}#{_k}")
RAW = json.loads((DATA / "items.json").read_text("utf-8"))
ITEMS = {i["id"]: i for i in RAW["items"]}
SCOPES = {"key": {"key"}, "key_resources": {"key", "resource"}}
SCOPES["plus_safes"] = SCOPES["key_resources"] | {"safe", "vending"}
SCOPES["plus_containers"] = SCOPES["plus_safes"] | {"container"}
SCOPES["everything"] = SCOPES["plus_containers"] | {"consumable", "machine"}
BITS = ["key", "resource", "safe", "vending", "container", "consumable", "machine", "sister", "corpse"]
KITS = {"none": [], "basic": ["Wrench"], "full": ["Wrench", "Incineration", "Telekinesis", "Research Camera"]}
BASE = dict(progression_balancing="normal", accessibility="full", location_scope="key_resources",
            little_sisters=False, level_keys=False, shop_checks=3, shop_price_min=10, shop_price_max=60, shop_inflation=15, progression_in_machines=True, enemy_corpses=0, container_percentage=100, starting_kit="full", strip_vanilla=True, trap_percentage=0)

CASES = {"defaut": {}}
for s in SCOPES:
    CASES["scope_" + s] = dict(location_scope=s)
CASES.update(conteneurs_30=dict(location_scope="plus_containers", container_percentage=30), conteneurs_0=dict(location_scope="everything", container_percentage=1), sisters=dict(little_sisters=True), shop_1=dict(location_scope="plus_safes", shop_checks=1), corps_1=dict(enemy_corpses=1), corps_10=dict(enemy_corpses=10),
             kit_none=dict(starting_kit="none"), kit_basic=dict(starting_kit="basic"),
             strip_off=dict(strip_vanilla=False), pieges_25=dict(location_scope="everything", trap_percentage=25),
             pieges_50=dict(location_scope="everything", trap_percentage=50),
             balance_off=dict(progression_balancing="disabled"), balance_extreme=dict(progression_balancing="extreme"),
             acces_minimal=dict(accessibility="minimal"),
             cles=dict(level_keys=True), cles_dur=dict(level_keys=True, location_scope="key", starting_kit="none"),
             dur=dict(location_scope="key", starting_kit="none"),
             max=dict(location_scope="everything", little_sisters=True, enemy_corpses=10, trap_percentage=50,
                      starting_kit="none", level_keys=True))


class Stub:
    def __init__(self, *a): self.a = a
    def __setstate__(self, s): self.s = s


class Loader(pickle.Unpickler):
    """N'importe aucune classe : tout devient un Stub."""
    def find_class(self, module, name):
        if module == "builtins" and name in ("set", "frozenset"):
            return getattr(__builtins__, name) if hasattr(__builtins__, name) else __builtins__[name]
        return type(name, (Stub,), {})


def generate(name, opts):
    d = WORK / name
    shutil.rmtree(d, ignore_errors=True)
    (d / "players").mkdir(parents=True)
    (d / "out").mkdir()
    lines = ["name: Test", "game: BioShock", "BioShock:"]
    lines += [f"  {k}: {str(v).lower() if isinstance(v, bool) else v}" for k, v in opts.items()]
    (d / "players/Test.yaml").write_text("\n".join(lines) + "\n", "utf-8")
    r = subprocess.run([str(AP / "ArchipelagoGenerate.exe"), "--player_files_path", str(d / "players"),
                        "--outputpath", str(d / "out"), "--seed", "12345"],
                       input="\n\n", capture_output=True, text=True, errors="replace", cwd=AP, timeout=400)
    zips = list((d / "out").glob("*.zip"))
    if not zips:
        return None, (r.stdout + r.stderr)[-1500:]
    with zipfile.ZipFile(zips[0]) as z:
        raw = z.read(next(n for n in z.namelist() if n.endswith(".archipelago")))
    return Loader(io.BytesIO(zlib.decompress(raw[1:]))).load(), ""


def check(name, over):
    o = dict(BASE, **over)
    md, err = generate(name, o)
    if md is None:
        return name, ["generation impossible : " + err], ""
    bad = []
    sd = md["slot_data"][1]
    placed = md["locations"][1]
    locs = [LOCS[i] for i in placed if i in LOCS]
    tiers = {l["tier"] for l in locs}
    want = set(SCOPES[o["location_scope"]])
    if o["little_sisters"]:
        want.add("sister")
    if o["enemy_corpses"]:
        want.add("corpse")
    if tiers - want:
        bad.append(f"paliers en trop {tiers - want}")
    if want - tiers:
        bad.append(f"paliers vides {want - tiers}")
    sisters = sum(l["tier"] == "sister" for l in locs)
    corpses = sum(l["tier"] == "corpse" for l in locs)
    if sisters != (21 if o["little_sisters"] else 0):
        bad.append(f"sisters={sisters}")
    if corpses != 9 * o["enemy_corpses"]:
        bad.append(f"corps={corpses}")
    mask = sum(1 << BITS.index(t) for t in want)
    if sd["scope_mask"] != mask:
        bad.append(f"scope_mask {sd['scope_mask']} != {mask}")
    if bool(sd["strip_vanilla"]) != o["strip_vanilla"]:
        bad.append("strip_vanilla non transmis")
    pre = [ITEMS[i]["name"] if i in ITEMS else "Access: ?" for i in md["precollected_items"][1]]
    pool = [ITEMS[v[0]] for v in placed.values() if v[0] in ITEMS]
    keys = sum(n.startswith("Access: ") for n in pre), sum(i[0] in range(RAW["id_base"] + 500, RAW["id_base"] + 520) for i in placed.values())
    if keys != ((1, 9) if o["level_keys"] else (0, 0)) or len(sd["access"]) != (10 if o["level_keys"] else 0):
        bad.append(f"cles {keys}")
    pre = [n for n in pre if not n.startswith("Access: ")]
    if sorted(pre) != sorted(KITS[o["starting_kit"]]):
        bad.append(f"kit {pre}")
    if set(pre) & {i["name"] for i in pool}:
        bad.append("objet du kit aussi dans le pool")
    traps = sum(i["category"] == "trap" for i in pool)
    filler = sum(i.get("weight", 0) > 0 or i["category"] == "trap" for i in pool)
    ratio = 100 * traps / max(filler, 1)
    if (o["trap_percentage"] == 0 and traps) or (o["trap_percentage"] and abs(ratio - o["trap_percentage"]) > 7):
        bad.append(f"pieges {ratio:.0f}% au lieu de {o['trap_percentage']}%")
    info = f"checks={len(locs)} sisters={sisters} corps={corpses} pieges={traps} ({ratio:.0f}%) kit={len(pre)}"
    return name, bad, info


def static_checks():
    """Chemin apworld -> client -> DLL."""
    bad = []
    c = (ROOT / "mod_src/bs1live.c").read_text("utf-8", "replace")
    catalog = (ROOT / "bs1client/catalog.json").read_text("utf-8-sig")
    missing = [i for i in LOCS if str(i) not in catalog]
    if missing:
        bad.append(f"{len(missing)} emplacements absents du catalogue client")
    # Les pieges partent sous le nom de leur effet (GamePipe.Grant remplace kind "trap" par cls).
    pipe = (ROOT / "bs1client/GamePipe.cs").read_text("utf-8-sig", "replace")
    if "kind = name;" not in pipe:
        bad.append("le client ne convertit plus les pieges")
    kinds = {i["cls"] if i["kind"] == "trap" else i["kind"] for i in ITEMS.values()}
    for k in sorted(kinds - {"class", "none"}):
        if f'lstrcmpA(kind, "{k}")' not in c:
            bad.append(f"type d'objet '{k}' non gere par le mod")
    print("types d'objets :", sorted(kinds))
    # Palier de chaque classe : identique cote apworld et cote mod (sinon l'option de portee ment).
    table = (ROOT / "mod_src/bs1_tables.h").read_text("utf-8", "replace")
    dll = {m[0]: int(m[1]) for m in re.findall(r'\{\s*"(\w+)"\s*,\s*(\d+)\s*,\s*\w+', table)}
    wrong = {}
    for l in LOCS.values():
        if l["tier"] in ("sister", "corpse"):
            continue
        got = dll.get(l["className"])
        if got != BITS.index(l["tier"]):
            key = (l["className"], l["tier"], None if got is None else BITS[got])
            wrong[key] = wrong.get(key, 0) + 1
    for (cls, ap, mod), n in sorted(wrong.items(), key=str):
        bad.append(f"palier {cls} : apworld={ap} mod={mod} ({n} emplacements)")
    print("classes connues du mod :", len(dll))
    return bad


if __name__ == "__main__":
    fails = 0
    with concurrent.futures.ThreadPoolExecutor(3) as ex:
        for name, bad, info in ex.map(lambda kv: check(*kv), CASES.items()):
            fails += bool(bad)
            print(f"{'ECHEC' if bad else 'OK   '} {name:16} {info} {' | '.join(bad)}", flush=True)
    bad = static_checks()
    fails += bool(bad)
    print("\n".join(bad) or "chemin client/mod : OK")
    print(f"{len(CASES)} generations, {fails} probleme(s). Dossier : {WORK}")
    sys.exit(bool(fails))
