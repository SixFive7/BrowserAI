// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The groups <c>build/test/Invoke-QuickCheck.ps1</c> chooses from. A test that needs more than a build
/// carries <c>[Property("Ring", "Program")]</c> with one of these names. A test without a mark is
/// quick, so a new test never falls out of every run.
/// </summary>
/// <remarks>
/// <see cref="SuiteEnvironment"/> fails a test that asks for something its mark does not allow. So
/// the marks are held by the tests' own needs and not by a list.
/// </remarks>
internal static class SuiteRings
{
    /// <summary>The property that carries the mark.</summary>
    public const string Property = "Ring";

    /// <summary>Starts the published program.</summary>
    public const string Program = "Program";

    /// <summary>Starts a real Chromium or Firefox.</summary>
    public const string Browser = "Browser";

    /// <summary>Starts a PowerShell, a Git Bash or a packer of its own, or reads a pack.</summary>
    public const string Scripts = "Scripts";

    /// <summary>Installs BrowserAI, or starts a real AI app.</summary>
    public const string Installed = "Installed";

    /// <summary>Needs nothing and takes long. A quick test of the same thing stands beside it.</summary>
    public const string Long = "Long";

    /// <summary>Every group with a mark.</summary>
    public static IReadOnlyList<string> All { get; } = [Program, Browser, Scripts, Installed, Long];

    /// <summary>The groups that may ask for a capability. Empty when every test may.</summary>
    public static IReadOnlyList<string> Allowed(SuiteCapability capability) => capability switch
    {
        SuiteCapability.PublishedSlice => [Program, Browser, Scripts, Installed, Long],
        SuiteCapability.ProvisionedChromium or SuiteCapability.ProvisionedFirefox => [Browser, Installed, Long],
        SuiteCapability.PackagedRelease or SuiteCapability.ShippingRelease => [Scripts, Installed],
        SuiteCapability.ReleaseInstaller or SuiteCapability.ClientCommandLine or SuiteCapability.CodexCommandLine => [Installed],
        _ => [],
    };

    /// <summary>What is wrong with a test's mark, or <see langword="null"/>.</summary>
    /// <param name="test">The test's name.</param>
    /// <param name="ring">Its mark, or <see langword="null"/> for a quick test.</param>
    /// <param name="allowed">The marks one of which it needs.</param>
    /// <param name="needs">What it asked for.</param>
    public static string? Offence(string test, string? ring, IReadOnlyList<string> allowed, string needs)
    {
        ArgumentNullException.ThrowIfNull(allowed);

        return allowed.Count is 0 || (ring is not null && allowed.Contains(ring, StringComparer.Ordinal))
            ? null
            : $"{test} needs {needs}, and {(ring is null ? "carries no mark, so the quick check would run it" : $"its mark is \"{ring}\"")}. Write [Property(\"{Property}\", \"{allowed[0]}\")] under its [Test]{(allowed.Count is 1 ? string.Empty : $", or one of {string.Join(", ", allowed.Skip(1))}")}. internals/testing.md says what each group is.";
    }

    /// <summary>Fails the running test when its mark does not allow what it asks for.</summary>
    /// <remarks>A session hook runs in no test and is let through.</remarks>
    public static void Hold(IReadOnlyList<string> allowed, string needs)
    {
        if (TestContext.Current is { } running
            && Offence(running.Metadata.TestName, MarkOf(running), allowed, needs) is { } offence)
        {
            throw new InvalidOperationException(offence);
        }
    }

    /// <summary>
    /// Fails the running test when it starts a slow command-line program and carries no mark. Many tests
    /// that did would make the quick check a slow one.
    /// </summary>
    /// <remarks>
    /// <see cref="ChildRunner"/> and <see cref="JobObjectScope"/> ask this. The PowerShell that
    /// <see cref="ScriptShell"/> shares is let through: all tests use the one, so a script costs little there.
    /// </remarks>
    public static void HoldACommand(string command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var name = Path.GetFileNameWithoutExtension(command);

        if (SlowCommands.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            Hold([Scripts, Program, Browser, Installed, Long], $"a {name} of its own");
        }
    }

    /// <summary>
    /// Fails the running test when its mark does not say that it drives a real browser. What several tests
    /// share asks this of each of them, because the first of them starts the browser for all.
    /// </summary>
    public static void HoldABrowser() => Hold([Browser, Installed, Long], "a real browser");

    private static readonly string[] SlowCommands = ["pwsh", "powershell", "bash", "dotnet", "msbuild", "vpk"];

    /// <summary>A test's mark, or <see langword="null"/>.</summary>
    public static string? MarkOf(TestContext test)
    {
        ArgumentNullException.ThrowIfNull(test);

        return test.Metadata.TestDetails.CustomProperties.TryGetValue(Property, out var marks) ? string.Join("+", marks) : null;
    }
}
