# Build, install, and author content

Build a ZIP from this repository with PowerShell 7 and the .NET 10 SDK. Pass the directory that contains `Biofactory.exe` and an installed BepInEx 5 distribution.

```powershell
pwsh -NoProfile -File ./Build.ps1 -GamePath '<game-folder>' -Package
```

The archive is written under `artifacts`. Exit the game and extract the ZIP into the game directory. Open **Mods** from the title or pause menu. Framework mods can also be installed using the existing Nervennetz ZIP installer.

A JSON pack lives in `BepInEx/plugins/BiofactoryModframework/packs/<pack-folder>`. Include a manifest with schema version 1 and list the content files relative to the pack folder. The [example pack](examples/product-pack/) shows a product with an English name and a German translation. The [manifest schema](schema/manifest-v1.schema.json) and the [content schema](schema/content-v1.schema.json) describe the accepted fields.

Content is referenced by type and qualified key. Within a mod, a local key refers to that mod's content. Cross-mod references use `mod-id:local-key`. When referencing another mod, declare it as a dependency so its definitions resolve first. Keep a published key or numeric ID stable across versions. Use `replaces` for recipes or techs, and `replacesRecipe` or `replacesItem` for the assets generated as a pair. The Mods screen shows the winning registration and any undeclared overwrite.

The vanilla catalog is populated when the first world opens. It provides copyable item, recipe, and tech keys. Organ references use their item keys.

C# plugins load after `biofactory.modframework` by declaring a BepInEx dependency. Call `ModFramework.RegisterMod` from the plugin's `Awake`. Use `ActivateWorldBehavior` to install or dispose world-scoped behavior. A behavior-only mod can use `ActivateLiveBehavior` for immediate toggles.

Use `RegisterOptionalWorldBehavior` for an independently removable world feature, such as a UI enhancement. The framework attempts it after required world behavior starts. If activation throws, the framework calls its cleanup with `false`, records a warning, and keeps the mod active. Cleanup must handle partial activation.

Copy the `.modframework.json` companion file when transferring a save if you want to preserve its mod requirements warning.

## Dependencies and activation in 0.2.0

Declare required mod IDs in `dependencies`. For a version constraint, add a matching entry in `dependencyVersions`. The minimum is inclusive and the maximum is exclusive.

```json
{
  "dependencies": ["example.organworks"],
  "dependencyVersions": {
    "example.organworks": { "min": "0.1.0", "maxExclusive": "1.0.0" }
  }
}
```

In C#, call `manifest.RequireVersion("example.organworks", new Version(0, 1, 0), new Version(1, 0, 0))` before registration. The framework checks dependencies in order and excludes dependents of failed mods. Diagnostics include a `Code` such as `dependency-version`, `invalid-content` or `activation`.

Use `mod.RegisterBehavior(ActivationMode.World, callback)` for a world feature or `ActivationMode.Live` for a behavior-only mod. The existing callback properties remain available. A live mod that needs world content waits for its provider. Disabling a live prerequisite of an active world mod takes effect when the world closes. Clean up on `callback(false)`, including after a partial activation.

`ModFramework.WorldReady` passes the loaded ECS world once per session. `ModFramework.WorldClosing` signals cleanup before the framework releases its content. These global events are independent of a mod's enable state. Subscribe during activation and unsubscribe during cleanup. Never assume that the ECS world still exists during scene unload.

## Replacements and save checks

To replace a modded organ, set both `replacesItem` and `replacesRecipe`. The winning item supplies the prefab template. Replacing a production recipe moves it to the declared producer. Use a recipe extension with `additionalProducer` to keep another producer. A production recipe must have one output, positive finite duration and no managed-only ingredients. Research prerequisites must be acyclic, including after replacements.

The title screen checks mod definitions, versions, dependencies and known activation failures. Biofactory loads its vanilla assets and prefabs with the world. The framework checks those references then and reports any additional missing save requirements in the log and Mods diagnostics. A failed mod is retried when opening another world.

## In-game tests

Register tests when declaring a C# mod. Players run them from **Mods → Tests** and can reopen the panel to see results. The framework logs outcomes in BepInEx and cancels pending tests when the world changes.

```csharp
mod.RegisterTest("Binding Gel is registered", test =>
    test.Check(ModFramework.FindRecipe("example.organworks:binding-gel") != null,
        "Binding Gel is missing from the recipe registry."));
```

Tests require a loaded world by default. Pass `requiresWorld: false` for a test that can run at the title screen. For a test with several steps, register a function returning `IEnumerator` and use `yield return null` to wait for the next update. Keep each step short. The timeout uses real time and is checked between steps. Resume the game if a check depends on the simulation ticking.

Use read-only assertions for checks intended to run in a player's current world. For tests that create temporary state, use a test world and release that state in the iterator's `finally` block. The framework disposes the iterator when a test ends, fails, times out, or is cancelled.

## Manage standalone BepInEx plugins

Open **Mods** and find the **BepInEx plugins** section. Change a checkbox to enable or disable that plugin on the next launch. Restart Biofactory to apply the change. BepInEx also skips a plugin whose hard dependency is disabled. The screen lists those dependency relationships.

Install the optional startup patcher in `BepInEx/patchers` to control standalone plugins. Without it, content registration still works and the screen lists loaded plugins. The patcher reads `BepInEx/config/biofactory.modframework.disabled-plugins.txt` before BepInEx resolves dependencies. It filters by plugin ID, so plugins sharing one DLL can be managed separately. The DLLs stay in their original folders. To clear all startup overrides manually, exit Biofactory and remove the settings file.

Framework-registered mods retain their own lifecycle toggles. BepInEx preloader patchers run before the normal plugin controls apply.
