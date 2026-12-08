# Guide: writing a BioShock 1 Remastered mod by hand

Everything this project learned about the game, organised so you can write your own mod.

| File | Content |
|---|---|
| [01_basics.md](01_basics.md) | Tools, architecture, first mod that builds |
| [02_hooks.md](02_hooks.md) | The hooks used and the threading rules |
| [03_memory.md](03_memory.md) | Engine tables, offsets, game functions |
| [04_mechanics.md](04_mechanics.md) | Pickups, containers, machines, enemies, warp, victory |
| [05_pitfalls.md](05_pitfalls.md) | What crashed and why (read before writing to memory) |
| [06_archipelago.md](06_archipelago.md) | Pipe protocol, apworld, client |
| [game_data/](game_data/) | Addresses, classes, items and locations |
| [example/](example/) | Minimal mod skeleton in C |

## Reliability

- Offsets were read from **one** copy of `BioshockHD.exe` (32-bit). Another build (GOG, Epic, update) may shift them: check them.
- "Confirmed" = seen working in game. "Untested" = only written and compiled.
- `example/` builds with `zig cc` but has not been run in game.
- The full reference is still the real code: `mod_src/bs1live.c`.

## If you publish

Never distribute game files (including modified `.swf` or `.lbf`).
