// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// A descriptor an older BrowserAI left in Playwright's server registry is removed
/// once its browser has gone, and nothing else in that directory is touched.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every arm plants its registry in scratch</b> and hands the directory to the
/// class, so nothing here reads or writes the real
/// <c>%LOCALAPPDATA%\ms-playwright\b</c>.
/// </para>
/// <para>
/// <b>The pipes are real.</b> A live browser's is one this test serves itself under
/// a name of its own, and a gone one's is a name nobody serves, so the arm reads the
/// same listing of <c>\\.\pipe\</c> the product reads.
/// </para>
/// </remarks>
internal sealed class ServerRegistryResidueTests
{
    /// <summary>
    /// Of eight planted files, the three that are a BrowserAI's descriptor of a browser
    /// that has gone are removed, and the other five stay.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADescriptorAnOlderBrowserAiLeftGoesOnceItsBrowserHasGoneAndNothingElseIsTouched()
    {
        using var scratch = await ScratchDirectory.CreateAsync("registry-residue");
        using var records = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => _ = builder.AddProvider(records));

        var registry = Path.Combine(scratch.Path, "b");
        _ = Directory.CreateDirectory(registry);

        var livePipe = PipeNobodyServes();
        using var served = NamedPipes.CreateStreamServer(livePipe);

        var library = PayloadLibrary(scratch.Path);

        // Gone, and a BrowserAI's: the shape every version up to 2.0.0 wrote, the
        // second client's title upstream gives, and the library spelled with
        // forward slashes and a trailing one.
        var gone = await PlantAsync(registry, ServerRegistryResidue.ClientName, library, PipeNobodyServes());
        var goneSecond = await PlantAsync(registry, ServerRegistryResidue.ClientName + " (2)", library, PipeNobodyServes());
        var goneSlashes = await PlantAsync(registry, ServerRegistryResidue.ClientName, library.Replace('\\', '/') + "/", PipeNobodyServes());

        // Kept: a browser that is still up, another program's descriptor of a gone
        // browser, a BrowserAI title over a library that is no payload's, a
        // WebSocket endpoint, and a file that is not a descriptor at all.
        var live = await PlantAsync(registry, ServerRegistryResidue.ClientName, library, livePipe);
        var otherTitle = await PlantAsync(registry, "playwright-cli", library, PipeNobodyServes());
        var otherLibrary = await PlantAsync(registry, ServerRegistryResidue.ClientName, Path.Combine(scratch.Path, "elsewhere", "node_modules", "playwright-core"), PipeNobodyServes());
        var webSocket = await PlantAsync(registry, ServerRegistryResidue.ClientName, library, "ws://127.0.0.1:1/residue");
        var notADescriptor = Path.Combine(registry, "browser@notadescriptor");
        await File.WriteAllTextAsync(notADescriptor, "not a descriptor");

        var result = await new ServerRegistryResidue(registry, factory.CreateLogger<ServerRegistryResidueTests>()).RemoveAsync();

        await Assert.That(File.Exists(gone)).IsFalse();
        await Assert.That(File.Exists(goneSecond)).IsFalse();
        await Assert.That(File.Exists(goneSlashes)).IsFalse();

        await Assert.That(File.Exists(live)).IsTrue();
        await Assert.That(File.Exists(otherTitle)).IsTrue();
        await Assert.That(File.Exists(otherLibrary)).IsTrue();
        await Assert.That(File.Exists(webSocket)).IsTrue();
        await Assert.That(File.Exists(notADescriptor)).IsTrue();

