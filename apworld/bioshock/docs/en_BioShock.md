# BioShock Remastered

## Where is the options page?

The [player options page](../player-options) contains every option needed to configure and export a YAML file.

## What does randomization do to this game?

Items that the game normally hands out at fixed places (weapons, plasmids, tonics, tools, upgrades, keys) are
shuffled into the multiworld. Each active location sends a check when you collect it; the item that belongs to
that location is then delivered by Archipelago, to you or to another player.

Which locations are checks depends on `location_scope`: key items only, then resources (ADAM, health kits, EVE),
then safes and vending machines, then every container and corpse, then ground consumables and Gene Banks.
Little Sisters and enemy corpses can be added as extra checks.

## What is the goal?

Defeat Fontaine.

## Which items and locations can be shuffled?

- Items: weapons, plasmids, gene tonics, tools and upgrades, plus filler (dollars, ADAM, EVE, health) and optional
  traps (Health Drain, EVE Drain). Optionally, one access key per level.
- Locations: pickups, containers, safes, vending machines, Gatherer's Garden, Gene Banks, U-Invent, Little Sisters
  and enemy corpses, depending on the options.

## Vending machines

Every machine holds between 2 and `shop_checks` checks, bought one after another. Each check has a price rolled by
the seed (`shop_price_min` to `shop_price_max`), multiplied by `shop_inflation` percent per story level.
Machine checks may hold progression items when `progression_in_machines` is on.

## What does another world's item look like in BioShock?

Archipelago items found in a container or machine appear as a single placeholder item with an Archipelago icon and
the name of the item and its recipient. The mod removes the placeholder from your inventory after pickup; the real
item arrives through the multiworld.

## When the player receives an item, what happens?

The client gives it to you in game right away (weapon, plasmid, tonic, ADAM, EVE, dollars and so on). Traps
apply their effect instead.

## Notes

- Windows only. A copy of BioShock Remastered is required; nothing from the game is distributed with this world.
- Scripted story rewards are not randomised in this version.

## AI disclosure

AI (Claude Code) was used extensively to write this apworld, the in-game mod and the client, under the developer's direction. See `AI_DISCLOSURE.md` in the project repository for details.
