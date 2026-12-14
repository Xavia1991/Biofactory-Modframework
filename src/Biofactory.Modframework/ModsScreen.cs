using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

namespace Biofactory.Modframework;

internal sealed class ModsScreen
{
    private readonly FrameworkPlugin plugin;
    private readonly WeakReference<VisualElement> host = new(null!);
    private VisualElement? overlay;

    internal ModsScreen(FrameworkPlugin plugin) => this.plugin = plugin;

    internal void Attach(VisualElement root, string anchorName)
    {
        host.SetTarget(root);
        if (root.Q<Button>("modframework-open") != null)
            return;
        var button = new Button(() => Show(root)) { name = "modframework-open", text = "Mods" };
        var anchor = root.Q<Button>(anchorName);
        if (anchor?.parent is { } menu)
        {
            foreach (var styleClass in anchor.GetClasses())
                button.AddToClassList(styleClass);
            menu.Insert(menu.IndexOf(anchor) + 1, button);
        }
        else
            root.Add(button);
    }

    private void Show(VisualElement root)
    {
        var panel = Open(root, "Mods");
        var toolbar = new VisualElement();
        toolbar.style.flexDirection = FlexDirection.Row;
        toolbar.Add(new Button(() => Show(root)) { text = "Installed mods" });
        toolbar.Add(new Button(() => ShowCatalog(root)) { text = "Vanilla catalog" });
        toolbar.Add(new Button(() => ShowTests(root)) { name = "modframework-tests", text = "Tests" });
        toolbar.Add(new Button(Close) { text = "Close" });
        panel.Add(toolbar);

        var scroll = new ScrollView();
        scroll.style.flexGrow = 1;
        panel.Add(scroll);
        var issues = plugin.AvailabilityIssues();
        foreach (var mod in plugin.Mods.OrderBy(mod => mod.Manifest.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = mod.Manifest.Id;
            var row = new VisualElement();
            row.style.marginBottom = 10;
            var toggle = new Toggle($"{mod.Manifest.Name} {mod.Manifest.Version}") { value = plugin.IsEnabled(id) };
            toggle.RegisterValueChangedCallback(change =>
            {
                plugin.SetEnabled(id, change.newValue);
                Show(root);
            });
            row.Add(toggle);
            var active = plugin.IsActive(mod);
            var desired = plugin.IsEnabled(id);
            var state = active ? "Active" : "Inactive";
            if (desired && issues.TryGetValue(id, out var reason))
                state += $" · Unavailable next world · {reason}";
            else if (active != desired)
                state += plugin.InWorld ? desired ? " · Enable next world" : " · Disable next world"
                    : desired ? " · Enabled for next world" : " · Disabled";
            row.Add(new Label($"{id} · {state}"));
            if (mod.Manifest.Dependencies.Count > 0)
                row.Add(new Label($"Requires {string.Join(", ", mod.Manifest.Dependencies)}"));
            var dependents = plugin.Mods.Where(candidate => plugin.IsEnabled(candidate.Manifest.Id) &&
                candidate.Manifest.Dependencies.Contains(id)).Select(candidate => candidate.Manifest.Name).ToArray();
            if (dependents.Length > 0)
                row.Add(new Label($"Required by {string.Join(", ", dependents)}"));
            AddDiagnostics(row, plugin.Diagnostics.Where(diagnostic => diagnostic.ModId == id));
            scroll.Add(row);
        }
        AddExternalPlugins(scroll);
        var registered = plugin.Mods.Select(mod => mod.Manifest.Id).ToHashSet(StringComparer.Ordinal);
        AddDiagnostics(scroll, plugin.Diagnostics.Where(diagnostic => !registered.Contains(diagnostic.ModId)));
    }

    private void AddExternalPlugins(VisualElement root)
    {
        var external = plugin.InstalledExternalPlugins.OrderBy(mod => mod.Metadata.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (external.Length == 0)
            return;

        var manager = plugin.BepInExPlugins;
        var heading = new Label("BepInEx plugins");
        heading.style.unityFontStyleAndWeight = FontStyle.Bold;
        root.Add(heading);
        if (!manager.CanControl)
            root.Add(new Label("Restart controls require the framework startup patcher."));

        foreach (var mod in external)
        {
            var id = mod.Metadata.GUID;
            var row = new VisualElement();
            row.style.marginBottom = 8;
            var status = new Label();
            var toggle = new Toggle($"{mod.Metadata.Name} {mod.Metadata.Version}")
            {
                name = $"bepinex-plugin-{id}",
                value = manager.CanControl ? manager.IsEnabledForRestart(id) : manager.IsLoaded(id)
            };
            toggle.SetEnabled(manager.CanControl);
            toggle.RegisterValueChangedCallback(change =>
            {
                var error = manager.SetEnabledForRestart(id, change.newValue);
                if (error != null)
                {
                    toggle.SetValueWithoutNotify(manager.IsEnabledForRestart(id));
                    plugin.Report(new ModDiagnostic(id, DiagnosticSeverity.Warning, error));
                }
                RefreshStatus(error);
            });
            row.Add(toggle);
            row.Add(status);
            var dependencies = mod.Dependencies.Where(IsHardDependency).Select(dependency => dependency.DependencyGUID).ToArray();
            if (dependencies.Length > 0)
                row.Add(new Label($"Requires {string.Join(", ", dependencies)}"));
            var dependents = manager.Installed.Where(candidate =>
                candidate.Dependencies.Any(dependency => IsHardDependency(dependency) &&
                    string.Equals(dependency.DependencyGUID, id, StringComparison.OrdinalIgnoreCase)))
                .Select(candidate => candidate.Metadata.Name).ToArray();
            if (dependents.Length > 0)
                row.Add(new Label($"Required by {string.Join(", ", dependents)}"));
            root.Add(row);
            RefreshStatus(null);

            void RefreshStatus(string? error)
            {
                var disabledAtLaunch = manager.WasDisabledAtLaunch(id);
                var state = manager.IsLoaded(id) ? "Active" : disabledAtLaunch ? "Disabled" : "Inactive";
                var enabledForRestart = manager.IsEnabledForRestart(id);
                if (manager.CanControl && enabledForRestart == disabledAtLaunch)
                    state += enabledForRestart ? " · Enable on restart" : " · Disable on restart";
                status.text = error == null ? $"{id} · {state}" : $"{id} · {state}\n{error}";
                status.style.whiteSpace = WhiteSpace.Normal;
            }
        }
    }

    private static bool IsHardDependency(BepInDependency dependency) =>
        (dependency.Flags & BepInDependency.DependencyFlags.HardDependency) != 0;

    private static void AddDiagnostics(VisualElement root, IEnumerable<ModDiagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            var label = new Label($"{diagnostic.Severity} · {diagnostic.Code} · {diagnostic}");
            label.style.whiteSpace = WhiteSpace.Normal;
            root.Add(label);
        }
    }

    private void ShowCatalog(VisualElement root)
    {
        var panel = Open(root, "Vanilla catalog");
        panel.Add(new Button(() => Show(root)) { text = "Back to mods" });
        var filter = new TextField("Search");
        panel.Add(filter);
        var results = new ScrollView();
        results.style.flexGrow = 1;
        panel.Add(results);
        var catalog = plugin.Game.Catalog.GroupBy(entry => (entry.Address.Kind, entry.Id))
            .Select(entries => entries.Last()).OrderBy(entry => entry.Address.Kind).ThenBy(entry => entry.Address.Key).ToArray();

        void Filter(string value)
        {
            results.Clear();
            if (catalog.Length == 0)
                results.Add(new Label("Open a world to populate the vanilla catalog."));
            foreach (var entry in catalog.Where(entry => entry.Address.ToString().IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                var button = new Button(() => GUIUtility.systemCopyBuffer = entry.Address.Key)
                {
                    text = $"{entry.Address} · {entry.Id} · Copy"
                };
                results.Add(button);
            }
        }

        filter.RegisterValueChangedCallback(change => Filter(change.newValue));
        Filter(string.Empty);
    }

    private void ShowTests(VisualElement root)
    {
        var panel = Open(root, "Mod tests");
        var runner = plugin.Tests;
        var tests = plugin.Mods.OrderBy(mod => mod.Manifest.Name, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(mod => mod.Tests.Select(test => (Mod: mod, Test: test))).ToArray();
        var toolbar = new VisualElement();
        toolbar.style.flexDirection = FlexDirection.Row;
        toolbar.Add(new Button(() => Show(root)) { text = "Back to mods" });
        var runAll = new Button(() => runner.Run(tests)) { name = "modframework-tests-run-all", text = "Run all available" };
        var cancel = new Button(() => runner.Cancel("Cancelled by the player."))
            { name = "modframework-tests-cancel", text = "Cancel" };
        toolbar.Add(runAll);
        toolbar.Add(cancel);
        toolbar.Add(new Button(Close) { text = "Close" });
        panel.Add(toolbar);

        var scroll = new ScrollView();
        scroll.style.flexGrow = 1;
        panel.Add(scroll);
        var rows = new List<(ModRegistration Mod, ModTest Test, Button Run, Label Status)>();
        foreach (var entry in tests)
        {
            var row = new VisualElement();
            row.style.marginBottom = 8;
            var run = new Button(() => runner.Run(new[] { entry })) { text = $"Run {entry.Test.Name}" };
            var status = new Label { name = "modframework-test-result" };
            status.style.whiteSpace = WhiteSpace.Normal;
            row.Add(new Label(entry.Mod.Manifest.Name));
            row.Add(run);
            row.Add(status);
            scroll.Add(row);
            rows.Add((entry.Mod, entry.Test, run, status));
        }
        if (rows.Count == 0)
            scroll.Add(new Label("Installed mods have registered no tests."));

        void Refresh()
        {
            var canRun = false;
            foreach (var row in rows)
            {
                var reason = plugin.TestRestriction(row.Mod, row.Test);
                var (state, detail) = runner.Result(row.Mod, row.Test);
                row.Run.SetEnabled(!runner.Running && reason == null);
                row.Status.text = detail == null ? state : $"{state} · {detail}";
                if (reason != null)
                    row.Status.text = state == "Ready" ? reason : $"{row.Status.text}\n{reason}";
                canRun |= reason == null;
            }
            runAll.SetEnabled(!runner.Running && canRun);
            cancel.SetEnabled(runner.Running);
        }

        runner.Changed += Refresh;
        panel.RegisterCallback<DetachFromPanelEvent>(_ => runner.Changed -= Refresh);
        Refresh();
    }

    internal bool ConfirmMissing(IReadOnlyList<string> missing, IReadOnlyDictionary<string, string> issues, Action proceed, Action? enable)
    {
        if (!host.TryGetTarget(out var root) || root.panel == null)
            return false;
        var panel = Open(root, "This save used mods that are unavailable");
        var mods = new ScrollView();
        mods.style.flexGrow = 1;
        foreach (var id in missing)
        {
            var state = issues.TryGetValue(id, out var reason) ? reason :
                plugin.BepInExPlugins.WasDisabledAtLaunch(id) && plugin.BepInExPlugins.IsKnown(id) ? "Disabled at startup" :
                plugin.BepInExPlugins.IsKnown(id) ? "Inactive" : "Missing";
            mods.Add(new Label($"{id} · {state}"));
        }
        panel.Add(mods);
        panel.Add(new Button(() => { Close(); proceed(); }) { text = "Continue loading" });
        if (enable != null)
            panel.Add(new Button(() => { Close(); enable(); }) { text = "Enable installed mods and retry" });
        panel.Add(new Button(Close) { text = "Go back" });
        return true;
    }

    private VisualElement Open(VisualElement root, string title)
    {
        Close();
        var backdrop = new VisualElement { name = "modframework-overlay", focusable = true };
        backdrop.style.position = Position.Absolute;
        backdrop.style.left = 0;
        backdrop.style.right = 0;
        backdrop.style.top = 0;
        backdrop.style.bottom = 0;
        backdrop.style.alignItems = Align.Center;
        backdrop.style.justifyContent = Justify.Center;
        backdrop.style.backgroundColor = new Color(0, 0, 0, 0.72f);
        var panel = new VisualElement();
        panel.style.width = new Length(82, LengthUnit.Percent);
        panel.style.maxWidth = 720;
        panel.style.height = new Length(78, LengthUnit.Percent);
        panel.style.paddingLeft = 18;
        panel.style.paddingRight = 18;
        panel.style.paddingTop = 16;
        panel.style.paddingBottom = 16;
        panel.style.backgroundColor = new Color(0.13f, 0.15f, 0.17f);
        panel.style.color = new Color(0.93f, 0.94f, 0.94f);
        var heading = new Label(title);
        heading.style.fontSize = 21;
        heading.style.whiteSpace = WhiteSpace.Normal;
        panel.Add(heading);
        backdrop.Add(panel);
        root.Add(backdrop);
        overlay = backdrop;
        backdrop.Focus();
        backdrop.RegisterCallback<KeyDownEvent>(evt =>
        {
            if (evt.keyCode != KeyCode.Escape)
                return;
            evt.StopImmediatePropagation();
            Close();
        }, TrickleDown.TrickleDown);
        return panel;
    }

    internal void Close()
    {
        overlay?.RemoveFromHierarchy();
        overlay = null;
    }
}

[HarmonyPatch(typeof(MainMenuUIController), "OnEnable")]
internal static class TitleMenuPatch
{
    private static void Postfix(MainMenuUIController __instance)
    {
        if (__instance.GetComponent<UIDocument>()?.rootVisualElement is { } root)
            FrameworkPlugin.Instance.Screen.Attach(root, "btn-settings");
    }
}

[HarmonyPatch(typeof(PauseMenuUIController), "OnEnable")]
internal static class PauseMenuPatch
{
    private static void Postfix(PauseMenuUIController __instance)
    {
        if (__instance.GetComponent<UIDocument>()?.rootVisualElement is { } root)
            FrameworkPlugin.Instance.Screen.Attach(root, "settings-button");
    }
}
