# Game mechanics

## Levels, in order
| Map | Name | Warp arrival point |
|---|---|---|
| `0-Lighthouse` | Lighthouse | — |
| `1-Welcome` | Welcome to Rapture | — |
| `1-Medical` | Medical Pavilion | `MedicalStart` |
| `2-Fisheries` | Neptune's Bounty | `FromMedicalSwitch` |
| `2-SubBay` | Smuggler's Hideout | `PlayerStart` |
| `3-Arcadia` | Arcadia | `ArcBathyEndPS` |
| `3-Market` | Farmer's Market | `PlayerStart_2` |
| `4-Recreation` | Fort Frolic | `PlayerStart0` |
| `5-Hephaestus` | Hephaestus | `EngBathyStartPS` |
| `5-Ryan` | Ryan's Quarters | — |
| `6-Resi` | Olympus Heights | `PlayerStart_4` |
| `6-Slums` | Apollo Square | `PlayerStart_FromDeck7Bathy` |
| `7-Science` | Point Prometheus | `FromResidential` |
| `7-Gauntlet` | Proving Grounds | — |
| `7-BossFight` | Fontaine | — |

## Ground items (`*Pickup`)
- Picked up = `bDeleteMe` gets set.
- Unloading a level does it too. Rule used: same map, player present for 10 s, and item closer than 400 units (or at most 3 disappearances at once).
- To replace an item: change the `ItemClass` of its specification (here to `Credits`), only if the loot is not rolled yet.

## Containers and corpses
- Three slots (`LootSlots`). Each has a fixed specification (`LootItemSpecification`) or a loot table.
- On opening, the game rolls the loot: `ItemStack` filled and `NumTimesRolled` > 0.
- Taken = the `ItemStack` goes back to 0.
- Change contents **before** the roll, and only a specification whose Outer is the slot itself.

## Enemies
- Classes: `Aggressor` (splicers), `*Protector` (Big Daddies). `SecurityElement` = cameras and turrets.
- The container is at `pawn+0xC3C`; its Outer is the level, not the enemy.
- Dead = health 0.

## Machines
- `Placeable...Station` classes: Vending, Growth (Gatherer's Garden), PlasmidEquip (Gene Bank), Crafting (U-Invent), WeaponUpgrade.
- Vending: replace an entry in the table; "bought" is read at `+0x18`. Reset to 0 to sell again.
- Other machines: watch `NumTimesUsed` (baseline taken after loading). Multiple uses: untested.

## Safes
`SecurityCrate_Safe` and `SecurityCrate_WallSafe`: flag `0x1` = open.

## Little Sisters
Internal name **Gatherer**, 21 in the game. Detection: saved + harvested in `ShockGameInfo`.

## Victory
- `SpawnedAtlas` health at 0 in `7-BossFight`: did not always work.
- Added: opening of the ending video (untested).

## Death and reload
- Health ≤ 0 then > 0 = back after a death.
- New player pointer in the same map = save reloaded.

## Useful classes to give
- Weapons: `PistolPickupItem`, `MachineGunPickupItem`, `ShotgunPickupItem`, `ChemicalThrowerPickupItem`, `CrossbowPickupItem`, `GrenadeLauncherPickupItem`, `ResearchCameraPickupItem`, `WrenchPickupItem`.
- Ammo: `Pistol_Bullet`, `MachineGun_Bullet`, `Shotgun_00Buck`, `Crossbow_Bolt`, `GrenadeLauncher_FragGrenade`, `ChemicalThrower_Kerosene`, `Film`.
- Healing: `MedHypo`, `BioAmmoHypo` (EVE), `bandages`. Tools: `AutoHack`.
- Plasmids and tonics: `ElectricBolt`, `Incineration`, `Telekinesis`... (`*Two`, `*Three` = higher levels).
- Full list: `apworld/bioshock/data/items.json`, plus the `SWAPPABLE` / `STRIP_GEAR` lists in the mod.

## Interface: name and icon
- Icon: atlas in `ContentBaked\pc\FlashMovies\sharedlibrary.swf` (`tools/build_icons.py`).
- Names: `.lbf` language archives (`tools/ap_names.py`).
- Carrier item: `CureForCancer`, a class the game never places.
- Its name changes live by rewriting `FriendlyName` in place, never growing the string.

## Other extracted data
`research/ap_extraction/`: `locations.json`, `items.json`, `scripted_rewards.json`, `scripted_container_items.json`, `regions_logic.md`.
Script-given rewards (`ActionGiveItemsToPlayer`) are **not** intercepted.
