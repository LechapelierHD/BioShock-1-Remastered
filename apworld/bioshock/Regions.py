"""One region per playable map, in story order (map prefixes 0- to 7-)."""
from typing import Dict, List

from BaseClasses import Region

MAPS: List[tuple] = [
    ("0-Lighthouse", "Lighthouse"),
    ("1-Welcome", "Welcome to Rapture"),
    ("1-Medical", "Medical Pavilion"),
    ("2-Fisheries", "Neptune's Bounty"),
    ("2-SubBay", "Smuggler's Hideout"),
    ("3-Arcadia", "Arcadia"),
    ("3-Market", "Farmer's Market"),
    ("4-Recreation", "Fort Frolic"),
    ("5-Hephaestus", "Hephaestus"),
    ("5-Ryan", "Ryan's Quarters"),
    ("6-Resi", "Olympus Heights"),
    ("6-Slums", "Apollo Square"),
    ("7-Science", "Point Prometheus"),
    ("7-Gauntlet", "Proving Grounds"),
    ("7-BossFight", "Fontaine Boss Fight"),
]
REGION_ORDER: List[str] = [name for _, name in MAPS]
MAP_TO_REGION: Dict[str, str] = {m: n for m, n in MAPS}

KEY_REGIONS: List[str] = [
    "Medical Pavilion", "Neptune's Bounty", "Smuggler's Hideout", "Arcadia", "Farmer's Market", "Fort Frolic",
    "Hephaestus", "Olympus Heights", "Apollo Square", "Point Prometheus",
]

CONNECTIONS = list(zip(REGION_ORDER[:-1], REGION_ORDER[1:]))


def create_regions(world, locations) -> Dict[str, Region]:
    mw, player = world.multiworld, world.player
    regions = {"Menu": Region("Menu", player, mw)}
    for name in REGION_ORDER:
        regions[name] = Region(name, player, mw)
    for loc in locations:
        regions[loc.region].locations.append(loc.make(player, regions[loc.region]))
    for r in regions.values():
        mw.regions.append(r)

    regions["Menu"].connect(regions[REGION_ORDER[0]], "Start")
    for a, b in CONNECTIONS:
        regions[a].connect(regions[b], f"{a} -> {b}")
    return regions
