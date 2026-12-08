# Archipelago part

Not needed for an ordinary mod.

```
AP server  <->  client (C#, bs1client/)  <->  pipe \\.\pipe\Bs2Live  <->  dinput8.dll
```

## Protocol: one JSON line per request, one connection per request
| `op` | Fields | Effect |
|---|---|---|
| `ping` | | is the mod there |
| `poll` / `where` | | map, position, pending checks (24 max), markers |
| `pose` | | position and aim |
| `ack` | `map`, `path` | remove a check from the queue |
| `claim` | `map`, `path` | check already done |
| `grant` | `kind`, `name`, `amount` | `class`, `credits`, `adam`, `eve`, `health_drain`, `eve_drain`, `take`, `none` |
| `cfg` | `scope`, `strip` | active categories, loot replacement |
| `label` | `map`, `path`, `text` | displayed name of a check |
| `price` | `map`, `path`, `cost` | shop price |
| `warp` | `map` | teleport |
| `unlock`, `autosave` | | accepted but disabled in the mod |
| `reset` | | forget the seed state |

## `scope` bits
0 key items, 1 resources, 2 safes, 3 vending machines, 4 containers, 5 consumables, 6 machines, 7 Little Sisters, 8 corpses.

## apworld (`apworld/bioshock/`)
| File | Role |
|---|---|
| `__init__.py` | world, item pool, `slot_data` |
| `Items.py`, `Locations.py` | read `data/*.json` |
| `Options.py` | YAML settings |
| `Regions.py` | one region per map, linear |
| `Rules.py` | Telekinesis for Neptune's Bounty, Incineration + camera for the Hideout; no progression in missable places (except machines, depending on the option) |

Multiple checks per machine: paths `station`, `station#2`, `station#3`. Corpses: `EnemyCorpse_N`. Sisters: `LittleSister_N`.

Tools: `tools/build_data.py` (data and `bs1_tables.h`), `tools/build_apworld.py`, `tools/test_yaml.py`.
