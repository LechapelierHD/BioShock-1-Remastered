# Memory: tables, offsets, functions

All RVAs are relative to the `BioshockHD.exe` base.

## Engine tables
| Item | RVA | Detail |
|---|---|---|
| GNames | `0x13904EC` | `{data, num}`; each entry: UTF-16 text at `+16` |
| GObjects | `0x139042C` | `{data, num}`, about 118,000 objects |
| ProcessEvent | `0x736630` | also `vtable[3]` of objects (`ShockPlayer` overrides it) |

Validation: `GObjects[0]` is named `Core`. Beware: `0x10E7390` is a fake GObjects (about 2,000 objects).
Both tables grow and get reallocated: re-read `data` and `num` on every pass.

## UObject
| Field | Offset |
|---|---|
| Index in GObjects | `+0x04` |
| Outer (parent) | `+0x1C` |
| Name (index) | `+0x28` |
| Number (suffix `_N` = Number-1 if ≥ 2) | `+0x2C` |
| Class | `+0x30` |
| UStruct.SuperField | `+0x40` |
| UProperty.Offset / bool mask | `+0x74` / `+0x9C` |
| UClass: default object | `+0x54C` |

**Stable object ID**: map name (root of the Outers) + chain of names below it, e.g. `1-Medical` + `PistolPickup_2` or `TrashCan_0.Container_32`.

## Actors and player
| Field | Offset |
|---|---|
| `Actor.bDeleteMe` | `+0xCC`, bit `0x200` |
| `Actor.Location` (3 floats) | `+0x1D8` |
| `Actor.Rotation` (65536 = 360°) | `+0x1E4` |
| `Actor.Velocity` | `+0x1F0` |
| `Pawn.Health` (float) | `+0x57C` |
| `ShockPawn.MaxHealth` | `+0x774` |
| `ShockPlayer` money / max | `+0xAEC` / `+0xAF0` |
| `ShockPlayer` ADAM (int) | `+0xAF4` |
| `ShockPlayer` EVE / max (float) | `+0xAF8` / `+0xAFC` |
| `ShockAI`: loot container | `+0xC3C` |

Aim comes from the `ShockPlayerController` rotation.

## Loot
| Field | Offset |
|---|---|
| `Container.LootSlots[3]` | `+0x40`, `+0x44`, `+0x48` |
| `Container.NumTimesRolled` | `+0x50` |
| `Container` flags | `+0x54`: `0x1` item taken, `0x2` searched |
| `Pickup.LootSlot` | `+0x564` |
| `LootSlot`: specification / rolled ItemStack | `+0x40` / `+0x44` |
| `LootItemSpecification`: ItemClass | `+0x4C` |
| `LootItemSpecification`: min / max stack | `+0x50` / `+0x54` |
| `ItemStack`: ItemClass / StackSize | `+0x50` / `+0x54` |
| `Item.MaximumStackSize` | `+0x40` |
| `Item.FriendlyName` (FString: data, length, capacity) | `+0x50` |
| `Item.PickedUpEffectEventName` | `+0x74` |

## Machines, safes, misc
| Field | Offset |
|---|---|
| `ShockMachine.NumTimesUsed` | `+0x524` |
| Vending machine: purchase counter | `+0x3A4` (`+0x524` stays 0) |
| Vending machine: `VendingLootTable` | `+0x554`; entries `+0x4C`, count `+0x50` |
| `SecurityCrate` flags | `+0x5F8`: `0x1` unlocked, `0x2` hacked |
| `ShockGameInfo` sisters saved / harvested / total | `+0x6F0` / `+0x6F4` / `+0x6F8` |
| Double vision (drunk), 2 floats | `+0x8C`, `+0x90` |

Vending entry (32 bytes): `+0x00` ItemClass, `+0x04` PickupClass, `+0x08` stack, `+0x0C` cost adjustment, `+0x10` flags, `+0x14` supply (0 = unlimited), `+0x18` purchased, `+0x1C` price.

## Calling a game function
`ProcessEvent(object, UFunction*, params, result)`, **thiscall**, game thread only. Find the `UFunction` in GObjects: class `Function`, right name, right Outer.

| Function | Parameters | Status |
|---|---|---|
| `ShockPlayer.GiveItemClass` | `{int amount, class}` | in use |
| `ShockPlayer.UseUpItem` | `{class, int amount}` | confirmed |
| `LevelInfo.ServerTravel` | `{FString "Map#Start?TRAVEL"}` | confirmed (warp) |
| `ShockPlayer.GetBathysphereManager` | `{FName, return}` | disabled (suspected crash) |
| `BathysphereManager.UnlockDestination` | `{FName map}` | disabled |
| `InventoryManager.GetNumberOfItems` | — | **crashes the game, do not call** |

To find a class to give: an object whose class is `Class` and which has the right name.
