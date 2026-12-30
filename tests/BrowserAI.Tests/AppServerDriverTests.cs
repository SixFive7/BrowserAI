// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The scripts that <see cref="ClientReconnectTests"/> puts around a real AI app, in <c>Harness/RealApps</c>. The driver
/// of the Codex app-server, <c>appserver.js</c>, says how the app-server ended and leaves with it. The one that stands
/// between an app and BrowserAI, <c>shim.js</c>, starts the server as it was told.
/// </summary>
/// <remarks>
/// <see cref="ClientReconnectTests"/> reads the end of the app-server from the driver's log. The app-server here is a
/// stand-in: the payload's node, which takes the driver's first argument, <c>app-server</c>, for the name of a script in
/// the working folder.
/// </remarks>
internal sealed class AppServerDriverTests
{
    private const string LeftAfterItsInput = "APPSERVER EXIT code=0";
    private const string LeftEarly = "APPSERVER EXIT EARLY code=0";
    private const string WasEnded = "KILLING the app-server";

    /// <summary>
    /// Answers every request. Then it leaves at the end of its input, or right after the first answer, or not
    /// at all.
    /// </summary>
    private const string StandIn = """
        const shape = process.env.STAND_IN;
        let text = '';
        process.stdin.on('data', (chunk) => {
          text += chunk;
          let cut;
          while ((cut = text.indexOf('\n')) >= 0) {
            const request = JSON.parse(text.slice(0, cut));
            text = text.slice(cut + 1);
            process.stdout.write(JSON.stringify({ id: request.id, result: { said: 'hello' } }) + '\n', () => {
              if (shape === 'leaves early') process.exit(0);
            });
          }
        });
        if (shape === 'stays') setInterval(() => {}, 1000);
        """;

    /// <param name="shape">What the stand-in does after its answer.</param>
    /// <param name="ending">The one end the driver may write.</param>
    [Test]
    [Arguments("leaves", LeftAfterItsInput)]
    [Arguments("leaves early", LeftEarly)]
    [Arguments("stays", WasEnded)]
    public async Task TheDriverSaysHowTheAppServerEndedAndLeavesWithIt(string shape, string ending)
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var work = await ScratchDirectory.CreateAsync("app-server-driver");

        var log = Path.Combine(work.Path, "driver.log");
        var goOn = Path.Combine(work.Path, "go-on");
        var fallback = shape is "stays" ? TimeSpan.FromMilliseconds(1) : TestDefaults.ProcessHang * 2;

        await File.WriteAllTextAsync(Path.Combine(work.Path, "app-server"), StandIn);

        // The driver waits for this file after the answer. Where the stand-in leaves early it never comes, so
        // only the exit can end that driver.
        if (ending is not LeftEarly)
        {
            await File.WriteAllTextAsync(goOn, string.Empty);
        }

        var steps = new JsonArray(
            new JsonObject { ["m"] = "initialize", ["p"] = new JsonObject() },
            new JsonObject { ["until"] = goOn }).ToJsonString();

        using var driver = await ClientRun.StartAsync(
            RepositoryPayload.Layout.NodeExecutable,
            work.Path,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["CODEX_EXE"] = RepositoryPayload.Layout.NodeExecutable,
                ["DRIVER_LOG"] = log,
                ["DRIVER_KILL_AFTER_MS"] = fallback.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture),
                ["STAND_IN"] = shape,
            },
            [Rig("appserver.js"), steps]);

        await Assert.That(await driver.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue()
            .Because($"the driver leaves when its app-server has gone, and at the latest after its fallback. {await driver.SaidAsync()}");

        var said = await File.ReadAllTextAsync(log);
        string[] ends = [LeftAfterItsInput, LeftEarly, WasEnded];

        await Assert.That(string.Join(", ", ends.Where(end => said.Contains(end, StringComparison.Ordinal)))).IsEqualTo(ending).Because(said);
    }

    /// <summary>
    /// A server behind the shim gets the arguments it was given, also where one has a space in it. Cut in two, the data
    /// root of a relay would be another folder, and a relay deletes old logs in its own.
    /// </summary>
    [Test]
    public async Task AServerBehindTheShimGetsItsArgumentsWhole()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var work = await ScratchDirectory.CreateAsync("shim-arguments");

        var got = Path.Combine(work.Path, "got.json");
        var server = Path.Combine(work.Path, "server.js");
        var app = Path.Combine(work.Path, "app.js");
        string[] arguments = ["--data-root", Path.Combine(work.Path, "a folder"), "--pipe", "a-pipe"];

        await File.WriteAllTextAsync(server, "require('fs').writeFileSync(process.argv[2], JSON.stringify(process.argv.slice(3)));");

        // The shim ends its server when its input closes, so an app that keeps that open stands before it.
        await File.WriteAllTextAsync(
            app,
            "require('child_process').spawn(process.execPath, [process.argv[2]], { stdio: ['pipe', 'inherit', 'inherit'], windowsHide: true }).on('exit', code => process.exit(code));");

        using var shim = await ClientRun.StartAsync(
            RepositoryPayload.Layout.NodeExecutable,
            work.Path,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SHIM_SERVER"] = RepositoryPayload.Layout.NodeExecutable,
                ["SHIM_SERVER_ARGS"] = JsonSerializer.Serialize<string[]>([server, got, .. arguments]),
                ["SHIM_LOGDIR"] = work.Path,
            },
            [app, Rig("shim.js")]);

        await Assert.That(await shim.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue()
            .Because($"the shim leaves when its server has gone. {await shim.SaidAsync()}");
        await Assert.That(File.Exists(got)).IsTrue().Because(await shim.SaidAsync());
        await Assert.That(JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(got))!).IsEquivalentTo(arguments);
    }

    private static string Rig(string script) =>
        Path.Combine(RepositoryLayout.Root.FullName, "tests", "BrowserAI.Tests", "Harness", "RealApps", script);
}
