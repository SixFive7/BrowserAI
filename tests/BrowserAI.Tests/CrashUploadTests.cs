// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The minidump a crash leaves in a Chromium session's profile has nowhere to go: the
/// session's crash handler is given no upload address, and its database allows no upload.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 133 a of 2026-10-13, in his words verbatim:</b> <i>"133 a"</i>. A
/// Chromium that crashes writes a minidump of the crashed process into the profile although
/// Playwright passes <c>--disable-breakpad</c>, and the memory in it may hold a login's
/// state. Measured 2026-12-25 at Chrome for Testing 160.0.8195.19
/// (<see href="../../internals/kb/chromium/profiles.md#a-crashs-minidump-stays-in-the-profile-and-nothing-sends-it-anywhere----measured-2026-12-25">kb</see>):
/// Crashpad kept each dump as <c>pending</c>, tried no upload, and opened no connection.
/// </para>
/// <para>
/// <b>What this arm holds is why</b>, read from the started browser and its profile and never
/// from a configuration: Crashpad starts its upload thread only for a handler that has
/// <c>--url</c>, and sends only while bit 0 of the options in <c>Crashpad\settings.dat</c> is
/// set. A Chromium roll that gave Chrome for Testing an upload address, or switched uploads on
/// for a new profile, would move one of the two with no error anywhere. It reads no traffic
/// and crashes nothing; the rig named in the kb does both.
/// </para>
/// <para>
/// <b>Planted red on 2026-12-26</b>, by a scratch edit never committed, with
/// <c>CHROME_CRASHPAD_SERVER_URL</c> forced onto every child: the handler's command line
/// carried <c>--url</c>. The settings file's half is held to its layout by the record built
/// in the arm, whose bit is set.
/// </para>
/// </remarks>
internal sealed class CrashUploadTests
{
    /// <summary>
    /// Against a <b>real</b> Chromium: the session's crash handler has no upload address, and
    /// the profile's crash settings allow no upload.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AgainstARealChromiumACrashsMinidumpHasNowhereToGo()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "real-crash-settings");

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose crash handler the suite reads",
            ["browser"] = ProvisionedBrowsers.Chromium,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var navigated = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite starting the session's browser",
            ["url"] = "data:text/html,<p>crash settings</p>",
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

        var executable = Path.Combine(BrowserAiPaths.BrowsersDirectory, $"chromium-{BrowserAiPaths.ChromiumRevision}", ProvisionedBrowsers.ExecutableWithin(ProvisionedBrowsers.Chromium)!);
        var handlers = sessions.RealSessionChildren.Single().JobProcessIds()
            .Where(pid => string.Equals(ProcessCommandLine.ImagePathOf(pid), executable, StringComparison.OrdinalIgnoreCase))
            .Select(ProcessCommandLine.Of)
            .Where(line => line?.Contains("--type=crashpad-handler", StringComparison.Ordinal) is true)
            .ToList();

        await Assert.That(handlers).IsNotEmpty().Because("the session's Chromium runs a crash handler, and a reading that found none would say nothing about its address");

        foreach (var handler in handlers)
        {
            await Assert.That(handler!).DoesNotContain("--url").Because("Crashpad uploads only for a handler that was given an address");
        }

        var settings = await ReadAsync(Path.Combine(directory, "profile", "Crashpad", "settings.dat"));

        // The control: the same file with the one bit set reads as allowing it.
        var allowing = settings.ToArray();
        allowing[OptionsOffset] |= UploadsEnabled;

        await Assert.That(AllowsUploads(allowing)).IsTrue();
        await Assert.That(AllowsUploads(settings)).IsFalse().Because($"the profile's crash settings are {Convert.ToHexString(settings)}");
    }

    /// <summary>Where Crashpad keeps its options, after a magic number and a version of four bytes each.</summary>
    private const int OptionsOffset = 8;

    /// <summary>The option that lets a report be uploaded.</summary>
    private const byte UploadsEnabled = 1;

    private static bool AllowsUploads(byte[] settings)
    {
        // "CPds" as the file spells it, least significant byte first, and the layout's one version.
        if (settings.Length != 40 || !settings.AsSpan(0, 4).SequenceEqual("sdPC"u8) || BinaryPrimitives.ReadUInt32LittleEndian(settings.AsSpan(4)) != 1)
        {
            throw new InvalidDataException($"Crashpad's settings no longer have the layout this reads: {Convert.ToHexString(settings)}");
        }

        return (settings[OptionsOffset] & UploadsEnabled) != 0;
    }

    private static async Task<byte[]> ReadAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes);
        return bytes;
    }

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
