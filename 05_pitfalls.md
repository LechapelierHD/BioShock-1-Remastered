# Pitfalls

## Crashes
| Action | Result | What to do |
|---|---|---|
| Pointing a slot at another slot's specification | the save keeps a bad pointer, crash on opening (**proven cause**) | only change the slot's own specification |
| Calling `GetNumberOfItems` through `ProcessEvent` | crash | do not call it |
| Auto-save (console command or simulated F8) | crash | disabled |
| Writing into an enemy `ItemStack` | suspected | avoid |
| Unlocking the bathysphere on load | suspected | disabled |
| Writing right after a load | suspected | wait 3 s |

## Game bugs
| Symptom | Cause | Fix |
|---|---|---|
| Ground item cannot be picked up | `Pickup.LootSlot = NULL` | change the class, never set NULL |
| Same with a full wallet | the replacement dollar is refused | raise `MaxCredits` by 1 |
| "You cannot carry any more" | `MaximumStackSize` reached | raise the limit or remove with `UseUpItem` |
| Enzyme quest blocked | quest item replaced | exclude `EnzymeSample`, `DistilledWater`, `Chlorophyll` |
| Nothing detected after a level change | addresses > 2 GB rejected | accept up to `0xFFFEFFFF` |
| Wrong names after a level change | GNames slots and addresses reused | revalidate caches |
| False events on arrival | counters read during loading | take the baseline afterwards |
| External program goes silent | an invalid float broke the JSON | clamp floats |

## Never touch
Wrench, research camera, story plasmids, keys and quest items. The opening Electro Bolt is part of a scripted scene.

## Installation
A launcher that copies its own DLL back may overwrite yours: compare hashes before drawing conclusions from a test.
