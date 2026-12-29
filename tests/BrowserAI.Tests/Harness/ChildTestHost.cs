// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A second test host, which a test starts to see what a whole session of one does. It runs the one
/// test its filter names.
/// </summary>
/// <remarks>
/// It leaves everything it writes in a folder of the test's: its report, what it read of its filter,
/// and its coverage block. In the places of its parent they would lie over what the parent's run is
/// about to leave, and a gate takes the block it finds there for the block of the run it started.
/// </remarks>
internal static class ChildTestHost
{
    /// <summary>The test host's own program.</summary>
    public static string Program { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.Tests.exe");

    /// <summary>Whether this process is such a child. A child starts none of its own.</summary>
    public static bool IsThisProcess { get; } = Environment.GetEnvironmentVariable(SuiteFilter.ProbeVariable) is { Length: > 0 };

    /// <summary>Where a child that was given a folder writes what it read of its filter.</summary>
    public static string ReadingIn(string folder) => Path.Combine(folder, "filter.txt");

    /// <summary>Where a child that was given a folder writes its coverage block.</summary>
    public static string BlockIn(string folder) => Path.Combine(folder, "suite-coverage.txt");

    /// <summary>The arguments of a child that runs one test and writes its report in a folder.</summary>
    public static string[] Arguments(string folder, string filter) =>
        ["--disable-logo", "--results-directory", folder, "--treenode-filter", filter];

    /// <summary>What such a child's environment has that this process's does not.</summary>
    /// <remarks>
    /// The groups that a quick check promised are this process's promise. A child keeps no more of it
    /// than that it is a quick check too.
    /// </remarks>
    public static Dictionary<string, string?> Variables(string folder) => new(StringComparer.OrdinalIgnoreCase)
    {
        [SuiteFilter.ProbeVariable] = ReadingIn(folder),
        [QuickCheck.Variable] = QuickCheck.IsOn ? QuickCheck.WithoutAPromise : null,
    };

    /// <summary>Runs a child to its end, and returns how it ended and all it said.</summary>
    /// <param name="folder">The folder for what it writes.</param>
    /// <param name="filter">The one test it runs.</param>
    /// <param name="variables">What else its environment has. A <see langword="null"/> value removes a variable.</param>
    /// <remarks>
    /// It is in no job object. The runner's spawn record names it when this run is killed while it runs. The
    /// folder lies in this run's scratch, and what stood in it before is still there at the end: a child that
    /// swept that scratch, as a run does at its first use of it, would take the live folders of its parent.
    /// </remarks>
    public static async Task<(ChildRunner.Result Run, string Said)> RunAsync(string folder, string filter, params (string Name, string? Value)[] variables)
    {
        ArgumentNullException.ThrowIfNull(variables);

        await Assert.That(File.Exists(Program)).IsTrue().Because(Program);

        var before = Path.Combine(folder, "before-the-child.txt");
        await File.WriteAllTextAsync(before, "a file of the parent's");

        var environment = Variables(folder);

        foreach (var (name, value) in variables)
        {
            environment[name] = value;
        }

        var run = await ChildRunner.RunAsync(
            Program,
            Arguments(folder, filter),
            AppContext.BaseDirectory,
            TestDefaults.ProcessHang,
            environment,
            encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var said = run.StandardOutput + run.StandardError;

        await Assert.That(run.Exited).IsTrue().Because(said);
        await Assert.That(File.Exists(BlockIn(folder))).IsTrue().Because($"the child left no coverage block in '{folder}'.{Environment.NewLine}{said}");
        await Assert.That(File.Exists(before)).IsTrue().Because($"the child cleared its parent's scratch.{Environment.NewLine}{said}");

        return (run, said);
    }
}
