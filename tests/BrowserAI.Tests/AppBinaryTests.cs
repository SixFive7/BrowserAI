// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Page.Start;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What the one shipped executable declares about itself: its subsystem, its embedded manifest, and the
/// apartment its shell calls run in.
/// </summary>
internal sealed class AppBinaryTests
{
    /// <summary>
    /// Setup.exe starts the main executable from a windowless parent, and Windows then gives a console binary a
    /// console window on the person's screen. A Windows-subsystem binary never gets one.
    /// </summary>
    /// <remarks>
    /// It reads the copy beside the test host, because the subsystem is the same in every configuration.
    /// <see cref="ThePublishedExecutableIsAWindowsSubsystemBinaryWithTheSameManifest"/> catches a link that did not honour it.
    /// </remarks>
    [Test]
    public async Task TheOneExecutableIsAWindowsSubsystemBinary()
    {
        await Assert.That(await PeSubsystem.OfAsync(BuiltBesideTheTestHost()))
            .IsEqualTo(PeSubsystem.WindowsGui);

        // The configuration app is a library, so its assembly has no entry point. This looks at the assembly and
        // not for a BrowserAI.exe in the project's output, where an old build's file stays behind.
        await Assert.That(await EntryPointOfAsync(typeof(BrowserAI.Page.Start.StartModes).Assembly.Location)).IsEqualTo(0)
            .Because("the configuration app's assembly has an entry point, so its project builds an executable");

        // The control: the suite's probe is an executable, and its assembly has an entry point.
        await Assert.That(await EntryPointOfAsync(Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.dll"))).IsNotEqualTo(0);
    }

    /// <summary>The entry point a managed assembly's CLI header names, or zero for a library.</summary>
    private static async Task<int> EntryPointOfAsync(string assembly)
    {
        await using var stream = new FileStream(assembly, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous);
        using var image = new PEReader(stream);

        return image.PEHeaders.CorHeader?.EntryPointTokenOrRelativeVirtualAddress ?? 0;
    }

    /// <summary>
    /// The linker writes the PDB's full path into an executable unless <c>/PDBALTPATH</c> in
    /// <c>BrowserAI.csproj</c> stops it. The controls are the same search over bytes that do hold the
    /// repository's folder, and the PDB's own name.
    /// </summary>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedExecutableNamesNoFolderOfTheMachineItWasBuiltOn()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        await Assert.That(await PdbPathsOfAsync(PublishedSlice.Executable)).IsEquivalentTo(["BrowserAI.pdb"]);

        var repository = RepositoryLayout.Root.FullName;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var binary = await File.ReadAllBytesAsync(PublishedSlice.Executable);

        await Assert.That(Names(binary, repository)).IsFalse().Because($"the published binary names '{repository}'");
        await Assert.That(Names(binary, profile)).IsFalse().Because($"the published binary names '{profile}'");

        var elsewhereSpelled = $"x{repository.ToUpperInvariant().Replace('\\', '/')}/x";

        await Assert.That(Names(Encoding.UTF8.GetBytes(elsewhereSpelled), repository)).IsTrue();
        await Assert.That(Names(Encoding.Unicode.GetBytes(elsewhereSpelled), repository)).IsTrue();
    }

    /// <summary>
    /// The race that <c>UseWindowsThreadPool</c> in <c>BrowserAI.csproj</c> keeps out is in the record that .NET
    /// makes for each read and write on the thread pool of Windows. The native compiler leaves out the pool that
    /// is not used, and the names of the types it compiled are in the executable, for its stack traces.
    /// </summary>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedExecutableRunsOnTheThreadPoolOfDotNet()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var binary = await File.ReadAllBytesAsync(PublishedSlice.Executable);

        await Assert.That(binary.AsSpan().IndexOf("Win32ThreadPoolNativeOverlapped"u8) >= 0).IsFalse()
            .Because("the published program does its reads and writes on the thread pool of Windows");

        // The control: the same search finds the pool that is used.
        await Assert.That(binary.AsSpan().IndexOf("PortableThreadPool"u8) >= 0).IsTrue();
    }

    /// <summary>The PDB paths an executable's debug directory gives.</summary>
    private static async Task<List<string>> PdbPathsOfAsync(string executable)
    {
        await using var stream = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous);
        using var image = new PEReader(stream);

