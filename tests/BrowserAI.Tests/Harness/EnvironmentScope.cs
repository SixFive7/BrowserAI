// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Environment variables that are set for the life of a scope and put back however the test ends.
/// </summary>
/// <remarks>
/// <para>
/// They are set for the whole test host, for the tests of what a program inherits from it. A test that
/// only has to hand a variable to one program sets it on that program's start.
/// </para>
/// <para>
/// So every test in a file that makes one carries <c>[NotInParallel]</c> without a key, and runs
/// beside nothing. A key would hold it apart only from tests with the same key, while every test
/// that starts a product process inherits these variables.
/// <see cref="BrowserAI.Tests.HouseRuleTests.EveryArmInAFileThatOverridesTheEnvironmentRunsBesideNothing"/>
/// checks this.
/// </para>
/// </remarks>
internal sealed class EnvironmentScope : IDisposable
{
    private readonly Dictionary<string, string?> _previous = [];

    public EnvironmentScope(string name, string? value)
        : this(new Dictionary<string, string?> { [name] = value })
    {
    }

    public EnvironmentScope(IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        foreach (var (name, value) in values)
        {
            _previous[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    /// <summary>
    /// Takes away every proxy that whoever runs the tests has set. One in the environment wins over the proxy that
    /// a test hands to the browser installer, and that test would show nothing.
    /// </summary>
    public static EnvironmentScope WithoutProxies() =>
        new(Environment.GetEnvironmentVariables().Keys.Cast<string>()
            .Where(static name => name.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(static name => name, static _ => (string?)null));

    public void Dispose()
    {
        foreach (var (name, value) in _previous)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }
}
