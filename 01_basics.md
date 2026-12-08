# Basics

## The game
- BioShock Remastered: Unreal Engine 2.5 "Vengeance", executable `BioshockHD.exe`, **32-bit**.
- The exe is *large address aware*: objects can live above 2 GB.
- Game logic is UnrealScript (packages `ShockGame`, `ShockDesignerClasses`, `Engine`).
- The mod goes in `...\BioShock Remastered\Build\Final\`.

## Principle: a proxy DLL
The game loads `dinput8.dll` (DirectInput). A `dinput8.dll` next to the exe takes priority over the Windows one. It:
1. exports `DirectInput8Create`;
2. loads the real DLL from the system folder;
3. forwards the call;
4. starts its own code along the way.

No game file is modified, and deleting the DLL uninstalls the mod.

Dropped approach: an `xinput1_3.dll` proxy loads, but gives no tick (counter stayed at 0).

## Tools
- C with `zig cc` (used here). MSVC x86 should work, but `__attribute__((thiscall))` would need adapting.
- Cheat Engine, x32dbg or a Python `ReadProcessMemory` script to find offsets.
- WinDbg to read minidumps.

## Build (like `mod_src/build.cmd`)
`dinput8.def`:
```
LIBRARY dinput8.dll
EXPORTS
DirectInput8Create = DirectInput8Create@20
```
```powershell
zig cc -target x86-windows-gnu -shared -O2 -fno-omit-frame-pointer -o dinput8.dll mod.c dinput8.def -lkernel32 -luser32
```

## Suggested order
1. Proxy DLL that writes one log line (the game must still start).
2. DirectInput hook and tick counter.
3. Read GNames and GObjects: print object names.
4. Find the player, read position and money.
5. Write a simple value (money).
6. Call a game function (`GiveItemClass`).
7. Only then touch loot.

Test in game after **every** step. Most problems in this project came from stacking changes without testing.
