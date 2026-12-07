# AI disclosure - BioShock Remastered for Archipelago

**Was AI used?** Yes, extensively.

**Tools:** Claude Code (Anthropic's Claude models), used as a coding agent in this project's folder.

**What it was used for:**
- Writing and refactoring the apworld (`apworld/bioshock`): options, items, locations, regions, rules, slot data, tests and docs.
- Writing the in-game mod (`mod_src/bs1live.c`, a `dinput8.dll` proxy) and the Windows client launcher (`bs1client`, C#), including the research of memory offsets and object layouts through in-game inspection tools.
- Translating texts and documentation, building patches and running generation tests (`tools/test_yaml.py`).

**How extensively:** most of the code was written by the AI from the developer's instructions.

**Human involvement:** the developer came up with the project and its design (which locations become checks, machine checks, prices, options), playtested it in the game and reported the bugs, and reviewed and understood most of the code written by the AI. The AI wrote the code itself.

**Known limits:** several features are still untested in the actual game, and the apworld unit tests in `test/` have not been run against an Archipelago source tree.