        return [.. image.ReadDebugDirectory()
            .Where(entry => entry.Type is DebugDirectoryEntryType.CodeView)
            .Select(entry => image.ReadCodeViewDebugDirectoryData(entry).Path)];
    }

    /// <summary>Whether bytes hold a folder's path, in ASCII or UTF-16, with either slash and in any case.</summary>
    private static bool Names(byte[] bytes, string folder)
    {
        var folded = Folded(bytes);

        return folded.AsSpan().IndexOf(Folded(Encoding.UTF8.GetBytes(folder))) >= 0
            || folded.AsSpan().IndexOf(Folded(Encoding.Unicode.GetBytes(folder))) >= 0;
    }

    /// <summary>The bytes with every ASCII capital made small and every slash turned to a backslash.</summary>
    private static byte[] Folded(byte[] bytes) =>
        Array.ConvertAll(bytes, one => one switch
        {
            >= (byte)'A' and <= (byte)'Z' => (byte)(one + ('a' - 'A')),
            (byte)'/' => (byte)'\\',
            _ => one,
        });

    /// <summary>
    /// Stdio is served for <c>--mcp</c>, a client's relay, and <c>--sweep</c>. The background runs for
    /// <c>--background</c> and for <c>--sign-in</c>, <c>--coordinate</c> and <c>--start-host</c>, which a task
    /// that an older version registered still passes. Every other start is the configuration app's.
    /// </summary>
    /// <remarks>
    /// A start with no argument may never be a relay: with no handles its input ends at once. And a task's start
    /// that read as a person's start would open a tab at every sign-in.
    /// </remarks>
    [Test]
    public async Task TheArgumentChoosesTheModeAndNoArgumentIsAPersonsStart()
    {
        await Assert.That(Program.ServesStdio([Program.McpArgument])).IsTrue();
        await Assert.That(Program.ServesStdio([Program.McpArgument, Program.DataRootArgument, @"C:\root"])).IsTrue();
        await Assert.That(Program.ServesStdio([Program.SweepArgument])).IsTrue();

        await Assert.That(Program.ServesStdio([])).IsFalse();
        await Assert.That(Program.ServesStdio(["--sessions"])).IsFalse();
        await Assert.That(Program.ServesStdio(["--report", "report.json"])).IsFalse();
        await Assert.That(Program.ServesStdio(["--write-address", "address.txt"])).IsFalse();
        await Assert.That(Program.ServesStdio([Program.BackgroundArgument])).IsFalse();

        // Not a mode of this version.
        await Assert.That(Program.ServesStdio(["--host", @"\\.\pipe\x"])).IsFalse();

        await Assert.That(Program.IsTheTasksStart([Program.BackgroundArgument, Program.StartedByArgument, "$(Arg0)"])).IsTrue();
        await Assert.That(Program.IsTheTasksStart([Program.LegacySignInArgument, "$(Arg0)"])).IsTrue();
        await Assert.That(Program.IsTheTasksStart([Program.LegacyCoordinateArgument, "$(Arg0)"])).IsTrue();
        await Assert.That(Program.IsTheTasksStart([Program.LegacyStartHostArgument, "$(Arg0)"])).IsTrue();

        await Assert.That(Program.IsTheTasksStart([])).IsFalse();
        await Assert.That(Program.IsTheTasksStart(["--sessions"])).IsFalse();
        await Assert.That(Program.IsTheTasksStart([Program.McpArgument])).IsFalse();
    }

    /// <summary>
    /// The suite's client sends no reinstall to a BrowserAI that uses this PC's own browsers. The refusal of the tool
    /// is no protection: it holds only while a session is open, and a session can close just before the call.
    /// </summary>
    [Test]
    public async Task TheSuitesStdioClientNeverAsksToReinstallThisPcsBrowsers()
    {
        using var scratch = await ScratchDirectory.CreateAsync("no-reinstall");

        // A program that is no BrowserAI and ends at once: the refusal comes before anything is sent.
        await using var client = await RawStdioClient.StartAsync(Path.Combine(AppContext.BaseDirectory, ProbeImage.Name + ".exe"), PublishedSlice.Mcp, scratch.Path, new Dictionary<string, string>());

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.ReinstallBrowser,
            ["arguments"] = new JsonObject { ["browser"] = ProvisionedBrowsers.Chromium },
        }));

        await Assert.That(refused!.Message).Contains("nothing was sent");

        // A folder of the test's own makes it a test like any other, and every other call goes on as it is.
        await Assert.That(RawStdioClient.RefusalFor([.. PublishedSlice.Mcp, Program.DataRootArgument, scratch.Path], "tools/call", new JsonObject { ["name"] = SessionToolSurface.ReinstallBrowser })).IsNull();
        await Assert.That(RawStdioClient.RefusalFor(PublishedSlice.Mcp, "tools/call", new JsonObject { ["name"] = SessionToolSurface.List })).IsNull();
        await Assert.That(RawStdioClient.RefusalFor(PublishedSlice.Mcp, "tools/list", new JsonObject())).IsNull();
    }

    /// <summary>
    /// The suite's client gives every exchange the whole of its limit, and the call that they belong to a limit of its
    /// own. So a call that is healthy and long is followed to its end, one that says for ever that it still runs ends,
    /// and a peer that stops answering is found.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheSuitesStdioClientLimitsEachExchangeAndTheWholeCall()
    {
        var limit = TimeSpan.FromSeconds(60);
        var most = TimeSpan.FromSeconds(40);

        using var scratch = await ScratchDirectory.CreateAsync("stdio-limits");

        var script = Path.Combine(scratch.Path, "peer.ps1");

        // It answers by the name of the tool, and fetches come back with that name as the value.
        await File.WriteAllTextAsync(script, $$$"""
            $answer = 0
            while ($null -ne ($line = [Console]::In.ReadLine())) {
                $request = $line | ConvertFrom-Json
                $tool = $request.params.name
                if ($tool -eq '{{{SessionToolSurface.WaitForResult}}}') { $tool = $request.params.arguments.call }
                if ($tool -eq 'silent') { continue }
                $answer++
                if ($tool -eq 'gated') {
                    [IO.File]::WriteAllText("$PSScriptRoot\ready-$answer", '')
                    while (-not [IO.File]::Exists("$PSScriptRoot\go-$answer")) { Start-Sleep -Milliseconds 20 }
                }
                $text = if ($tool -eq 'gated' -and $answer -eq 3) { 'done' } else { '{"status":"still_running","call":"' + $tool + '"}' }
                $result = [ordered]@{ content = @([ordered]@{ type = 'text'; text = $text }) }
                [Console]::Out.WriteLine(([ordered]@{ jsonrpc = '2.0'; id = $request.id; result = $result } | ConvertTo-Json -Compress -Depth 6))
            }
            """);

        var clock = new ManualClock();

        await using var client = await RawStdioClient.StartAsync(
            ChildRunner.Resolve("pwsh"),
            ["-NoProfile", "-NonInteractive", "-File", script],
            scratch.Path,
            PublishedSlice.InheritedEnvironment(),
            perExchange: limit,
            perCall: limit + most,
            clock: clock);

        // Three exchanges of 40 seconds are longer than one may be, and none of them is.
        var healthy = client.RoundTripAsync("tools/call", new JsonObject { ["name"] = "gated" });

        for (var exchange = 1; exchange <= 3; exchange++)
        {
            // The peer has the request. The answer before it is no sign of that: the client still looks at the clock
            // between the two.
            var ready = Path.Combine(scratch.Path, $"ready-{exchange}");

            await WaitUntilAsync(() => File.Exists(ready) || healthy.IsCompleted, $"exchange {exchange} was not reached");
            clock.Advance(most);
            await File.WriteAllTextAsync(Path.Combine(scratch.Path, $"go-{exchange}"), string.Empty);
        }

        await Assert.That(TextOf(await healthy)).IsEqualTo("done");
        await Assert.That(client.StillRunningAnswers.Count).IsEqualTo(2);

        // Each answer comes well within its own limit, and there is no end to them.
        var endless = client.RoundTripAsync("tools/call", new JsonObject { ["name"] = "endless" });
        await clock.AdvanceUntilAsync(Task.WhenAny(endless), TimeSpan.FromSeconds(25));

        await Assert.That((await Assert.ThrowsAsync<TimeoutException>(() => endless))!.Message).Contains("still ran");

        var silent = client.RoundTripAsync("tools/call", new JsonObject { ["name"] = "silent" });
        await clock.AdvanceUntilAsync(Task.WhenAny(silent), limit + TimeSpan.FromSeconds(1));

        await Assert.That((await Assert.ThrowsAsync<TimeoutException>(() => silent))!.Message).Contains("went unanswered");
    }

    /// <summary>
    /// A start of the published binary in any mode but stdio becomes a background over this PC's own data root and
    /// opens its page in the person's browser. A client that only speaks MCP over stdio needs no other mode.
    /// </summary>
    [Test]
    public async Task TheSuitesStdioClientNeverStartsThePublishedBinaryAsAPersonsStart()
    {
        var refusal = RawStdioClient.RefusalFor(PublishedSlice.Executable, []);

        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!).Contains(Program.McpArgument);
        await Assert.That(RawStdioClient.RefusalFor(PublishedSlice.Executable, ["--sessions"])).IsNotNull();
        await Assert.That(RawStdioClient.RefusalFor(PublishedSlice.Executable, ["--write-address", "address.txt"])).IsNotNull();

        // Every mode that serves stdio is started, and so is anything that is not the published binary.
        await Assert.That(RawStdioClient.RefusalFor(PublishedSlice.Executable, PublishedSlice.Mcp)).IsNull();
        // Not a mode of this version, so it is refused too.
        await Assert.That(RawStdioClient.RefusalFor(PublishedSlice.Executable, ["--host", @"\\.\pipe\x"])).IsNotNull();
        await Assert.That(RawStdioClient.RefusalFor(PublishedSlice.Executable, [Program.SweepArgument])).IsNull();
        await Assert.That(RawStdioClient.RefusalFor(Path.Combine(Environment.SystemDirectory, "cmd.exe"), [])).IsNull();

        // Start asks before it starts anything. Read as text and never run: a Start that no longer asked would
        // open the page on the person's screen.
        var source = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "tests", "BrowserAI.Tests", "Harness", "RawStdioClient.cs"));
        var start = source.IndexOf("public static async Task<RawStdioClient> StartAsync(", StringComparison.Ordinal);
        var asks = source.IndexOf("RefusalFor(command, arguments)", start, StringComparison.Ordinal);
        var launches = source.IndexOf("JobLauncher.Start(", start, StringComparison.Ordinal);

        await Assert.That(start).IsGreaterThanOrEqualTo(0);
        await Assert.That(asks).IsGreaterThan(start);
        await Assert.That(launches).IsGreaterThan(asks);
    }

    /// <summary>
    /// Without the Common-Controls dependency a process draws the message boxes from version 5 of
    /// <c>comctl32</c>, with no visual styles, and nothing at compile time says so.
    /// </summary>
    /// <remarks>
    /// It reads the built file and not <c>app.manifest</c>: a project that no longer named the manifest would
    /// leave that file in the tree, saying the right thing about a binary without it. The control is the test
    /// probe, whose manifest declares no common controls, so that a reader that finds nothing is noticed.
    /// </remarks>
    [Test]
    public async Task TheOneExecutablesEmbeddedManifestDeclaresCommonControlsLongPathsAndPerMonitorV2()
    {
        await DeclaresWhatItsWindowsNeedAsync(BuiltBesideTheTestHost());

        // The control: the probe's manifest is found and declares no common controls.
        var probe = EmbeddedManifest.Of(Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"));

        await Assert.That(probe is null ? "the test probe carries no RT_MANIFEST" : string.Empty).IsEmpty();
        await Assert.That(probe!).Contains("<assembly");
        await Assert.That(probe!.Contains("Microsoft.Windows.Common-Controls", StringComparison.Ordinal)).IsFalse();
    }

    /// <summary>The published program is linked anew, so it is read as well.</summary>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedExecutableIsAWindowsSubsystemBinaryWithTheSameManifest()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        await Assert.That(await PeSubsystem.OfAsync(PublishedSlice.Executable)).IsEqualTo(PeSubsystem.WindowsGui);
        await DeclaresWhatItsWindowsNeedAsync(PublishedSlice.Executable);
    }

    private static async Task DeclaresWhatItsWindowsNeedAsync(string binary)
    {
        var manifest = EmbeddedManifest.Of(binary);

        await Assert.That(manifest is null ? $"{binary} carries no RT_MANIFEST at all" : string.Empty).IsEmpty();

        // By name and by version: a 5.0.0.0 entry would satisfy a name-only check and bind the wrong library.
        var declared = manifest!;

        await Assert.That(declared).Contains("Microsoft.Windows.Common-Controls");
        await Assert.That(declared).Contains("6.0.0.0");
        await Assert.That(declared).Contains("6595b64144ccf1df");

        await Assert.That(declared).Contains("<longPathAware");
        await Assert.That(declared).Contains("true</longPathAware>");

        await Assert.That(declared).Contains("<dpiAwareness");
        await Assert.That(declared).Contains("PerMonitorV2</dpiAwareness>");

        // Never elevation: BrowserAI installs per user, so nothing it does needs a UAC prompt.
        await Assert.That(declared).Contains("asInvoker");
    }

    /// <summary>
    /// <c>ShellExecuteW</c> may hand a call to a shell extension that needs a single-threaded apartment, so the
    /// product makes a thread for it that asks for one.
    /// </summary>
    /// <remarks>
    /// <c>[STAThread]</c> does not do that: on an asynchronous <c>Main</c> it leaves the thread in the
    /// multithreaded apartment. The published binary is asked, because the suite's own host is CoreCLR and says
    /// nothing about NativeAOT. <c>--report</c> reads state, writes the report and exits.
    /// </remarks>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedConfigurationAppRunsInASingleThreadedApartment()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        using var output = await ScratchDirectory.CreateAsync("app-apartment");

        var report = Path.Combine(output.Path, "report.json");

        // `--report` reads every app's settings through RegisterAI. A build that is not installed takes the
        // folders its arguments name. The child's environment names other scratch folders, so that a start that
        // dropped the arguments reads those and never the person's own. The environment is set on the child only.
        var environment = (await ScratchHomes.CreateAsync(Path.Combine(output.Path, "inherited"))).In(PublishedSlice.InheritedEnvironment());
        var homes = await ScratchHomes.CreateAsync(Path.Combine(output.Path, "handed"));

        // On a private desktop: this is a Windows-subsystem binary, for which CreateNoWindow does nothing, so
        // only the app's own order of work keeps a window from the screen.
        using var desktop = PrivateDesktop.Create("app-report");
        using var job = JobObject.CreateKillOnClose();
        var asking = Stopwatch.StartNew();
        var written = await reportAsync();

        // The program stops a RegisterAI that is not done in its time, which happens on a busy PC. The report then has
        // no app in it, so it is asked for again.
        while (written.Contains("it did not finish in time and was stopped", StringComparison.Ordinal) && asking.Elapsed < TestDefaults.ProcessHang)
        {
            Patience.AskedAgain("--report, which asks RegisterAI", ProcessBounds.RegisterAiBudget);
            written = await reportAsync();
        }

        using var document = JsonDocument.Parse(written);

        // A report from this build, with the field in it.
        await Assert.That(document.RootElement.GetProperty("schemaVersion").GetInt32())
            .IsEqualTo(StatusReport.SchemaVersion);

        await Assert.That(document.RootElement.GetProperty("apartment").GetString()).IsEqualTo("STA");

        // Without an answer of RegisterAI the loop below would look at nothing.
        await Assert.That(document.RootElement.GetProperty("unanswered").GetString()).IsNull();
        await Assert.That(document.RootElement.GetProperty("clients").GetArrayLength()).IsGreaterThan(0);

        // Each client this PC has was read in the home the arguments named.
        List<string> elsewhere = [];

        foreach (var client in document.RootElement.GetProperty("clients").EnumerateArray())
        {
            if (!client.GetProperty("clientFound").GetBoolean())
            {
                continue;
            }

            var key = client.GetProperty("key").GetString();
            var file = client.GetProperty("userScope").GetProperty("file").GetString();

            if (file is null || !homes.Environment.Values.Any(home => file.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            {
                elsewhere.Add($"{key} was read in '{file}', and the arm named {homes.Homes}");
            }
        }

        await Assert.That(string.Join("; ", elsewhere)).IsEmpty();

        async Task<string> reportAsync()
        {
            using var process = await desktop.LaunchAsync(
                job,
                PublishedSlice.Executable,
                ["--report", report, .. homes.Homes.Arguments],
                Environment.CurrentDirectory,
                environment);

            var drained = Task.WhenAll(
                process.StandardOutput.CopyToAsync(Stream.Null),
                process.StandardError.CopyToAsync(Stream.Null));

            await Assert.That(await process.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
            await drained;

            await Assert.That(process.TryReadExitCode()).IsEqualTo(0);
            await Assert.That(File.Exists(report)).IsTrue();

            return await File.ReadAllTextAsync(report);
        }
    }

    /// <summary>
    /// The executable that building this suite puts beside the test host, in either configuration, because the
    /// suite's project refers to the product's.
    /// </summary>
    private static string BuiltBesideTheTestHost()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "BrowserAI.exe");

        return File.Exists(path)
            ? path
            : throw new FileNotFoundException(
                $"'{path}' is not there. Building tests/BrowserAI.Tests/BrowserAI.Tests.csproj, in either configuration, copies the product's executable there: "
                + "build that project, and where a build has just run, src/BrowserAI/BrowserAI.csproj no longer builds an executable of that name.",
                path);
    }
}
