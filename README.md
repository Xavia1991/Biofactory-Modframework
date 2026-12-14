# Biofactory Modframework

Biofactory Modframework is a BepInEx plugin for the Biofactory Playtest on Windows. It provides a shared content registry, JSON content packs and an in-game Mods screen. See the [build and authoring guide](AUTHORING.md) to create a package and try the example product. See the [implementation notes](IMPLEMENTATION-NOTES.md) for runtime verification and open design questions.

Version 0.2.0 adds dependency version ranges, world lifecycle events and validation of the combined content graph. The Mods screen and save warnings use the same availability checks. Vanilla references and prefab compatibility are checked when the game loads its world assets.

The following sections describe the original design and acceptance criteria.

## 1. Build the registry and migrate Nerve Line

- Create a game-independent registry and a BepInEx integration project. Build against a local Biofactory Playtest installation and its BepInEx assemblies. Distribute the framework as its own plugin package.
- Give every mod a stable ID, version, framework compatibility range, and optional dependencies. Provide a C# registration API, starting with items, recipes, and build-menu actions.
- Use qualified keys such as `example.organworks:binding-gel`. Derive stable numeric IDs from the key and content type when an author omits the ID. Support explicit IDs for existing content. Document how authors can preserve IDs when renaming a published key.
- Resolve dependencies before dependents and use a documented, deterministic order among unrelated mods. Validate each content batch before applying it. If two definitions claim the same typed ID, the later definition replaces the earlier one. Log a warning for an undeclared overwrite and show both owners in diagnostics. An explicit `replaces` target marks an intentional replacement. Resolve the winning definitions before populating the game registries so each lookup, menu, and unlock uses the same definition.
- Centralize managed registry insertion, localization, research links, build-menu insertion, and build-action dispatch. Migrate Nervennetz in its own repository. Preserve Nerve Line's item and recipe IDs, its bladder research unlock, and its existing wiring behavior.

**Acceptance** — Nerve Line appears under the existing bladder tech and in the build menu. Selecting it opens wiring, and saving and loading still restores nerve connections. An additional test mod replaces a recipe predictably, with a warning only when the overwrite is undeclared.

## 2. Add JSON products for existing organs

- Version the content schema. A product needs a local key, display name, sprite, producer, required tech, inputs with quantities, and production duration. Default output quantity to one. Generate the item and its production recipe together.
- Accept either English text or a translation map with an English entry. Resolve each field using the selected locale, its base language, then English. Refresh affected UI when the game's language changes.
- Expose a searchable vanilla catalog with copyable item, tech, and organ keys. Start with one verified producer type and a single inventory output. Validate producer compatibility, references, quantities, and sprite paths before registration. Diagnostics should identify the mod, file, and field.
- Publish the winning item and recipe to the managed and per-world ECS registries. Update the producer's recipe list and link the recipe to the tech for both the unlock display and recipe gating. Verify the research completion notification. Provide a targeted way to append unlocks or recipes so several mods can extend the same content.

**Acceptance** — A JSON file and sprite add a product to a vanilla organ. The tech panel previews the product, production becomes available after research, and a save restores the product and recipe selection. Try an already-researched save and confirm the organ's original recipes still work.

## 3. Add the Mods screen and save warnings

- Add a Mods screen to the title menu and pause menu. Show version, dependencies, active state, pending changes, and diagnostics. Show standalone BepInEx plugins with restart-time controls.
- Save the player's selection immediately and apply it before the next world opens. Leave the active world on its current mod set. Allow immediate toggles for behavior with an explicit activation and cleanup lifecycle.
- Record active mod IDs when saving. Before opening a save, warn about missing or disabled mods and let the player continue or go back. Offer to enable installed requirements when straightforward. Keep saves without mod metadata loadable. Mod authors own compatibility after their content is removed or updated.

**Acceptance** — Toggle a pack from the pause menu and verify that the change takes effect in the next world. Open a save with that pack disabled and verify that the warning appears before the game starts restoring the world.

## 4. Add science techs and placeable organs

- Add new techs to the runtime tech tree before save deserialization. Support prerequisites, research cost, unlock lists, and a node in the research UI. Verify research through the Brain, queue persistence, and completion notifications.
- Start organ support with a variant of a verified vanilla organ. Register its build item, recipe, ECS prefab, and variation mapping. Verify placement, copy and blueprint behavior, and save loading before exposing more prefab customization.

**Acceptance** — A sample pack adds a visible tech that can be queued, researched, and restored from a save. It unlocks an organ variant that can be built, copied, and restored with the correct prefab.

## Verification and release

- Test stable ID generation, dependency order, intended and unintended overrides, invalid batches, and locale fallback without starting the game.
- Run the acceptance scenarios against an isolated playtest instance and record the tested build and BepInEx version. Keep game assemblies out of the repository and release package.
- Include a versioned schema, a sample product pack, and installation instructions with the first framework package.

The existing Nervennetz implementation provides the managed registration and custom build-action example. Runtime integration for new science nodes, per-world production data, and new ECS prefab mappings still needs verification against the installed playtest build.
