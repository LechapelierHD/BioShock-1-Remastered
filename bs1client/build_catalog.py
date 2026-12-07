import json
from collections import OrderedDict
from pathlib import Path

base = Path(__file__).resolve().parents[1]
locs = json.loads((base / "apworld/bioshock/data/locations.json").read_text(encoding="utf-8"))
items = json.loads((base / "apworld/bioshock/data/items.json").read_text(encoding="utf-8"))
regions = list(OrderedDict.fromkeys(l["region"] for l in locs["locations"]))
catalog = {
    "game": "BioShock",
    "goal": "Defeat Fontaine",
    "regions": regions,
    "locations": [
        {
            "id": l["id"],
            "name": l["name"],
            "region": l["region"],
            "map": l["map"],
            "path": l["path"],
        }
        for l in locs["locations"]
    ],
    "items": [
        {
            "id": i["id"],
            "name": i["name"],
            "kind": i.get("category") or i.get("kind") or "filler",
        }
        for i in items["items"]
    ],
}
# articles supplementaires des distributeurs (meme calcul que Locations.py)
shops = {l["id"] for l in locs["locations"] if l["className"].startswith("PlaceableVendingStation")}
for l in list(catalog["locations"]):
    if l["id"] in shops:
        for k in (2, 3):
            catalog["locations"].append(dict(l, id=l["id"] + 100000 + (k - 2) * 10000,
                                             name=f"{l['name']} (item {k})", path=f"{l['path']}#{k}"))
access_base = items["id_base"] + 500
order = [
    "Welcome to Rapture",
    "Medical Pavilion",
    "Neptune's Bounty",
    "Smuggler's Hideout",
    "Arcadia",
    "Farmer's Market",
    "Fort Frolic",
    "Hephaestus",
    "Ryan's Quarters",
    "Olympus Heights",
    "Apollo Square",
    "Point Prometheus",
    "Proving Grounds",
    "Fontaine Boss Fight",
]
for n, name in enumerate(order):
    catalog["items"].append({"id": access_base + n, "name": f"Access: {name}", "kind": "access"})
out = Path(__file__).resolve().parent / "catalog.json"
out.write_text(json.dumps(catalog, ensure_ascii=False, indent=2), encoding="utf-8")
print("locations", len(catalog["locations"]), "items", len(catalog["items"]), "bytes", out.stat().st_size)
