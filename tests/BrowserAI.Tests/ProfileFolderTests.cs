// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A session's profile folder is one a browser can use before the browser is started, and the one
/// its Chromium really runs on after.
/// </summary>
internal sealed class ProfileFolderTests
{
    /// <summary>
    /// A folder that can be used is left as it was, a missing one is made, and one that refuses this
    /// account or whose name a file has is answered with what Windows said.
    /// </summary>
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
    /// The profile folder of a new session holds its logins, so it lets in its user, Windows and the administrators and
    /// nobody else, whatever the folder around it allows. The session's other folders follow that one: an agent whose
    /// commands run as another account has to read what the session saves.
    /// </summary>
    /// <remarks>
    /// The folder around it lets every signed-in account change everything, as a folder in the root of a drive does.
    /// </remarks>
    [Test]
    public async Task TheProfileOfANewSessionIsOpenToItsUserAloneAndTheOtherFoldersAreAsTheOneAroundThem()
    {
        using var scratch = await ScratchDirectory.CreateAsync("profile-rights");

        LetEverybodyIn(scratch.Path);

        var session = SessionPath.For(Path.Combine(scratch.Path, "session"));

        await SessionLayout.CreateAsync(session);

        var profile = Path.Combine(session.FullPath, SessionLayout.ProfileFolderName);
        var rights = new DirectoryInfo(profile).GetAccessControl();

        await Assert.That(rights.AreAccessRulesProtected).IsTrue().Because("the folder around it still hands its rights down");
        await Assert.That(WhoMayOpen(rights)).IsEquivalentTo(ThisUserAlone());

        // What a browser makes in it has the same rights.
        var made = Directory.CreateDirectory(Path.Combine(profile, "Default", "Network"));
        var cookies = Path.Combine(made.FullName, "Cookies");

        await File.WriteAllTextAsync(cookies, "a login");

        await Assert.That(WhoMayOpen(made.GetAccessControl())).IsEquivalentTo(ThisUserAlone());
        await Assert.That(WhoMayOpen(new FileInfo(cookies).GetAccessControl())).IsEquivalentTo(ThisUserAlone());

        // The control: the others let everybody in, as the folder around them does.
        foreach (var other in (string[])[string.Empty, SessionLayout.OutputFolderName, SessionLayout.DownloadsFolderName])
        {
            await Assert.That(WhoMayOpen(new DirectoryInfo(Path.Combine(session.FullPath, other)).GetAccessControl())).Contains(Everybody.Value).Because($"'{other}'");
        }

        // A session that is renamed keeps them, and one that is destroyed goes whole.
        var renamed = Path.Combine(scratch.Path, "renamed");

        Directory.Move(session.FullPath, renamed);

        await Assert.That(WhoMayOpen(new DirectoryInfo(Path.Combine(renamed, SessionLayout.ProfileFolderName)).GetAccessControl())).IsEquivalentTo(ThisUserAlone());

        List<string> left = [];

        await TreeDelete.RemoveAsync(renamed, left);

        await Assert.That(left).IsEmpty();
        await Assert.That(Directory.Exists(renamed)).IsFalse();
    }

    /// <summary>
    /// A profile folder that is gone by the time a browser starts is made again with the same rights. One that is
    /// there keeps those it has: somebody may have given them on purpose.
    /// </summary>
    [Test]
    public async Task AProfileFolderThatIsMadeAgainIsPrivateTooAndOneThatIsThereKeepsItsRights()
    {
        using var scratch = await ScratchDirectory.CreateAsync("profile-rights-kept");

        LetEverybodyIn(scratch.Path);

        // With a missing parent, which has the rights of the folder around it.
        var missing = Path.Combine(scratch.Path, "gone", "profile");

        await Assert.That(await ProfileFolder.WhyUnusableAsync(missing)).IsNull();
        await Assert.That(WhoMayOpen(new DirectoryInfo(missing).GetAccessControl())).IsEquivalentTo(ThisUserAlone());
        await Assert.That(WhoMayOpen(new DirectoryInfo(Path.Combine(scratch.Path, "gone")).GetAccessControl())).Contains(Everybody.Value);

        var there = Directory.CreateDirectory(Path.Combine(scratch.Path, "there", "profile"));
        var before = there.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);

        await Assert.That(await ProfileFolder.WhyUnusableAsync(there.FullName)).IsNull();
        await Assert.That(new DirectoryInfo(there.FullName).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access)).IsEqualTo(before);
        await Assert.That(before).Contains(";;;AU)");
    }

    /// <summary>
    /// A running session's profile folder holds the browser's lock file, and the browser's own process
    /// names that folder.
    /// </summary>
    /// <remarks>
    /// Without the lock file every healthy session would be asked for its window at each call, and
    /// without the window's title nothing would see a policy that moves the profile.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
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

        // A browser that runs on it has let nobody else in.
        await Assert.That(new DirectoryInfo(profile).GetAccessControl().AreAccessRulesProtected).IsTrue();
        await Assert.That(WhoMayOpen(new DirectoryInfo(profile).GetAccessControl())).IsEquivalentTo(ThisUserAlone());

        var window = MessageWindows.FindExactly(MessageWindows.ChromiumSingletonClass, profile);

        await Assert.That(window).IsNotEqualTo(nint.Zero);

        // The process of that window is asked the way the product asks it.
        var named = ProfileFolder.OfTheChromium(MessageWindows.ProcessIdOf(window));

        await Assert.That(string.Equals(named, profile, StringComparison.OrdinalIgnoreCase)).IsTrue().Because($"the browser names '{named}'");
    }

    private static SecurityIdentifier Everybody { get; } = new(WellKnownSidType.AuthenticatedUserSid, domainSid: null);

    /// <summary>Lets every signed-in account change what is in a folder, and hands that down.</summary>
    private static void LetEverybodyIn(string directory)
    {
        var folder = new DirectoryInfo(directory);
        var security = folder.GetAccessControl();

        security.AddAccessRule(new FileSystemAccessRule(
            Everybody,
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        folder.SetAccessControl(security);
    }

    private static string[] ThisUserAlone()
    {
        using var identity = WindowsIdentity.GetCurrent();

        return
        [
            identity.User!.Value,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null).Value,
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, domainSid: null).Value,
        ];
    }

    /// <summary>Every account and group a file or folder lets in, by SID.</summary>
    private static string[] WhoMayOpen(FileSystemSecurity security)
    {
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();

        return [.. rules.Select(rule => rule.IdentityReference.Value).Distinct(StringComparer.Ordinal)];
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
