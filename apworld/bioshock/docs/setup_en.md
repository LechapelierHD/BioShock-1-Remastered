# BioShock Remastered - Archipelago setup

## Requirements
- BioShock Remastered (Steam), Windows.
- The AP mod: `dinput8.dll` (from this project's `dist` folder) copied to `...\BioShock Remastered\Build\Final\`.
- This apworld in Archipelago's `custom_worlds` folder.

## Play
1. Generate a seed with your YAML (see the options page).
2. Start the game, load or start a new game.
3. Open **BioShock Remastered Client** from the Archipelago launcher and connect to the server.
4. Pick up items, open containers, use vending machines: each active location sends a check.
   Items from the multiworld are given to you automatically.

## Machine options
`shop_checks`, `shop_price_min`, `shop_price_max`, `shop_inflation` and `progression_in_machines` control how many
checks each machine holds, what they cost and whether they can hold progression items.

## Notes
- Keep the client open while playing: checks are held by the mod until the client acknowledges them.
- Scripted rewards (story weapons/plasmids) are not randomised in this version.
- Level order follows the story.
