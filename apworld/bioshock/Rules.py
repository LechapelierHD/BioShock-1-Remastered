"""Access rules.

Region entrances follow the story. Item requirements (REGION_ITEM_REQS) only matter with starting_kit none/basic;
with the default "full" kit those items are precollected and never block. Progression items are kept off any
location the player could miss for good, so a skipped check can never lock a seed.
"""
from typing import TYPE_CHECKING

from worlds.generic.Rules import add_item_rule, set_rule

from .Locations import SHOP_BASE, SHOP_IDS
from .Regions import CONNECTIONS, KEY_REGIONS

if TYPE_CHECKING:
    from . import BioShockWorld

REGION_ITEM_REQS = {
    "Neptune's Bounty": ["Telekinesis"],
    "Smuggler's Hideout": ["Incineration", "Research Camera"],
}

NO_RETURN_REGIONS = {
    "Lighthouse", "Welcome to Rapture", "Smuggler's Hideout", "Ryan's Quarters",
    "Point Prometheus", "Proving Grounds", "Fontaine Boss Fight",
}
UNSAFE_TIERS = {"corpse"}
UNSAFE_PATH_MARKERS = ("CraftingStation", "WeaponUpgradeStation", "GrowthStation", "#")


def is_machine(code: int) -> bool:
    return code in SHOP_IDS or code in SHOP_BASE


def set_rules(world: "BioShockWorld") -> None:
    player = world.player
    multiworld = world.multiworld

    for source, target in CONNECTIONS:
        entrance = multiworld.get_entrance(f"{source} -> {target}", player)
        required = list(REGION_ITEM_REQS.get(target, []))
        if world.options.level_keys and target in KEY_REGIONS:
            required.append(f"Access: {target}")
        if required:
            set_rule(entrance, lambda state, items=tuple(required): state.has_all(items, player))

    machines_may_hold_progression = bool(world.options.progression_in_machines)
    for loc in world.chosen_locations:
        if machines_may_hold_progression and is_machine(loc.code):
            continue
        if (loc.region in NO_RETURN_REGIONS or loc.tier in UNSAFE_TIERS
                or any(marker in loc.path for marker in UNSAFE_PATH_MARKERS)):
            add_item_rule(multiworld.get_location(loc.name, player), lambda item: not item.advancement)

    multiworld.completion_condition[player] = lambda state: state.has("Victory", player)
