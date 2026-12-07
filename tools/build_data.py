"""Genere les donnees de l'apworld + les tables C du mod a partir de ap_extraction/.

Usage : python tools/build_data.py
Sorties :
  apworld/bioshock/data/items.json      (items + comment les donner en jeu)
  apworld/bioshock/data/locations.json  (emplacements dedupliques + Little Sisters)
  mod_src/bs1_tables.h                  (classes suivies par le mod : classe -> palier / type d'etat)
"""
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
EXT = ROOT / "ap_extraction"
OUT = ROOT / "apworld" / "bioshock" / "data"
OUT.mkdir(parents=True, exist_ok=True)

old_items = json.loads((EXT / "items.json").read_text(encoding="utf-8"))
old_locs = json.loads((EXT / "locations.json").read_text(encoding="utf-8"))
ID_BASE_ITEMS = old_items["id_base"]
ID_BASE_LOCS = old_locs["id_base"]

# kind : class = ShockPlayer.GiveItemClass(amount, <classe live>) ; credits/adam = ecriture memoire ;
#        trap = effet cote DLL ; none = jamais donne (logique seulement)
WEAPON_CLASS = {
    "Pistol": "PistolPickupItem", "MachineGun": "MachineGunPickupItem", "Shotgun": "ShotgunPickupItem",
    "ChemicalThrower": "ChemicalThrowerPickupItem", "Crossbow": "CrossbowPickupItem",
    "GrenadeLauncher": "GrenadeLauncherPickupItem", "ResearchCamera": "ResearchCameraPickupItem",
    "Wrench": "WrenchPickupItem",
}
# ancien nom interne -> (classe live ShockGame/ShockDesignerClasses, quantite)
FILLER_CLASS = {
    "AutoHackDevicePickup": ("AutoHack", 1),
    "ChompersDentalKeyPickup": ("ChompersDentalKey", 1),
    "MedHypoPickup": ("MedHypo", 1),
    "EVEHypoPickup": ("BioAmmoHypo", 1),
    "BandagesPickup": ("bandages", 1),
    "AntiPersonnelBoltPickup": ("Crossbow_DiseaseBolt", 4),
    "AntiPersonnelBulletPickup": ("Pistol_AntiPersonnel", 8),
    "ArmorPiercingBulletPickup": ("Pistol_ArmorPiercing", 8),
    "ChemicalThrowerAndNapalmPickup": ("ChemicalThrower_Kerosene", 10),
    "ChemicalThrowerPickup": ("ChemicalThrower_Kerosene", 10),
    "CrossbowAndStandardBoltPickup": ("Crossbow_Bolt", 5),
    "FilmPickup": ("Film", 3),
    "FlameChemicalPickup": ("ChemicalThrower_Kerosene", 10),
    "FragGrenadePickup": ("GrenadeLauncher_FragGrenade", 3),
    "FreezeChemicalPickup": ("ChemicalThrower_LiquidNitrogen", 10),
    "GathererPheremoneSamplePickup": ("GathererPheremoneSample", 1),
    "GrenadeLauncherAndFragGrenadesPickup": ("GrenadeLauncher_FragGrenade", 3),
    "GrenadeLauncherPickup": ("GrenadeLauncher_FragGrenade", 3),
    "HighExplosiveBuckshotPickup": ("Shotgun_HighExplosiveBuck", 4),
    "IonicBuckshotPickup": ("Shotgun_IonicBuck", 4),
    "IonicChemicalPickup": ("ChemicalThrower_IonicGel", 10),
    "MachineGunAndStandardBulletPickup": ("MachineGun_Bullet", 30),
    "MachineGunArmorPiercingBulletPickup": ("MachineGun_ArmorPiercingBullet", 30),
    "MachineGunBulletPickup": ("MachineGun_Bullet", 30),
    "MachineGunFrozenBulletPickup": ("MachineGun_FrozenBullet", 30),
    "NitroglycerinPickup": ("Nitroglycerin", 1),
    "PistolAndStandardBulletPickup": ("Pistol_Bullet", 10),
    "ProximityGrenadePickup": ("GrenadeLauncher_StickyGrenade", 3),
    "ResearchCameraAndFilmPickup": ("Film", 3),
    "RocketGrenadePickup": ("GrenadeLauncher_RPG", 2),
    "SingleStandardBoltPickup": ("Crossbow_Bolt", 1),
    "StandardBoltPickup": ("Crossbow_Bolt", 5),
    "StandardBuckshotPickup": ("Shotgun_00Buck", 6),
    "StandardBulletPickup": ("Pistol_Bullet", 10),
    "SuperHeatedBoltPickup": ("Crossbow_SuperHeatedBolt", 4),
    "TrapBoltPickup": ("Crossbow_TrapBolt", 3),
    "AbsinthePickup": ("Absinthe", 1), "BeerPickup": ("Beer", 1), "BrandyPickup": ("brandy", 1),
    "CheapCigarettesPickup": ("cigarettes", 1), "ChipsPickup": ("chips", 1),
    "ChlorophyllPickup": ("ChlorophyllSolutionComponent", 1), "CoffeePickup": ("Coffee", 1),
    "DistilledWaterPickup": ("DistilledWaterComponent", 1), "ExpensiveCigarettesPickup": ("cigarettes", 1),
    "GinPickup": ("Gin", 1), "PowerBarPickup": ("Powerbar", 1), "PowerBarPickup_2": ("Powerbar", 1),
    "ScotchPickup": ("scotch", 1), "Smoking_Pipe": ("pipe", 1), "TwinkiePickup": ("Twinkie", 1),
    "TwinkiePickup_2": ("Twinkie", 1), "VodkaPickup": ("Vodka", 1), "WhiskyPickup": ("Whiskey", 1),
    "WinePickup": ("Wine", 1),
}
# Poids filler explicites (les anciens 'count' sont les comptes vanilla).
EXTRA_WEIGHT = {"Dollars": 160, "ADAM": 90, "EVE Hypo": 110, "First Aid Kit": 110, "Bandages": 70}

