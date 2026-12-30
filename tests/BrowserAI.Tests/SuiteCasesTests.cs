// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Reflection;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>What the suite says about itself: how many cases it has, how many ran at once, and in which group each belongs.</summary>
internal sealed class SuiteCasesTests
{
    /// <summary>
    /// Every class has the number of cases that <c>cases.txt</c> names. So a test that is taken out, or one row
    /// of its arguments, is seen in the change that does it.
    /// </summary>
    [Test]
    public async Task TheSuiteHasTheCasesItsListNames() =>
        await Assert.That(await SuiteCases.CompareAsync(SuiteCases.OfTheAssembly())).IsNull();

    /// <summary>
    /// The count above knows a test and its rows of arguments. Another way to make cases would be counted wrong,
    /// so none may arrive unseen.
    /// </summary>
    [Test]
    public async Task EveryCaseComesFromATestOrFromARowOfItsArguments()
    {
        var others = TestMethods()
            .SelectMany(static method => method.GetCustomAttributes()
                .Concat(method.DeclaringType!.GetCustomAttributes())
                .Where(static attribute => attribute is RepeatAttribute or (IDataSourceAttribute and not ArgumentsAttribute))
                .Select(attribute => $"{NameOf(method)}: {attribute.GetType().Name}"))
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, others)).IsEmpty();
    }

    /// <summary>A class with fewer cases, one with more, one that is gone and one that is new are each named with both numbers.</summary>
    [Test]
    public async Task EachDifferenceFromTheListIsNamedWithBothNumbers()
    {
        var found = new Dictionary<string, int>(StringComparer.Ordinal) { ["ATests"] = 2, ["BTests"] = 1, ["CTests"] = 4, ["DTests"] = 1 };

        await Assert.That(SuiteCases.Differences(SuiteCases.Render(found), found)).IsEmpty();

        await Assert.That(string.Join("|", SuiteCases.Differences("ATests 3\nBTests 1\nCTests 1\nETests 5\n", found)))
            .IsEqualTo("ATests: 2 cases, and the list says 3|CTests: 4 cases, and the list says 1|DTests: 1 cases, and the list says 0|ETests: 0 cases, and the list says 5");

        // A list that cannot be read is no list without differences.
        await Assert.That(SuiteCases.Differences("ATests\n", found).Count).IsEqualTo(1);
        await Assert.That(SuiteCases.Differences("ATests 2\nATests 2\n", found).Count).IsEqualTo(1);
    }

    /// <summary>The highest number of tests at one moment is counted, and one that starts as another ends does not count beside it.</summary>
    [Test]
    public async Task TheMostAtOnceIsTheHighestNumberThatOverlaps()
    {
        var start = DateTimeOffset.UnixEpoch;

        await Assert.That(SuiteCases.MostAtOnce([])).IsEqualTo(0);
        await Assert.That(SuiteCases.MostAtOnce([span(0, 10), span(2, 4), span(3, 9), span(4, 5), span(12, 13)])).IsEqualTo(3);
        await Assert.That(SuiteCases.MostAtOnce([span(0, 1), span(1, 2)])).IsEqualTo(1);

        (DateTimeOffset Start, DateTimeOffset End) span(int from, int to) => (start.AddSeconds(from), start.AddSeconds(to));
    }

    /// <summary>A mark is one of the groups, a test has at most one, and the quick check knows every group.</summary>
    [Test]
    public async Task EveryMarkNamesAGroupThatTheQuickCheckKnows()
    {
        var offences = new List<string>();
        var marked = 0;

        foreach (var method in TestMethods())
        {
            var marks = method.GetCustomAttributes<PropertyAttribute>()
                .Concat(method.DeclaringType!.GetCustomAttributes<PropertyAttribute>())
                .Where(static property => property.Name is SuiteRings.Property)
                .Select(static property => property.Value)
                .ToList();

            marked += marks.Count is 0 ? 0 : 1;

            if (marks.Count > 1 || marks.Exists(static mark => !SuiteRings.All.Contains(mark, StringComparer.Ordinal)))
            {
                offences.Add($"{NameOf(method)}: {string.Join(", ", marks)}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();
        await Assert.That(marked).IsGreaterThanOrEqualTo(20).Because("the control: the marks were read at all");

        var script = await File.ReadAllTextAsync(RepositoryLayout.Script("Invoke-QuickCheck.ps1"));

        foreach (var ring in SuiteRings.All)
        {
            await Assert.That(script).Contains($"'{ring}'").Because("a group the script does not know is neither run nor named as owed");
        }
    }

    /// <summary>A test that asks for more than its mark allows is refused, with the line to write.</summary>
    [Test]
    public async Task ATestThatNeedsMoreThanItsMarkAllowsIsToldTheMark()
    {
        var program = SuiteRings.Allowed(SuiteCapability.PublishedSlice);
        var installed = SuiteRings.Allowed(SuiteCapability.ReleaseInstaller);

        await Assert.That(SuiteRings.Offence("ATest", null, program, "the published slice")!)
            .Contains("[Property(\"Ring\", \"Program\")]")
            .And.Contains("carries no mark");
        await Assert.That(SuiteRings.Offence("ATest", SuiteRings.Program, installed, "the installer")!).Contains("[Property(\"Ring\", \"Installed\")]");

        // The marks that allow it, and a need that every test may have.
        await Assert.That(SuiteRings.Offence("ATest", SuiteRings.Browser, program, "the published slice")).IsNull();
        await Assert.That(SuiteRings.Offence("ATest", null, SuiteRings.Allowed(SuiteCapability.Git), "git")).IsNull();

        // A mark that names no group allows nothing.
        await Assert.That(SuiteRings.Offence("ATest", "program", program, "the published slice")).IsNotNull();

        // This test itself carries none, read the way the harness reads it.
        await Assert.That(SuiteRings.MarkOf(TestContext.Current!)).IsNull();
    }

    /// <summary>
    /// A test without a mark cannot start a shell of its own, whichever way it starts programs. It may use the
    /// PowerShell that all tests share.
    /// </summary>
    [Test]
    public async Task ATestWithoutAMarkCannotStartAShellOfItsOwn()
    {
        using var scope = new JobObjectScope();

        foreach (var start in new Func<Task>[]
        {
            static () => ChildRunner.RunAsync("pwsh", ["-Version"], AppContext.BaseDirectory, TestDefaults.ProcessHang),
            () => scope.LaunchAsync(ChildRunner.Resolve("pwsh"), AppContext.BaseDirectory, "-Version"),
            static async () => await (await ScriptShell.StartAsync()).DisposeAsync(),
        })
        {
            await Assert.That(start)
                .Throws<InvalidOperationException>()
                .WithMessageContaining("needs a pwsh of its own, and carries no mark", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// What a real browser gave is shared with the tests that say that they drive one, and with no other. The
    /// first test that asks for it starts the browser, whichever test that is.
    /// </summary>
    [Test]
    public async Task ATestWithoutTheBrowserMarkCannotShareARealBrowser()
    {
        foreach (var share in new Func<Task>[] { SliceRun.SharedAsync, SessionRun.SharedAsync, PageToolRun.SharedAsync })
        {
            await Assert.That(share)
                .Throws<InvalidOperationException>()
                .WithMessageContaining("Write [Property(\"Ring\", \"Browser\")]", StringComparison.Ordinal);
        }
    }

    /// <summary>A run that many tests share is not started where its browser is not whole: the program would download one.</summary>
    /// <remarks>On made-up readings. A browser that is not there at all skips the test, or fails it in a release run.</remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task ASharedRunAsksForItsBrowserBeforeItStarts()
    {
        SuiteEnvironment.InsteadOfTheMachine = MadeUpReadings.WholeMachine with
        {
            Capabilities = new Dictionary<SuiteCapability, (CapabilityState State, string Witness)>(MadeUpReadings.WholeMachine.Capabilities)
            {
                [SuiteCapability.ProvisionedChromium] = (CapabilityState.Partial, "a made-up reading"),
            },
            Publish = new PublishFreshnessReading(DateTime.UnixEpoch, Inputs: 1, Changed: [], Absence: null),
        };

        foreach (var share in new Func<Task>[] { SliceRun.SharedAsync, SessionRun.SharedAsync, PageToolRun.SharedAsync })
        {
            await Assert.That(share)
                .Throws<InvalidOperationException>()
                .WithMessageContaining("Chromium: a made-up reading. ", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A browser is there when the program would start it as it is. Without a marker that the program asks for, it would
    /// download that browser on the PC of whoever runs one test, so to the suite such a browser is broken.
    /// </summary>
    [Test]
    public async Task ABrowserThatTheProgramWouldDownloadAgainIsBroken()
    {
        using var scratch = await ScratchDirectory.CreateAsync("browser-state");

        var directory = Path.Combine(scratch.Path, "browser-1");
        var executable = Path.Combine(directory, "browser.exe");
        var markers = BrowserAiPaths.SharedComponentDirectoriesIn(scratch.Path).Prepend(directory).Select(static folder => Path.Combine(folder, BrowsersManifest.InstallationCompleteMarker));

        await Assert.That(SuiteEnvironment.StateOfABrowser(directory, executable)).IsEqualTo(CapabilityState.AbsentAsAWhole);

        _ = Directory.CreateDirectory(directory);

        foreach (var file in markers.Prepend(executable))
        {
            await Assert.That(SuiteEnvironment.StateOfABrowser(directory, executable)).IsEqualTo(CapabilityState.Partial).Because(file);
            await Assert.That(SuiteEnvironment.MissingOfABrowser(directory, executable)).IsEqualTo(file);

            _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, string.Empty);
        }

        await Assert.That(SuiteEnvironment.StateOfABrowser(directory, executable)).IsEqualTo(CapabilityState.Present);

        // With its markers a browser counts as installed, so no open downloads it again: only a reinstall does.
        File.Delete(executable);

        await Assert.That(SuiteEnvironment.MissingOfABrowser(directory, executable)).IsEqualTo(executable);
        await Assert.That(SuiteEnvironment.RemedyFor(SuiteCapability.ProvisionedChromium)).Contains($"When only its program is missing, close every session and call `{SessionToolSurface.ReinstallBrowser}` for it instead");

        // What a run says to do about it is what the page about the tests says. No run of the suite brings a browser
        // where a person's own are.
        var page = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "internals", "testing.md"));

        await Assert.That(page).Contains($"| `Chromium`, `Firefox` | The browsers in `%LocalAppData%\\BrowserAI` | {SuiteEnvironment.RemedyFor(SuiteCapability.ProvisionedChromium).TrimEnd('.')} |");
        await Assert.That(SuiteEnvironment.RemedyFor(SuiteCapability.ProvisionedFirefox)).IsEqualTo(SuiteEnvironment.RemedyFor(SuiteCapability.ProvisionedChromium));
    }

    /// <summary>
    /// A test asks for the published program through <see cref="SuiteEnvironment"/>, which skips it where there is none and
    /// has the run name it. <see cref="PublishedSlice.EnsureFresh"/> alone fails there, and the run does not know that the
    /// test read the program.
    /// </summary>
    [Test]
    public async Task ATestAsksForThePublishedProgramWhereTheRunKeepsTheList()
    {
        const string Bare = nameof(PublishedSlice) + "." + nameof(PublishedSlice.EnsureFresh) + "(";

        var callers = new List<string>();

        foreach (var file in RepositoryLayout.SourceFilesUnder(["tests"], ["*.cs"]))
        {
            if ((await RepositoryLayout.ReadCodeAsync(file)).Contains(Bare, StringComparison.Ordinal))
            {
                callers.Add(Path.GetRelativePath(Path.Combine(RepositoryLayout.Root.FullName, "tests", "BrowserAI.Tests"), file.FullName));
            }
        }

        await Assert.That(callers).IsEquivalentTo([@"Harness\PublishedBackground.cs", @"Harness\SuiteEnvironment.cs"]);
    }

    private static IEnumerable<MethodInfo> TestMethods() =>
        typeof(SuiteCasesTests).Assembly.GetTypes()
            .SelectMany(static type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(static method => method.GetCustomAttribute<TestAttribute>() is not null);

    private static string NameOf(MethodInfo method) => $"{method.DeclaringType!.Name}.{method.Name}";
}