        await Assert.That(result).IsEqualTo(new ServerRegistryResidueResult(Listed: 8, Removed: 3, Failed: 0));
        await Assert.That(records.Logged("Removed 3 of the 8 file(s)")).IsTrue();
    }

    /// <summary>A registry directory that does not exist is no failure and removes nothing.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARegistryThatIsNotThereIsNoFailure()
    {
        using var scratch = await ScratchDirectory.CreateAsync("registry-residue-absent");
        using var records = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => _ = builder.AddProvider(records));

        var result = await new ServerRegistryResidue(Path.Combine(scratch.Path, "b"), factory.CreateLogger<ServerRegistryResidueTests>()).RemoveAsync();

        await Assert.That(result).IsEqualTo(new ServerRegistryResidueResult(Listed: 0, Removed: 0, Failed: 0));
        await Assert.That(records.Records.Any(record => record.Level >= LogLevel.Warning)).IsFalse();
        await Assert.That(records.Logged("Removed 0 of the 0 file(s)")).IsTrue();
    }

    /// <summary>
    /// A descriptor that cannot be removed is a warning naming it, and the others
    /// still go.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADescriptorThatCannotBeRemovedIsNamedAndTheOthersStillGo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("registry-residue-held");
        using var records = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => _ = builder.AddProvider(records));

        var registry = Path.Combine(scratch.Path, "b");
        _ = Directory.CreateDirectory(registry);

        var library = PayloadLibrary(scratch.Path);
        var held = await PlantAsync(registry, ServerRegistryResidue.ClientName, library, PipeNobodyServes());
        var free = await PlantAsync(registry, ServerRegistryResidue.ClientName, library, PipeNobodyServes());

        ServerRegistryResidueResult result;

        // Open for reading with no delete sharing, which lets the class read the
        // file and refuses it the delete.
        await using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous))
        {
            result = await new ServerRegistryResidue(registry, factory.CreateLogger<ServerRegistryResidueTests>()).RemoveAsync();
        }

        await Assert.That(File.Exists(held)).IsTrue();
        await Assert.That(File.Exists(free)).IsFalse();
        await Assert.That(result).IsEqualTo(new ServerRegistryResidueResult(Listed: 2, Removed: 1, Failed: 1));
        await Assert.That(records.Records.Any(record => record.Level is LogLevel.Warning && record.Message.Contains(held, StringComparison.Ordinal))).IsTrue();
    }

    /// <summary>
    /// A descriptor in the shape <c>playwright-core</c> 1.66.0-alpha-2026-11-09 writes it,
    /// with the fields it writes.
    /// </summary>
    /// <param name="title">Its <c>title</c>.</param>
    /// <param name="library">Its <c>playwrightLib</c>.</param>
    /// <param name="endpoint">Its <c>endpoint</c>.</param>
    /// <returns>The descriptor's text.</returns>
    internal static string Descriptor(string title, string library, string endpoint) =>
        new JsonObject
        {
            ["playwrightVersion"] = "1.66.0-alpha-2026-11-09",
            ["playwrightLib"] = library,
            ["title"] = title,
            ["browser"] = new JsonObject
            {
                ["guid"] = "browser@" + Guid.NewGuid().ToString("N"),
                ["browserName"] = "chromium",
                ["launchOptions"] = new JsonObject(),
                ["userDataDir"] = Path.Combine(Path.GetTempPath(), "residue-profile"),
            },
            ["endpoint"] = endpoint,
            ["workspaceDir"] = Path.GetTempPath(),
        }.ToJsonString();

    /// <summary>The <c>playwright-core</c> of a payload under a scratch install.</summary>
    /// <param name="root">The scratch directory.</param>
    /// <returns>The library's path.</returns>
    internal static string PayloadLibrary(string root) =>
        Path.Combine(root, "BrowserAI.app", "current", "payload", "mcp", "node_modules", "playwright-core");

    /// <summary>A pipe name in the shape upstream gives a browser's server, which nobody serves.</summary>
    /// <returns>The full pipe name.</returns>
    internal static string PipeNobodyServes() => $@"\\.\pipe\pw-residue-browser-{Guid.NewGuid():N}";

    /// <summary>Writes one descriptor into a registry directory, under the name upstream gives the file.</summary>
    /// <param name="registry">The registry directory.</param>
    /// <param name="title">Its <c>title</c>.</param>
    /// <param name="library">Its <c>playwrightLib</c>.</param>
    /// <param name="endpoint">Its <c>endpoint</c>.</param>
    /// <returns>The file's path.</returns>
    internal static async Task<string> PlantAsync(string registry, string title, string library, string endpoint)
    {
        var file = Path.Combine(registry, "browser@" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(file, Descriptor(title, library, endpoint));
        return file;
    }
}