items = []
for it in old_items["items"]:
    internal, cat, name = it["internal"], it["category"], it["name"]
    rec = {"name": name, "id": it["id"], "category": cat, "classification": it["classification"],
           "count": it["count"], "cls": internal, "kind": "class", "amount": 1}
    if cat == "weapon":
        rec["cls"] = WEAPON_CLASS[internal]
    elif cat in ("resource", "currency", "ammo", "consumable", "utility", "key_item"):
        if internal == "AdamPickup":
            rec.update(kind="adam", cls="", amount=60)
        elif internal == "Credits":
            rec.update(kind="credits", cls="", amount=80)
        elif internal in FILLER_CLASS:
            rec["cls"], rec["amount"] = FILLER_CLASS[internal]
        else:  # Fuse, Sea Slug : pas de classe donnable -> logique seulement
            rec.update(kind="none", cls="", count=0)
    elif cat == "audio_diary":
        rec.update(kind="none", cls="", count=0)
    elif cat == "trap":
        continue  # anciens pieges non implementables : remplaces ci-dessous
    if name in EXTRA_WEIGHT:
        rec["weight"] = EXTRA_WEIGHT[name]
    items.append(rec)

next_id = max(i["id"] for i in items if i["id"] < ID_BASE_ITEMS + 500) + 1
for nm, cls in (("Health Drain Trap", "health_drain"), ("EVE Drain Trap", "eve_drain")):
    items.append({"name": nm, "id": next_id, "category": "trap", "classification": "trap",
                  "count": 0, "cls": cls, "kind": "trap", "amount": 0})
    next_id += 1

for i in items:
    if i["classification"] == "filler":
        if "weight" not in i:
            i["weight"] = i["count"] if i["kind"] != "none" else 0
    if i["cls"] == "AutoHack":
        i["weight"] = 20  # repetable, classe 'useful' 

# Ameliorations : un item "X Upgrade" par chaine ; la Neme copie recue donne la Neme classe (client).
# Classes ShockDesignerClasses presentes dans les 15 maps (niveaux 2/3) ; sante et EVE max = Freebie ShockGame.
TWO = ["AirBlast", "ElectricBolt", "IcicleAssault", "Incineration", "InsectSwarmPlasmid", "SpringBoardTrap",
       "SummonProtector", "Telekinesis", "AlarmExpert", "ArmoredBody", "AsbestosBody", "BioAmmoPoolBoost",
       "Chemosynthesis", "DeepResearcher", "ElectricBody", "ElectronicsExpert", "ExtendedShutdown",
       "FreezingNimbus", "GeneticHacker", "HackingExpert", "HealthPoolBoost", "HealthyConsumer", "MachineBully",
       "MedHypoOmnisynthesis", "MedicineFriendly", "NearSightedCameras", "Rechargeable", "RecyclingExpert",
       "ShorterAlarm", "SlowFlow", "SneakAttack", "StationExpert", "SuperHeated", "VendingExpert"]
