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

Copy the `.modframework.json` companion file when transferring a save if you want to preserve its mod requirements warning.
