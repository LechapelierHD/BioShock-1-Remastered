# Hooks

A hook = replace a function pointer in a table, then call the original. `VirtualProtect` is enough, no library (see `patch_slot` in `bs1live.c`).

| Hook | Where | Purpose |
|---|---|---|
| `DirectInput8Create` | proxy DLL export | mod entry point |
| `IDirectInput8::CreateDevice` | vtable index **3** | catch input devices |
| `IDirectInputDevice8::GetDeviceState` | vtable index **9** | tick on the game thread |
| `IDirectInputDevice8::GetDeviceData` | vtable index **10** | same |
| `_BinkDoFrame@4` | exe IAT (`bink2w32.dll`) | skip a video with F10 |
| `_BinkOpen@8` | exe IAT | detect the ending video |

There is **no** hook on UnrealScript functions: detection works by watching memory.

## Threads
- **walker** (yours, every 1.5 s): walks GObjects and lists interesting objects. Almost read-only; current exceptions: repairing invalid slots and removing the drunk effect.
- **game thread** (via the tick): grants, `ProcessEvent` calls, loot changes.
- **pipe** (yours): talks to the external program and queues requests.

A `CRITICAL_SECTION` protects shared data. In the tick, use `TryEnterCriticalSection` so the game never blocks.

## Tick guards
- Game window active and scan successful.
- A flag prevents re-entry.
- The player must exist for **more than 3 s** before any action (10 s before counting a pickup).
- One grant every 100 ms.

## Bink videos
- Handle: `+0x08` frame count, `+0x0C` current frame. `_BinkGoto@12` jumps to the end.
- End of game: opening a file containing `savedgatherers` or `harvestedgatherers` (untested).

## Crash recorder
`AddVectoredExceptionHandler` + `MiniDumpWriteDump` (`dbghelp.dll`): faulting address, registers and stack in the log, full minidump on the first crash. Add it early: it found the cause of the worst bug.