THREE = {"ElectricBolt", "IcicleAssault", "Incineration", "InsectSwarmPlasmid", "BioAmmoPoolBoost",
         "GeneticHacker", "HealthPoolBoost", "MedicineFriendly"}
base_names = {i["cls"].lower(): i["name"] for i in items}
upgrades = []
for base in TWO:
    chain = [base + "Two"] + ([base + "Three"] if base in THREE else [])
    if base == "HealthyConsumer":
        chain = ["HealthyConsumerTwo"]  # HealthyConsumerThree est deja un item a part
    upgrades.append((base_names[base.lower()] + " Upgrade", "|".join(chain), len(chain)))
upgrades += [("Max Health Upgrade", "HealthUpgrade", 4), ("Max EVE Upgrade", "BioAmmoUpgrade", 4)]
for nm, cls, copies in upgrades:
    items.append({"name": nm, "id": next_id, "category": "upgrade", "classification": "useful",
                  "count": copies, "cls": cls, "kind": "class", "amount": 1})
    next_id += 1
assert next_id < ID_BASE_ITEMS + 500

# progression : ce qui conditionne reellement l'avancee (voir apworld/Rules.py)
PROG_CLS = {"ElectricBolt", "Incineration", "Telekinesis", "IcicleAssault", "ResearchCameraPickupItem",
            "ChompersDentalKey"}
for i in items:
    if i["cls"] in PROG_CLS:
        i["classification"] = "progression"

# ---------------------------------------------------------------- locations
locs = old_locs["locations"]
ACTOR_CONTAINERS = {"DeadBodyContainer", "DeadBreadwinnerContainer", "DeadCatContainer",
                    "DeadGathererContainer", "FlowerVaseContainer", "KeyframedDeadBodyContainer"}
sub_parents = {(l["map"], l["path"].rsplit(".", 1)[0]) for l in locs
               if l["className"] == "Container" and "." in l["path"]}
kept, dropped = [], 0
for l in locs:
    if l["tier"] == "container" and l["className"] in ACTOR_CONTAINERS \
            and (l["map"], l["path"]) in sub_parents:
        dropped += 1  # doublon : meme corps deja represente par son sous-objet Container
        continue
    kept.append(l)

# Stations d'amelioration d'armes et U-Invent : 1 check a la premiere utilisation (ShockMachine.NumTimesUsed).
EXTRA_STATIONS = {
    "PlaceableWeaponUpgradeStation": {
        "2-Fisheries": "PlaceableWeaponUpgradeStation",
        "3-Arcadia": "PlaceableWeaponUpgradeStation",
        "3-Market": "WeaponUpgradeStation",
        "4-Recreation": "PlaceableWeaponUpgradeStation WeaponUpgradeStation",
        "5-Hephaestus": "WeaponUpgradeStation WeaponUpgradeStation_2",
        "6-Resi": "PlaceableWeaponUpgradeStation WeaponUpgradeStation_1",
        "6-Slums": "WeaponUpgradeStation",
        "7-Science": "PlaceableWeaponUpgradeStation PlaceableWeaponUpgradeStation_1",
    },
    "PlaceableCraftingStation": {
        "3-Arcadia": "PlaceableCraftingStation CraftingStation CraftingStation_1 CraftingStation_2 CraftingStation_3",
        "3-Market": "PlaceableCraftingStation CraftingStation CraftingStation_1",
        "4-Recreation": "PlaceableCraftingStation CraftingStation CraftingStation_1 CraftingStation_2 CraftingStation_3 CraftingStation_4",
        "5-Hephaestus": "CraftingStation CraftingStation_1 CraftingStation_4",
        "5-Ryan": "CraftingStation_1",
        "6-Resi": "CraftingStation CraftingStation_1",
        "6-Slums": "CraftingStation CraftingStation_1 PlaceableCraftingStation PlaceableCraftingStation_1",
        "7-Gauntlet": "PlaceableCraftingStation PlaceableCraftingStation_1",
        "7-Science": "CraftingStation CraftingStation_1",
    },
}
_region = {l["map"]: l["region"] for l in locs}
_n = 0
for _cls, _maps in EXTRA_STATIONS.items():
    _label = "Weapon Upgrade Station" if "Weapon" in _cls else "U-Invent"
    for _map, _paths in _maps.items():
        for _k, _path in enumerate(_paths.split(), 1):
            kept.append({"map": _map, "region": _region[_map], "path": _path, "className": _cls, "tier": "vending",
                         "name": f"{_region[_map]} - {_label} #{_k}", "id": ID_BASE_LOCS + 3800 + _n})
            _n += 1

