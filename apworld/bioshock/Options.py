from dataclasses import dataclass

from Options import Choice, OptionGroup, PerGameCommonOptions, Range, Toggle


class LocationScope(Choice):
    """Which locations are checks.

    key = weapons, plasmids, tools.
    key_resources = + ADAM, health kits, EVE (default).
    plus_safes = + safes and vending machines.
    plus_containers = + every container and corpse.
    everything = + ground consumables and Gene Banks.
    """
    display_name = "Location Scope"
    option_key = 0
    option_key_resources = 1
    option_plus_safes = 2
    option_plus_containers = 3
    option_everything = 4
    default = 1


class ContainerPercentage(Range):
    """Share of containers and corpses that are checks, rolled for each seed. The others stay vanilla.
    Only applies with location_scope plus_containers or everything. 100 = all of them."""
    display_name = "Container Check Percentage"
    range_start = 0
    range_end = 100
    default = 100


class ShopChecks(Range):
    """Checks per machine (vending machines, Gatherer's Garden, Gene Bank, U-Invent): the seed rolls a number
    between 2 and this value for each one (1 = a single check per machine).
    Only applies with location_scope plus_safes or higher."""
    display_name = "Max Checks per Machine"
    range_start = 1
    range_end = 3
    default = 3


class ShopPriceMin(Range):
    """Minimum price (dollars) of a vending machine check, rolled by the seed for each check."""
    display_name = "Shop Price Minimum"
    range_start = 0
    range_end = 500
    default = 10


class ShopPriceMax(Range):
    """Maximum price (dollars) of a vending machine check. If lower than the minimum, the two are swapped."""
    display_name = "Shop Price Maximum"
    range_start = 0
    range_end = 500
    default = 60


class ShopInflation(Range):
    """Machine economy: percentage price increase per story level.
    0 = same prices everywhere; 20 = +20% per level. The price rolled for a check is multiplied by this
    factor according to the level the machine is in."""
    display_name = "Shop Inflation per Level"
    range_start = 0
    range_end = 100
    default = 15


class ProgressionInMachines(Toggle):
    """Machine checks (vending machines, Gatherer's Garden, Gene Bank, U-Invent, every one of their entries) may
    hold progression items. Turn it off to keep them to filler/useful items only."""
    display_name = "Progression Items in Machines"
    default = True


class LittleSisters(Toggle):
    """Rescuing or harvesting a Little Sister is a check (21 in total)."""
    display_name = "Little Sister Checks"
    default = False


class EnemyCorpses(Range):
    """Checks for searching killed enemies' corpses: number per level (9 levels). 0 = disabled."""
    display_name = "Enemy Corpse Checks per Level"
    range_start = 0
    range_end = 10
    default = 0


class StartingKit(Choice):
    """Precollected items. 'full' avoids any block caused by plasmids/tools the story requires
    (Incinerate!, Telekinesis, Research Camera). Electro Bolt stays vanilla (intro scene). 'none' = everything is shuffled and logic requires them."""
    display_name = "Starting Kit"
    option_none = 0
    option_basic = 1
    option_full = 2
    default = 2


class LevelKeys(Toggle):
    """Each level needs an access key shuffled into the multiworld: until it is received, the client
    sends the player back to the previous level. The Medical Pavilion key is given at the start. Experimental."""
    display_name = "Level Access Keys"


class StripVanilla(Toggle):
    """Ground items (weapons, ammo, health, food) at active locations give 1 dollar instead of
    the original item. Containers, safes, machines, plasmids, keys and quest items stay vanilla."""
    display_name = "Replace Ground Loot"
    default = True


class TrapPercentage(Range):
    """Percentage of filler replaced by traps (Health Drain / EVE Drain)."""
    display_name = "Trap Percentage"
    range_start = 0
    range_end = 50
    default = 0


bioshock_option_groups = [
    OptionGroup("Locations", [LocationScope, ContainerPercentage, ShopChecks, ShopPriceMin, ShopPriceMax, ShopInflation, ProgressionInMachines, LittleSisters, EnemyCorpses, StripVanilla]),
    OptionGroup("Progression", [StartingKit, LevelKeys, TrapPercentage]),
]


bioshock_option_presets = {
    "Short": {"location_scope": "key", "starting_kit": "full", "shop_checks": 1},
    "Standard": {"location_scope": "key_resources"},
    "Everything": {"location_scope": "everything", "little_sisters": True, "enemy_corpses": 3,
                   "container_percentage": 100},
}


@dataclass
class BioShockOptions(PerGameCommonOptions):
    location_scope: LocationScope
    container_percentage: ContainerPercentage
    shop_checks: ShopChecks
    shop_price_min: ShopPriceMin
    shop_price_max: ShopPriceMax
    shop_inflation: ShopInflation
    progression_in_machines: ProgressionInMachines
    little_sisters: LittleSisters
    enemy_corpses: EnemyCorpses
    starting_kit: StartingKit
    strip_vanilla: StripVanilla
    level_keys: LevelKeys
    trap_percentage: TrapPercentage
