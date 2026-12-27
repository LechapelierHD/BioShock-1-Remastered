# BioShock Remastered — Archipelago Randomizer

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

> **Playtest release — under active development.**
> Several features have not been fully validated in-game yet. Back up your saves before playing and expect bugs.

Rediscover Rapture in a new way. This mod turns **BioShock Remastered** into a multiworld randomizer for [Archipelago](https://archipelago.gg).

Searching a container or opening a safe can send an item to you, or to a friend playing a completely different game. When another player finds one of your items, the client delivers it to you while you play. You can play **solo** or in a **multiworld**.

**Goal:** defeat Fontaine (or, optionally, rescue or harvest every Little Sister).

| Resource | Link |
|---|---|
| Options site | https://lechapelierhd.github.io/BioShock1-AP-site/ |
| Synthorium catalog | https://lechapelierhd.github.io/Synthorium-site/worlds.html |
| Releases | https://github.com/LechapelierHD/BioShock-1-Remastered/releases |
| Support | [Discord](https://discord.gg/Vdrd9JvcB2) |

---

## What is randomized

### Items sent through the multiworld
- **Weapons:** Pistol, Machine Gun, Shotgun, Chemical Thrower, Crossbow, Grenade Launcher, Research Camera and weapon mods.
- **Plasmids:** Incinerate!, Telekinesis, Winter Blast, Insect Swarm, Enrage!, Target Dummy, Cyclone Trap and more.
- **Tonics:** physical, combat, engineering and research tonics.
- **Upgrades:** plasmid and tonic slots, plasmid and tonic upgrades, max health and max EVE.
- **Supplies:** ADAM, first aid kits, EVE hypos, dollars, ammunition and consumables.
- **Traps (optional):** Health Drain, EVE Drain, Teleport, Weapon Jam and Inverted Keys.
- **Level access keys (optional):** one key per level, shuffled into the multiworld.

The story is not rewritten. The game still hands you what it needs you to have; Electro Bolt, for example, stays in the intro scene.

### Locations (checks)
Depending on the **Location Scope** you choose:

| Scope | Adds |
|---|---|
| Key items | Weapons, plasmids and tools |
| Resources | ADAM, first aid kits and EVE hypos |
| Safes and vending machines | Safes, vending machines and similar stations |
| Containers | Trash cans, crates, suitcases, many corpses and more |
| Everything | Consumables on the ground and extra stations such as Gene Banks |

Optional extras:
- **Little Sisters:** rescuing or harvesting one counts as a check.
- **Enemy corpses (experimental):** up to 10 checks per level for searching enemies you killed.

Not every object in the game is a check.

---

## Options

- **Location Scope:** from key items only to a long exploration run.
- **Container Check Percentage:** how many containers are active.
- **Max Checks per Machine, Shop Price Minimum / Maximum, Shop Inflation per Level:** how vending machines and stations behave as checks.
- **Progression Items in Machines:** allow or forbid progression items in machines.
- **Starting Kit:**
  - *None:* no starting items.
  - *Basic:* the Wrench.
  - *Full:* Wrench, Incinerate!, Telekinesis and Research Camera.
- **Level Access Keys (experimental):** each level needs its key. Until you have it, the client sends you back to the previous level. The Medical Pavilion key is given at the start.
- **Replace Ground Loot:** weapons, ammo, health items and food lying on the ground at active locations give 1 dollar instead.
- **Trap Percentage:** replace 0 to 50 % of the filler items with traps.
- **Goal, Little Sister Checks, Enemy Corpse Checks per Level.**

Presets: **Short**, **Standard** and **Everything**.

Without Level Access Keys, levels are played in the normal story order.

---

## Warnings

- Some levels cannot be revisited. Collect what you can before moving on.
- The generator keeps progression items out of levels with no return and off enemy corpses.
- This is a playtest: you may meet soft-locks, crashes or minor bugs.

## Support and bug reports

Join the [Discord server](https://discord.gg/Vdrd9JvcB2) and open a support ticket. Please include:
- your **Archipelago seed**;
- your **YAML configuration file**;
- any **error logs** produced by the launcher (`BioShock.AP.Launcher`).

---

## License and credits

Released under the [MIT License](LICENSE).

*Parts of this project were generated with AI assistance, then reviewed, analyzed, tested and corrected by a human. See [AI_DISCLOSURE.md](AI_DISCLOSURE.md).*
