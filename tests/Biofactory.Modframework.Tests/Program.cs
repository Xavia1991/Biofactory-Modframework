using System;
using System.Collections.Generic;
using System.Linq;
using Biofactory.Modframework;

var version = new Version(0, 1, 0);
var vanilla = new RegisteredContent(new ContentAddress(ContentKind.Recipe, "vanilla:base"), 5, "vanilla recipe");
var first = new ModContent(new ModManifest("example.base", "First", version),
    new[] { new ContentDefinition(ContentKind.Recipe, "gel", "first recipe") { NumericId = 24 } });
var replacement = new ContentDefinition(ContentKind.Recipe, "gel", "later recipe") { NumericId = 24 };
var second = new ModContent(new ModManifest("example.addon", "Second", version, "example.base"), new[] { replacement });

RegistryResult Resolve(params ModContent[] mods) =>
    ContentRegistry.Resolve(new[] { vanilla }, mods, new HashSet<string>(), version);

var result = Resolve(second, first);
Assert((string?)result.Snapshot.Find(ContentKind.Recipe, "example.base:gel")?.Data == "later recipe", "winner visible through original key");
Assert(result.ActiveModIds.SequenceEqual(new[] { "example.base", "example.addon" }), "dependencies precede dependents");
Assert(result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning &&
    diagnostic.Message.Contains("example.base:gel") && diagnostic.Message.Contains("example.addon:gel")), "accidental overwrite names both owners");

replacement.Replaces = "example.base:gel";
result = Resolve(second, first);
Assert(result.Snapshot.Find(ContentKind.Recipe, 24)?.Owner == "example.addon", "intentional overwrite preserves ID");
Assert(result.Diagnostics.All(diagnostic => diagnostic.Severity != DiagnosticSeverity.Warning), "declared replacement has no warning");

var sameMod = new ModContent(new ModManifest("example.within", "Within", version), new[]
{
    new ContentDefinition(ContentKind.Recipe, "first", "first entry") { NumericId = 45 },
    new ContentDefinition(ContentKind.Recipe, "second", "second entry") { NumericId = 45 }
});
result = Resolve(sameMod);
Assert((string?)result.Snapshot.Find(ContentKind.Recipe, "example.within:first")?.Data == "second entry" &&
    result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning), "later entry wins within one mod");

var partial = new ModContent(new ModManifest("example.invalid", "Invalid", version), new[]
{
    new ContentDefinition(ContentKind.Recipe, "other", "first entry") { NumericId = 55 },
    new ContentDefinition(ContentKind.Recipe, "bad", "zero ID") { NumericId = 0 }
});
result = Resolve(partial);
Assert(result.Snapshot.Find(ContentKind.Recipe, 55) == null && !result.ActiveModIds.Contains("example.invalid"), "invalid batch is atomic");

var disabled = ContentRegistry.Resolve(new[] { vanilla }, new[] { first, second },
    new HashSet<string> { "example.base" }, version);
Assert(disabled.ActiveModIds.Count == 0, "disabled dependency prevents dependent activation");

var language = new LocalText(new Dictionary<string, string> { ["en"] = "English", ["de"] = "German", ["de-AT"] = "Austrian" });
Assert(language.Resolve("de-AT") == "Austrian", "specific locale");
Assert(language.Resolve("de_CH") == "German", "language fallback");
Assert(language.Resolve("ja") == "English", "English fallback");

Assert(ContentRegistry.GenerateId(new ContentAddress(ContentKind.Recipe, "example.base:gel")) == 1252931672, "stable generated ID");
Assert(ContentRegistry.GenerateId(new ContentAddress(ContentKind.Item, "example.base:gel")) !=
    ContentRegistry.GenerateId(new ContentAddress(ContentKind.Recipe, "example.base:gel")), "separate ID domains");

Console.WriteLine("Framework registry scenarios passed.");

static void Assert(bool condition, string scenario)
{
    if (!condition)
        throw new InvalidOperationException($"Failed: {scenario}");
}
