// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A session's profile folder is one a browser can use before the browser is started, and the
/// one its Chromium really runs on after.
/// </summary>
/// <remarks>
/// The refusals an agent reads for either are provoked in <see cref="ErrorCatalogueTests"/>.
/// </remarks>
internal sealed class ProfileFolderTests
{
    /// <summary>
    /// A folder that can be used is left as it was, a missing one is made, and one that refuses
    /// this account or whose name a file has is answered with what Windows said.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AProfileFolderIsAskedByMakingAFileInItAndLeavingNone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("profile-folder");

        var profile = Path.Combine(scratch.Path, "profile");

        await Assert.That(await ProfileFolder.WhyUnusableAsync(profile)).IsNull();
        await Assert.That(Directory.Exists(profile)).IsTrue();
        await Assert.That(Directory.EnumerateFileSystemEntries(profile)).IsEmpty();

        using (DirectoryDenial.Apply(profile, FileSystemRights.CreateFiles, InheritanceFlags.None, PropagationFlags.None))
        {
            await Assert.That(await ProfileFolder.WhyUnusableAsync(profile)).IsNotNull();
        }

        await Assert.That(await ProfileFolder.WhyUnusableAsync(profile)).IsNull();

        var occupied = Path.Combine(scratch.Path, "occupied");
        await File.WriteAllTextAsync(occupied, "no folder");

        await Assert.That(await ProfileFolder.WhyUnusableAsync(occupied)).IsNotNull();
    }

    /// <summary>
    /// Against a <b>real</b> Chromium: a running session's profile folder holds the browser's lock
    /// file, and the browser's own process names that folder.
    /// </summary>
    /// <remarks>
    /// <b>Both halves of what a browser on another profile is told apart by.</b> Without the lock
    /// file every healthy session would be asked for its window at each call, and without the
    /// window's title a policy that moves the profile would be seen by nothing.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AgainstARealChromiumASessionsBrowserIsOnTheSessionsOwnProfile()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "own-profile");
        var profile = Path.Combine(directory, SessionLayout.ProfileFolderName);

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose profile folder the suite looks at",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
        await Assert.That(ProfileFolder.HoldsAChromium(profile)).IsFalse().Because("no browser has been started yet");

        var navigated = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite starting the session's browser",
            ["url"] = "data:text/html,<h1>ok</h1>",
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));
        await Assert.That(ProfileFolder.HoldsAChromium(profile)).IsTrue();

        var window = MessageWindows.FindExactly(MessageWindows.ChromiumSingletonClass, profile);

        await Assert.That(window).IsNotEqualTo(nint.Zero);

        // The process of that window, asked the way the product asks it: the folder it names is
        // the session's, and it is the one it names.
        var named = ProfileFolder.OfTheChromium(MessageWindows.ProcessIdOf(window));

        await Assert.That(string.Equals(named, profile, StringComparison.OrdinalIgnoreCase)).IsTrue().Because($"the browser names '{named}'");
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
