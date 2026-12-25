// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using Microsoft.Win32;

namespace BrowserAI.Tests;

/// <summary>
/// Q294 b: the install puts its own folder on the user's PATH, where the project files
/// people have find <c>BrowserAI.exe</c> by its bare name.
/// </summary>
/// <remarks>
/// <i>Corrected 2026-12-25 (previously "a Codex project entry names <c>BrowserAI.Server.exe</c>
/// alone, and the install puts its own folder on the user's PATH")</i>, when BrowserAI stopped
/// writing project files, the maintainer's 235; the folder stays on the PATH for the files
/// that are there.
/// <i>Corrected 2026-10-03 (previously "and the Codex ownership check resolves the
/// bare name the way Codex does")</i>: that check went to RegisterAI with the switch,
/// and its arm with it; RegisterAI reports what the name finds as <c>resolvesTo</c>.
/// </remarks>
/// <remarks>
/// <para>
/// ⚠️ <b>The maintainer's decision, 2026-09-24, verbatim: <i>"Q294 b"</i>.</b> Codex
/// expands no variable in a server's command -- 0 of 48 across four spellings,
/// measured, and read in its launcher -- so no spelling of an install's path resolves
/// on another machine; a bare name does, through the PATH Codex hands the server.
/// </para>
/// <para>
/// <b>Nothing here writes the person's own PATH.</b> The hook body takes its store as a
/// required argument and these arms hand it <see cref="ScratchUserPath"/>, or a
/// registry store over a scratch key under <c>HKCU\Software</c> that the arm deletes.
/// The arms that run a real <c>Setup.exe</c> are in <c>RealInstallerTests</c>.
/// </para>
/// <para>
/// <b>Planted red 2026-09-24</b>, each against the behaviour before the change: the
/// hook with no PATH step, a store that wrote every value as <c>REG_SZ</c>, the Codex
/// classifier with no bare-name branch, and a Codex project command that was the
/// absolute path.
/// </para>
/// </remarks>
internal sealed class UserPathTests
{
    /// <summary>Two entries the person already had, as a user PATH carries them.</summary>
    private const string Theirs = @"C:\Tools;%USERPROFILE%\bin";

    /// <summary>
    /// The install hook puts its own folder on the PATH once, the uninstall hook takes
    /// exactly that entry off, and another install root's entry is never touched.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EachInstallRootPutsItsOwnFolderOnThePathAndTakesOnlyThatOff()
    {
        using var first = await ScratchDirectory.CreateAsync("user-path-root-a");
        using var second = await ScratchDirectory.CreateAsync("user-path-root-b");
        using var data = await ScratchDirectory.CreateAsync("user-path-data");

        var appA = await InstalledLayout.CreateAsync(first.Path);
        var appB = await InstalledLayout.CreateAsync(second.Path);
        var entryA = Path.GetDirectoryName(InstalledLayout.ServerIn(first.Path))!;
        var entryB = Path.GetDirectoryName(InstalledLayout.ServerIn(second.Path))!;

        // The name existing project files give, BrowserAI.exe alone, is found in that folder, so
        // they keep working (235, 2026-12-25).
        await Assert.That(File.Exists(Path.Combine(entryA, "BrowserAI.exe"))).IsTrue();

        var store = new ScratchUserPath { Value = new UserPathValue(Theirs, RegistryValueKind.ExpandString) };

        // ---- Install A: appended after a separator, kind kept, announced once.
        var installed = await HookAsync(RegistrationIntent.Install, appA, store, data.Path);

        await Assert.That(installed?.Change).IsEqualTo(UserPathChange.Added);
        await Assert.That(store.Value).IsEqualTo(new UserPathValue($"{Theirs};{entryA}", RegistryValueKind.ExpandString));
        await Assert.That(store.Announcements).IsEqualTo(1);

        // ---- An update over the same root writes nothing and announces nothing.
        var updated = await HookAsync(RegistrationIntent.Update, appA, store, data.Path);

        await Assert.That(updated?.Change).IsEqualTo(UserPathChange.AlreadyThere);
        await Assert.That(store.Writes).IsEqualTo(1);
        await Assert.That(store.Announcements).IsEqualTo(1);

        // ---- Install B beside it: its own entry, and A's untouched.
        _ = await HookAsync(RegistrationIntent.Install, appB, store, data.Path);

        await Assert.That(store.Value!.Text).IsEqualTo($"{Theirs};{entryA};{entryB}");

        // ---- Uninstall A: A's entry goes, B's and the person's stay.
        var removed = await HookAsync(RegistrationIntent.Uninstall, appA, store, data.Path);

        await Assert.That(removed?.Change).IsEqualTo(UserPathChange.Removed);
        await Assert.That(store.Value!.Text).IsEqualTo($"{Theirs};{entryB}");

        // ---- Uninstall B: the value is what it was before either install, byte for byte.
        _ = await HookAsync(RegistrationIntent.Uninstall, appB, store, data.Path);

        await Assert.That(store.Value).IsEqualTo(new UserPathValue(Theirs, RegistryValueKind.ExpandString));

        // ---- An entry the person wrote in another spelling is not the install's to take.
        var spelled = new ScratchUserPath { Value = new UserPathValue($@"{Theirs};%LOCALAPPDATA%\elsewhere\current", RegistryValueKind.ExpandString) };

        await Assert.That((await HookAsync(RegistrationIntent.Uninstall, appA, spelled, data.Path))?.Change).IsEqualTo(UserPathChange.NotThere);
        await Assert.That(spelled.Writes).IsEqualTo(0);
    }