# Little Sisters : SpawningManager.MaxLootableGatherers de chaque map (propriete absente = 3, la valeur par
# defaut ; les 0 sont ecrits explicitement). Total 21 = AwardAchievementsManager.NumGatherersInGame.
LITTLE_SISTERS = {"1-Medical": 2, "2-Fisheries": 3, "3-Arcadia": 2, "3-Market": 1, "4-Recreation": 3,
                  "5-Hephaestus": 3, "6-Resi": 2, "6-Slums": 2, "7-Science": 3}
# Les 11 premiers checks publies gardent leur id ; les suivants sont ajoutes a la suite.
FIRST_BATCH = {"2-Fisheries": 2, "3-Arcadia": 2, "3-Market": 1, "4-Recreation": 1, "5-Hephaestus": 1,
               "6-Resi": 2, "6-Slums": 1, "7-Science": 1}
REGION = {l["map"]: l["region"] for l in locs}
order = [(m, k) for m, n in FIRST_BATCH.items() for k in range(1, n + 1)]
order += [(m, k) for m, n in LITTLE_SISTERS.items() for k in range(FIRST_BATCH.get(m, 0) + 1, n + 1)]
ls = [{"map": m, "region": REGION[m], "path": f"LittleSister_{k}", "className": "LittleSister",
       "tier": "sister", "name": f"{REGION[m]} - Little Sister #{k}", "id": ID_BASE_LOCS + 3500 + i}
      for i, (m, k) in enumerate(order)]


# Corps d'ennemis tues : compteur par niveau (comme les Little Sisters), le joueur choisit combien (0-10).
ENEMY_MAPS = list(LITTLE_SISTERS)
ec = [{"map": m, "region": REGION[m], "path": f"EnemyCorpse_{k}", "className": "EnemyCorpse", "tier": "corpse",
       "name": f"{REGION[m]} - Enemy Corpse #{k}", "id": ID_BASE_LOCS + 3600 + i * 10 + k - 1}
      for i, m in enumerate(ENEMY_MAPS) for k in range(1, 11)]


def slim(l):
    return {k: l[k] for k in ("id", "name", "map", "region", "path", "className", "tier")}


(OUT / "items.json").write_text(json.dumps({"id_base": ID_BASE_ITEMS, "items": items}, ensure_ascii=False,
                                            separators=(",", ":")), encoding="utf-8")
(OUT / "locations.json").write_text(
    json.dumps({"id_base": ID_BASE_LOCS, "locations": [slim(l) for l in kept + ls + ec]},
               ensure_ascii=False, separators=(",", ":")), encoding="utf-8")

# ---------------------------------------------------------------- tables C pour le mod
TIER_BIT = {"key": 0, "resource": 1, "safe": 2, "vending": 3, "container": 4, "consumable": 5, "machine": 6,
            "sister": 7, "corpse": 8}
KIND = {"pickup": 0, "container": 1, "animated": 2, "safe": 3, "machine": 4}
cls_rows = {}
for l in kept:
    c, t = l["className"], l["tier"]
    if t in ("key", "resource", "consumable"):
        k = "pickup"
    elif c == "Container":
        k = "container"
    elif c in ACTOR_CONTAINERS:
        k = "animated"
    elif t == "safe":
        k = "safe"
    else:
        k = "machine"
    cls_rows[c] = (TIER_BIT[t], KIND[k])
(ROOT / "mod_src").mkdir(exist_ok=True)
with open(ROOT / "mod_src" / "bs1_tables.h", "w", encoding="utf-8") as f:
    f.write("/* genere par tools/build_data.py - ne pas editer */\n")
    f.write("typedef struct { const char *name; int tier; int kind; } ClsRow;\n")
    f.write("static const ClsRow CLS_TABLE[] = {\n")
    for c, (t, k) in sorted(cls_rows.items()):
        f.write('    {"%s", %d, %d},\n' % (c, t, k))
    f.write("    {0, 0, 0}\n};\n")
    maps = sorted({l["map"] for l in locs})
    f.write("static const char *BS1_MAPS[] = {" + ", ".join('"%s"' % m for m in maps) + ", 0};\n")

print(f"items {len(items)}  locations {len(kept)} (+{dropped} doublons retires) + {len(ls)} Little Sisters")
print("classes suivies :", len(cls_rows))
