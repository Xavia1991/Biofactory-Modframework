# Implementation notes

## 0.2.0 regression checks

Run `dotnet run --project tests/Biofactory.Modframework.Tests -c Release` for registry tests. The dependency plan runs independently of game assets. A title preview validates mod references and defers unresolved vanilla references. The world session resolves each batch again with the vanilla catalog and ECS prefabs. Only the world resolution publishes content.

The test plugin in `tests/WorldRegression` intentionally registers invalid mods and moves a vanilla recipe. Use a disposable game copy and a test map. Build with `dotnet build tests/WorldRegression -c Release "-p:GamePath=<game-folder>"`, then add only `WorldRegression.dll` to the test copy's plugins alongside the framework. Open a test map, then reload it. Look for the title preflight, first world and world regression PASS messages from the plugin in the BepInEx log. The release ZIP excludes the test plugin.

The isolated run verified organ replacement aliases and prefab creation, rejection of cyclic research and managed-only production, failed activation and dependent exclusion, and live behavior depending on a vanilla recipe replacement. On reload, the old Compactor lost the moved recipe and both the new producer and explicit additional producer offered it. The existing integration run also passed with Nervennetz 0.1.26 and the startup patcher omitted.

## Verified on the Biofactory Playtest

The framework and Nervennetz built with zero warnings. Their logic checks passed. An isolated game copy ran under Unity 6000.1.10f1 and BepInEx 5.4.23.6.

- Nerve Line kept its existing IDs, appeared in the stock build menu, opened the wiring tool, and restored a saved bladder-to-vent connection.
- A JSON product appeared under the existing bladder tech. A Compactor produced it with test power supplied to the fixture. The custom recipe and its output stock survived reload.
- Two dependent test mods replaced the product recipe in sequence. The undeclared replacement produced a warning. The declared replacement appeared as information, and all three keys resolved to the winner.
- A new tech appeared in the research UI and completed through the Brain. The unlocked tech and a second queued tech survived reload.
- A Compactor variant could be placed, captured and instantiated as a blueprint, and restored from a save.
- The title and pause menus exposed **Mods**. Disabling a pack left the current world active. The save warning identified one disabled and one absent mod, and the next world excluded the disabled pack and its dependents.
- The logic checks covered stable IDs, dependency order, atomic rejection of invalid batches, override warnings, and locale fallback.

## Open compatibility questions

- Additional organ types may keep template-specific item IDs or require their own initialization. The verified variant uses the Compactor. Automatic producers also need a recipe-order strategy if two recipes match the same input.
- The research view uses the stock button controller and default positions for new nodes. Large modded trees may need better automatic layout and a visual check across display sizes.
- Locale fallback is covered by the logic checks. Switching languages while a research view or tooltip stays open warrants more coverage.
- The framework disposes its ECS blobs when the gameplay scene unloads. The tested reload and return-to-title flows work. Additional game modes should verify that their systems do not retain entities across that boundary.

## Later design decisions

- A player-defined order for unrelated mods could supplement the current order by dependency and stable mod ID.
- Package installation, downloads, and updates could become a separate workflow. The in-game manager controls activation for installed mods.
- Mods can preserve numeric IDs after content is renamed. Transforming old inventory or entity state would need a separate migration API.
- Mod requirements are stored alongside the game save. A game-backed metadata field could improve transfer and deletion if the save format exposes an extension point.
- The framework warns about unavailable mods at load and can re-enable installed requirements. Authors own compatibility after their content is removed, updated, or overwritten.