    /// <summary>
    /// A value that ends in a separator, an empty value and no value at all each come
    /// back exactly as they were after an install and an uninstall.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnInstallAndItsUninstallLeaveThePathByteForByteAsTheyFoundIt()
    {
        const string Entry = @"C:\Users\someone\AppData\Local\BrowserAI.app\current";

        foreach (var before in new UserPathValue?[]
        {
            new(@"C:\Tools;", RegistryValueKind.ExpandString),
            new(@"C:\Tools", RegistryValueKind.String),
            new(string.Empty, RegistryValueKind.ExpandString),
            null,
        })
        {
            var store = new ScratchUserPath { Value = before };

            await Assert.That(UserPath.Add(store, Entry).Change).IsEqualTo(UserPathChange.Added);
            await Assert.That(UserPath.Segments(store.Value!.Text)).Contains(Entry);

            await Assert.That(UserPath.Remove(store, Entry).Change).IsEqualTo(UserPathChange.Removed);
            await Assert.That(store.Value).IsEqualTo(before);
        }

        // And a value created from nothing is the kind Windows gives a user PATH.
        var created = new ScratchUserPath();

        _ = UserPath.Add(created, Entry);

        await Assert.That(created.Value).IsEqualTo(new UserPathValue(Entry, RegistryValueKind.ExpandString));
    }

    /// <summary>
    /// The registry store keeps a value's kind and hands its text back unexpanded.
    /// </summary>
    /// <remarks>
    /// <b>Over a scratch key under <c>HKCU\Software</c></b>, deleted when the arm ends,
    /// because the property is the registry's and a store kept in memory cannot have it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheRegistryStoreKeepsTheKindAndTheUnexpandedText()
    {
        var subKey = $@"Software\BrowserAI.Tests\UserPath-{Guid.NewGuid():N}";
        var store = new RegistryUserPathStore(Registry.CurrentUser, subKey, announce: false);
        const string Entry = @"C:\Users\someone\AppData\Local\BrowserAI.app\current";

        try
        {
            foreach (var before in new[]
            {
                new UserPathValue(@"%SystemRoot%\x;C:\Tools", RegistryValueKind.ExpandString),
                new UserPathValue(@"C:\Tools;", RegistryValueKind.String),
            })
            {
                store.Write(before);

                await Assert.That(store.Read()).IsEqualTo(before);

                _ = UserPath.Add(store, Entry);

                await Assert.That(store.Read()?.Kind).IsEqualTo(before.Kind);
                await Assert.That(store.Read()?.Text).IsEqualTo($"{before.Text};{Entry}");

                _ = UserPath.Remove(store, Entry);

                await Assert.That(store.Read()).IsEqualTo(before);
            }

            store.Delete();

            _ = UserPath.Add(store, Entry);

            await Assert.That(store.Read()).IsEqualTo(new UserPathValue(Entry, RegistryValueKind.ExpandString));

            _ = UserPath.Remove(store, Entry);

            await Assert.That(store.Read()).IsNull();
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }
    }

    /// <summary>One hook pass, the way the hook runs it, against a scratch PATH.</summary>
    private static async Task<UserPathReport?> HookAsync(RegistrationIntent intent, string image, ScratchUserPath store, string data) =>
        (await HookRegistration.RunAsync(
            intent,
            "9.9.9",
            image,
            new FakeRegisterAi(),
            new LocalAppDataPaths(data),
            store,
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            silent: true,
            ask: _ => Task.FromResult(false),
            clients: [RegistrationClient.ClaudeCode])).PathEntry;
}
