// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Xml.Linq;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A task scheduler that remembers what it was asked and registers nothing. A test of an
/// installer hook gives it to the hook, so that no task lands in the developer's scheduler.
/// </summary>
internal sealed class ScratchLogonTasks : ILogonTasks
{
    /// <summary>A pack id that no install on any machine has.</summary>
    public const string AppId = "BrowserAI.app.scratch";

    /// <summary>
    /// How a relay of an install with that id is registered when nothing names a data root: with a folder of the
    /// pack's own, which is never the shipping install's. Nothing creates the folder.
    /// </summary>
    public static string RelayArguments { get; } =
        $"{Program.McpArgument} | {Program.DataRootArgument} | "
        + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppId + ".data");

    /// <summary>The definition each name was registered with.</summary>
    public ConcurrentDictionary<string, string> Registered { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every call, in order, as <c>verb name [argument]</c>.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>What happens when a task is to be removed, before it is.</summary>
    public Action? WhenRemoved { get; set; }

    /// <summary>When set, every call fails with this sentence.</summary>
    public string? FailWith { get; set; }

    /// <inheritdoc />
    public Task<TaskReport> RegisterAsync(string name, string definition)
    {
        Calls.Enqueue($"register {name}");

        if (FailWith is { } why)
        {
            return Task.FromResult(new TaskReport(TaskChange.Failed, why));
        }

        Registered[name] = definition;
        return Task.FromResult(new TaskReport(TaskChange.Registered, $"registered {name}"));
    }

    /// <inheritdoc />
    public Task<TaskReport> RegisterMissingAsync(string name, string definition) =>
        Registered.TryGetValue(name, out var there) ? RegisterAsync(name, there) : RegisterAsync(name, definition);

    /// <inheritdoc />
    /// <remarks>A task is disabled when the definition it was last registered with says so, as in the real scheduler.</remarks>
    public Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false)
    {
        Calls.Enqueue($"replace {name}");

        if (FailWith is { } why)
        {
            return Task.FromResult(new TaskReport(TaskChange.Failed, why));
        }

        if (!Registered.TryGetValue(name, out var before) && !orCreate)
        {
            return Task.FromResult(new TaskReport(TaskChange.NotRegistered, $"no {name}"));
        }

        Registered[name] = before is not null && IsDisabled(before) ? disabledDefinition : definition;
        return Task.FromResult(new TaskReport(TaskChange.Registered, $"registered {name}"));
    }

    /// <summary>Whether a definition is one of a disabled task: <c>Enabled</c> in its settings, not in its trigger.</summary>
    public static bool IsDisabled(string definition) =>
        XDocument.Parse(definition).Descendants()
            .Any(element => element is { Name.LocalName: "Enabled", Parent.Name.LocalName: "Settings", Value: "false" });

    /// <inheritdoc />
    public Task<TaskReport> RemoveAsync(string name)
    {
        Calls.Enqueue($"remove {name}");
        WhenRemoved?.Invoke();

        if (FailWith is { } why)
        {
            return Task.FromResult(new TaskReport(TaskChange.Failed, why));
        }

        return Task.FromResult(Registered.TryRemove(name, out _)
            ? new TaskReport(TaskChange.Removed, $"removed {name}")
            : new TaskReport(TaskChange.Absent, $"no {name}"));
    }

    /// <inheritdoc />
    public Task<TaskReport> RunAsync(string name, string argument)
    {
        Calls.Enqueue($"run {name} {argument}");

        if (FailWith is { } why)
        {
            return Task.FromResult(new TaskReport(TaskChange.Failed, why));
        }

        return Task.FromResult(Registered.ContainsKey(name)
            ? new TaskReport(TaskChange.Started, $"started {name} {argument}")
            : new TaskReport(TaskChange.NotRegistered, $"no {name}"));
    }
}
