import json
import pkgutil
from collections import defaultdict
from typing import Any, ClassVar, Dict, List, Set

from BaseClasses import Item, ItemClassification, Tutorial
from Options import OptionError
from worlds.AutoWorld import WebWorld, World
from worlds.LauncherComponents import Component, Type, components, launch as launch_component

from .Items import (ALL_ITEMS, ITEMS, REPEATABLE, STARTING_KITS, TRAPS, UNIQUE_POOL, UPGRADES, item_by_name,
                    item_name_to_id)
from .Locations import (ALL_LOCATIONS, BSLocation, LocData, location_name_to_id, location_table, roll_prices,
                        roll_shops, scope_mask)
from .Options import BioShockOptions, bioshock_option_groups, bioshock_option_presets
from .Regions import KEY_REGIONS, MAPS, REGION_ORDER, create_regions
from .Rules import set_rules

WORLD_VERSION: str = json.loads(pkgutil.get_data(__name__, "archipelago.json").decode("utf-8"))["world_version"]


def _group(pairs) -> Dict[str, Set[str]]:
    groups: Dict[str, Set[str]] = defaultdict(set)
    for group, name in pairs:
        groups[group].add(name)
    return dict(groups)


def launch_client(*args: str) -> None:
    from .client import launch
    launch_component(launch, name="BioShockClient", args=args)


components.append(Component(
    "BioShock Remastered Client",
    game_name="BioShock",
    func=launch_client,
    component_type=Type.CLIENT,
    supports_uri=True,
))


class BioShockItem(Item):
    game = "BioShock"


class BioShockWeb(WebWorld):
    theme = "ocean"
    option_groups = bioshock_option_groups
    options_presets = bioshock_option_presets
    tutorials = [Tutorial(
        "Multiworld Setup Guide",
        "Install the mod and client for BioShock Remastered in Archipelago.",
        "English",
        "setup_en.md",
        "setup/en",
        ["Lechapelier"],
    )]


class BioShockWorld(World):
    """BioShock Remastered: every pickup, container, safe and vending machine can be a check.
    Levels open in story order. Goal: defeat Fontaine."""
    game = "BioShock"
    web = BioShockWeb()
    options_dataclass = BioShockOptions
    options: BioShockOptions
    item_name_to_id = item_name_to_id
    location_name_to_id = location_name_to_id
    topology_present = False
    required_client_version = (0, 6, 2)

    item_name_groups: ClassVar[Dict[str, Set[str]]] = _group((i.category, i.name) for i in ITEMS)
    location_name_groups: ClassVar[Dict[str, Set[str]]] = _group(
        [(l.region, l.name) for l in ALL_LOCATIONS] + [(f"tier:{l.tier}", l.name) for l in ALL_LOCATIONS])

    chosen_locations: List[LocData]
    shop_prices: Dict[str, int]

    def create_item(self, name: str) -> BioShockItem:
        d = item_by_name[name]
        return BioShockItem(name, d.classification, d.code, self.player)

    def get_filler_item_name(self) -> str:
        return "Dollars"

    def generate_early(self) -> None:
        locations = location_table(self.options.location_scope.current_key, bool(self.options.little_sisters),
                                   self.options.enemy_corpses.value)
        containers = [l for l in locations if l.tier == "container"]
        keep = round(len(containers) * self.options.container_percentage.value / 100)
        dropped = {l.code for l in containers} - {l.code for l in self.random.sample(containers, keep)}
        self.chosen_locations = roll_shops([l for l in locations if l.code not in dropped],
                                           self.options.shop_checks.value, self.random)
        self.shop_prices = roll_prices(self.chosen_locations, self.options.shop_price_min.value,
                                       self.options.shop_price_max.value, self.random,
                                       self.options.shop_inflation.value, [m for m, _ in MAPS])

    def create_regions(self) -> None:
        regions = create_regions(self, self.chosen_locations)
        boss = regions[REGION_ORDER[-1]]
        ev = BSLocation(self.player, "Defeat Fontaine", None, boss)
        ev.place_locked_item(BioShockItem("Victory", ItemClassification.progression, None, self.player))
        boss.locations.append(ev)

    def create_items(self) -> None:
        kit = list(STARTING_KITS[self.options.starting_kit.current_key])
        pool = []
        for it in UNIQUE_POOL:
            if it.name in kit:
                continue
            pool.append(self.create_item(it.name))
        for name in kit:
            self.multiworld.push_precollected(self.create_item(name))

        if self.options.level_keys:
            self.multiworld.push_precollected(self.create_item(f"Access: {KEY_REGIONS[0]}"))
            pool += [self.create_item(f"Access: {r}") for r in KEY_REGIONS[1:]]

        n_locs = len(self.chosen_locations)
        free = n_locs - len(pool)
        if free < 0:
            raise OptionError(f"BioShock ({self.player_name}): {len(pool)} unique items for {n_locs} locations. "
                              f"Increase location_scope.")
        upgrades = [i.name for i in UPGRADES for _ in range(i.count)]
        upgrades = self.random.sample(upgrades, min(free, len(upgrades)))
        pool += [self.create_item(n) for n in upgrades]
        free -= len(upgrades)
        names = [i.name for i in REPEATABLE]
        weights = [i.weight for i in REPEATABLE]
        for _ in range(free):
            if TRAPS and self.random.randint(1, 100) <= self.options.trap_percentage.value:
                pool.append(self.create_item(self.random.choice(TRAPS)))
            else:
                pool.append(self.create_item(self.random.choices(names, weights)[0]))
        self.multiworld.itempool += pool

    def set_rules(self) -> None:
        set_rules(self)

    def fill_slot_data(self) -> Dict[str, Any]:
        return {
            "world_version": WORLD_VERSION,
            "scope_mask": scope_mask(self.options.location_scope.current_key, bool(self.options.little_sisters),
                                     self.options.enemy_corpses.value),
            "shop_prices": self.shop_prices,
            "strip_vanilla": bool(self.options.strip_vanilla),
            "starting_kit": self.options.starting_kit.current_key,
            "access": {m: item_name_to_id[f"Access: {r}"] for m, r in MAPS if r in KEY_REGIONS}
                      if self.options.level_keys else {},
            "grant": {i.code: [i.kind, i.cls, i.amount] for i in ALL_ITEMS},
        }
