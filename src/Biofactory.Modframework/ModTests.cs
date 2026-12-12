using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Logging;
using Unity.Entities;
using UnityEngine;

namespace Biofactory.Modframework;

public sealed class ModTestContext
{
    internal ModTestContext(World? world) => World = world;

    public World? World { get; }

    public void Check(bool condition, string message)
    {
        if (!condition)
            throw new ModTestFailure(message);
    }
}

internal sealed class ModTestFailure : Exception
{
    internal ModTestFailure(string message) : base(message) { }
}

internal sealed class ModTest
{
    internal ModTest(string name, Func<ModTestContext, IEnumerator> run, bool requiresWorld, float timeoutSeconds)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A test requires a name.", nameof(name));
        if (float.IsNaN(timeoutSeconds) || float.IsInfinity(timeoutSeconds) || timeoutSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));

        Name = name;
        Run = run ?? throw new ArgumentNullException(nameof(run));
        RequiresWorld = requiresWorld;
        TimeoutSeconds = timeoutSeconds;
    }

    internal string Name { get; }
    internal Func<ModTestContext, IEnumerator> Run { get; }
    internal bool RequiresWorld { get; }
    internal float TimeoutSeconds { get; }
}

internal sealed class ModTestRunner
{
    private readonly FrameworkPlugin plugin;
    private readonly ManualLogSource log;
    private readonly Queue<(ModRegistration Mod, ModTest Test)> pending = new();
    private readonly Dictionary<(ModRegistration Mod, ModTest Test), (string Status, string? Detail)> results = new();
    private (ModRegistration Mod, ModTest Test)? active;
    private IEnumerator? steps;
    private double deadline;

    internal ModTestRunner(FrameworkPlugin plugin, ManualLogSource log)
    {
        this.plugin = plugin;
        this.log = log;
    }

    internal event Action? Changed;
    internal bool Running => active.HasValue || pending.Count > 0;

    internal (string Status, string? Detail) Result(ModRegistration mod, ModTest test) =>
        results.TryGetValue((mod, test), out var result) ? result : ("Ready", null);

    internal void Run(IEnumerable<(ModRegistration Mod, ModTest Test)> tests)
    {
        if (Running)
            return;

        foreach (var test in tests)
        {
            if (plugin.TestRestriction(test.Mod, test.Test) != null)
                continue;
            pending.Enqueue(test);
            results[test] = ("Queued", null);
        }
        Changed?.Invoke();
    }

    internal void Tick()
    {
        if (active == null)
        {
            if (pending.Count == 0)
                return;
            var next = pending.Dequeue();
            active = next;
            deadline = Time.realtimeSinceStartupAsDouble + next.Test.TimeoutSeconds;
            results[next] = ("Running", null);
            Changed?.Invoke();
        }

        var current = active.Value;
        if (plugin.TestRestriction(current.Mod, current.Test) is { } reason)
        {
            Finish("Cancelled", reason);
            return;
        }

        try
        {
            if (Time.realtimeSinceStartupAsDouble >= deadline)
            {
                Finish("Timed out", $"Exceeded {current.Test.TimeoutSeconds:0.##} seconds.");
                return;
            }
            steps ??= current.Test.Run(new ModTestContext(plugin.ReadyWorld)) ??
                throw new InvalidOperationException("The test returned a missing iterator.");
            var more = steps.MoveNext();
            if (Time.realtimeSinceStartupAsDouble >= deadline)
                Finish("Timed out", $"Exceeded {current.Test.TimeoutSeconds:0.##} seconds.");
            else if (!more)
                Finish("Passed", null);
            else if (steps.Current != null)
                Finish("Failed", "Tests can yield null to wait for the next game update.");
        }
        catch (Exception error)
        {
            Finish("Failed", error is ModTestFailure ? error.Message : error.ToString());
        }
    }

    internal void Cancel(string reason)
    {
        if (!Running)
            return;
        while (pending.Count > 0)
            results[pending.Dequeue()] = ("Cancelled", reason);
        if (active != null)
            Finish("Cancelled", reason);
        else
            Changed?.Invoke();
    }

    private void Finish(string status, string? detail)
    {
        if (active is not { } current)
            return;

        var completed = steps as IDisposable;
        steps = null;
        active = null;
        try
        {
            completed?.Dispose();
        }
        catch (Exception cleanup)
        {
            status = "Failed";
            detail = detail == null ? $"Cleanup failed: {cleanup}" : $"{detail}\nCleanup failed: {cleanup}";
        }

        results[current] = (status, detail);
        var summary = $"[{current.Mod.Manifest.Id}] {current.Test.Name}: {status}";
        if (detail != null)
            summary += $"\n{detail}";
        if (status is "Failed" or "Timed out")
            log.LogWarning(summary);
        else
            log.LogInfo(summary);
        Changed?.Invoke();
    }
}
