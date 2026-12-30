// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using Microsoft.Win32;

namespace BrowserAI.Tests;

/// <summary>
/// The install puts its own folder on the user's PATH, so that a project file can name <c>BrowserAI.exe</c>
/// without a path.
/// </summary>
/// <remarks>
/// Codex (0.180.0-alpha.5.1) expands no variable in a server's command, so no spelling of an install's path works
/// on another PC. A bare name does, through the PATH Codex gives the server. Nothing here writes the user's own
/// PATH: the hook gets <see cref="ScratchUserPath"/>, or a store over a scratch key under <c>HKCU\Software</c>.
/// <c>RealInstallerTests</c> runs a real <c>Setup.exe</c>.
/// </remarks>
internal sealed class UserPathTests
{
    /// <summary>Two entries the user already had.</summary>
    private const string Theirs = @"C:\Tools;%USERPROFILE%\bin";

    /// <summary>
    /// The install hook puts its own folder on the PATH once, the uninstall hook takes exactly that entry off, and
    /// the entry of another install stays.
    /// </summary>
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

        // The bare name in a project file is found in that folder.
        await Assert.That(File.Exists(Path.Combine(entryA, "BrowserAI.exe"))).IsTrue();

        var store = new ScratchUserPath { Value = new UserPathValue(Theirs, RegistryValueKind.ExpandString) };

        // Install A: added at the end, the kind kept, announced once.
        var installed = await HookAsync(RegistrationIntent.Install, appA, store, data.Path);

        await Assert.That(installed?.Change).IsEqualTo(UserPathChange.Added);
        await Assert.That(store.Value).IsEqualTo(new UserPathValue($"{Theirs};{entryA}", RegistryValueKind.ExpandString));
        await Assert.That(store.Announcements).IsEqualTo(1);

        // An update of the same install writes and announces nothing.
        var updated = await HookAsync(RegistrationIntent.Update, appA, store, data.Path);

        await Assert.That(updated?.Change).IsEqualTo(UserPathChange.AlreadyThere);
        await Assert.That(store.Writes).IsEqualTo(1);
        await Assert.That(store.Announcements).IsEqualTo(1);

        // Install B beside it: its own entry, and A's stays.
        _ = await HookAsync(RegistrationIntent.Install, appB, store, data.Path);

        await Assert.That(store.Value!.Text).IsEqualTo($"{Theirs};{entryA};{entryB}");

        // Uninstall A: B's entry and the user's stay.
        var removed = await HookAsync(RegistrationIntent.Uninstall, appA, store, data.Path);

        await Assert.That(removed?.Change).IsEqualTo(UserPathChange.Removed);
        await Assert.That(store.Value!.Text).IsEqualTo($"{Theirs};{entryB}");

        // Uninstall B: the value is what it was before either install.
        _ = await HookAsync(RegistrationIntent.Uninstall, appB, store, data.Path);

        await Assert.That(store.Value).IsEqualTo(new UserPathValue(Theirs, RegistryValueKind.ExpandString));

        // An entry the user wrote in another spelling is not the install's to take.
        var spelled = new ScratchUserPath { Value = new UserPathValue($@"{Theirs};%LOCALAPPDATA%\elsewhere\current", RegistryValueKind.ExpandString) };

        await Assert.That((await HookAsync(RegistrationIntent.Uninstall, appA, spelled, data.Path))?.Change).IsEqualTo(UserPathChange.NotThere);
        await Assert.That(spelled.Writes).IsEqualTo(0);
    }

    /// <summary>
    /// A value that ends in a separator, an empty value and no value at all come back exactly as they were after an
    /// install and an uninstall.
    /// </summary>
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

        // A value made from nothing has the kind Windows gives a user PATH.
        var created = new ScratchUserPath();

        _ = UserPath.Add(created, Entry);

        await Assert.That(created.Value).IsEqualTo(new UserPathValue(Entry, RegistryValueKind.ExpandString));
    }

    /// <summary>
    /// A folder with a semicolon in its name cannot be one entry: it would be added again at each update and never be
    /// found at an uninstall. So nothing is written, and the report says why.
    /// </summary>
    [Test]
    public async Task AFolderThatTakesTwoEntriesIsNotPutOnThePath()
    {
        const string Entry = @"D:\Data;Local\BrowserAI.app\current";

        var before = new UserPathValue(Theirs, RegistryValueKind.ExpandString);
        var store = new ScratchUserPath { Value = before };

        for (var hook = 0; hook < 2; hook++)
        {
            var report = UserPath.Add(store, Entry);

            await Assert.That(report.Change).IsEqualTo(UserPathChange.Failed);
            await Assert.That(report.Detail).StartsWith($"Could not put '{Entry}' on the PATH at ").And.Contains("semicolon");
        }

        await Assert.That(UserPath.Remove(store, Entry).Change).IsEqualTo(UserPathChange.NotThere);
        await Assert.That(store.Value).IsEqualTo(before);
        await Assert.That(store.Writes).IsEqualTo(0);
    }

    /// <summary>
    /// Another installer writes the same value and takes no lock. What it adds between BrowserAI's read and its
    /// write stays, also where BrowserAI's own entry was the only one and the value would go.
    /// </summary>
    [Test]
    public async Task WhatAnotherProgramAddsMeanwhileStaysOnThePath()
    {
        const string Entry = @"C:\Users\someone\AppData\Local\BrowserAI.app\current";
        const string Others = @"C:\OtherTool";

        var removing = new ScratchUserPath { Value = new UserPathValue(Entry, RegistryValueKind.ExpandString) };
        removing.AfterReads.Enqueue(static store => store.Value = store.Value! with { Text = $"{store.Value.Text};{Others}" });

        await Assert.That(UserPath.Remove(removing, Entry).Change).IsEqualTo(UserPathChange.Removed);
        await Assert.That(removing.Value).IsEqualTo(new UserPathValue(Others, RegistryValueKind.ExpandString));

        var adding = new ScratchUserPath { Value = new UserPathValue(@"C:\Tools", RegistryValueKind.String) };
        adding.AfterReads.Enqueue(static store => store.Value = store.Value! with { Text = $"{store.Value.Text};{Others}" });

        await Assert.That(UserPath.Add(adding, Entry).Change).IsEqualTo(UserPathChange.Added);
        await Assert.That(adding.Value).IsEqualTo(new UserPathValue($@"C:\Tools;{Others};{Entry}", RegistryValueKind.String));

        // A value that never stands still is left as it is.
        var restless = new ScratchUserPath { Value = new UserPathValue("0", RegistryValueKind.String) };

        for (var write = 1; write <= 20; write++)
        {
            var text = write.ToString(CultureInfo.InvariantCulture);
            restless.AfterReads.Enqueue(store => store.Value = new UserPathValue(text, RegistryValueKind.String));
        }

        await Assert.That(UserPath.Add(restless, Entry).Change).IsEqualTo(UserPathChange.Failed);
        await Assert.That(restless.Writes).IsEqualTo(0);
    }

    /// <summary>
    /// The same in the real registry, up to the last moment before the change counts: what another program writes there
    /// stays, and BrowserAI's own change is made on top of it. So it goes when the value was deleted meanwhile, and when
    /// another value of the same key was written.
    /// </summary>
    [Test]
    public async Task WhatAnotherProgramWritesAtTheLastMomentStaysInTheRegistry()
    {
        const string Entry = @"C:\Users\someone\AppData\Local\BrowserAI.app\current";
        const string Others = @"C:\OtherTool";

        await InAScratchKeyAsync(async subKey =>
        {
            Action? other = null;
            var store = new RegistryUserPathStore(Registry.CurrentUser, subKey, announce: false)
            {
                BeforeItCounts = () => Interlocked.Exchange(ref other, null)?.Invoke(),
            };

            // BrowserAI's entry is the only one, so the whole value would go.
            await SetAsync(store, new UserPathValue(Entry, RegistryValueKind.ExpandString));
            other = () => Write(subKey, "Path", $"{Entry};{Others}");

            await Assert.That(UserPath.Remove(store, Entry).Change).IsEqualTo(UserPathChange.Removed);
            await Assert.That(store.Read()).IsEqualTo(new UserPathValue(Others, RegistryValueKind.ExpandString));

            other = () => Write(subKey, "Path", $@"{Others};C:\Third");

            await Assert.That(UserPath.Add(store, Entry).Change).IsEqualTo(UserPathChange.Added);
            await Assert.That(store.Read()).IsEqualTo(new UserPathValue($@"{Others};C:\Third;{Entry}", RegistryValueKind.ExpandString));

            other = () => Delete(subKey);

            await Assert.That(UserPath.Remove(store, Entry).Change).IsEqualTo(UserPathChange.NotThere);
            await Assert.That(store.Read()).IsNull();

            other = () => Write(subKey, "TEMP", @"C:\Temp");

            await Assert.That(UserPath.Add(store, Entry).Change).IsEqualTo(UserPathChange.Added);
            await Assert.That(store.Read()).IsEqualTo(new UserPathValue(Entry, RegistryValueKind.ExpandString));
        });
    }

    /// <summary>
    /// Where Windows gives no transaction, another program could write between BrowserAI's look at the value and its own
    /// change, and that would be lost. So the value stays as it is, and the report says why.
    /// </summary>
    [Test]
    public async Task WithoutATransactionThePathIsLeftAsItIs()
    {
        const string Entry = @"C:\Users\someone\AppData\Local\BrowserAI.app\current";

        await InAScratchKeyAsync(async subKey =>
        {
            var refused = new RegistryUserPathStore(Registry.CurrentUser, subKey, announce: false, static (_, _) => null);

            (UserPathValue Before, Func<IUserPathStore, string, UserPathReport> Change)[] cases =
            [
                (new UserPathValue(@"C:\Tools", RegistryValueKind.String), UserPath.Add),
                (new UserPathValue(Entry, RegistryValueKind.ExpandString), UserPath.Remove),
            ];

            foreach (var (before, change) in cases)
            {
                await SetAsync(new RegistryUserPathStore(Registry.CurrentUser, subKey, announce: false), before);

                var report = change(refused, Entry);

                await Assert.That(report.Change).IsEqualTo(UserPathChange.Failed);
                await Assert.That(report.Detail).Contains("could be lost, so nothing was written").Because(report.Detail);
                await Assert.That(refused.Read()).IsEqualTo(before);
            }

            // What needs no change needs no transaction.
            await Assert.That(UserPath.Add(refused, Entry).Change).IsEqualTo(UserPathChange.AlreadyThere);
        });
    }

    /// <summary>A PATH that is there and is no text is not taken for one that is missing, which would replace all that it holds.</summary>
    [Test]
    public async Task APathThatIsNoTextIsLeftAsItIs()
    {
        const string Entry = @"C:\Users\someone\AppData\Local\BrowserAI.app\current";

        await InAScratchKeyAsync(async subKey =>
        {
            string[] held = [@"C:\Tools", @"C:\OtherTool"];

            using var key = Registry.CurrentUser.CreateSubKey(subKey);

            key.SetValue(RegistryUserPathStore.ValueName, held, RegistryValueKind.MultiString);

            var store = new RegistryUserPathStore(Registry.CurrentUser, subKey, announce: false);

            foreach (var change in (Func<IUserPathStore, string, UserPathReport>[])[UserPath.Add, UserPath.Remove])
            {
                var report = change(store, Entry);

                await Assert.That(report.Change).IsEqualTo(UserPathChange.Failed);
                await Assert.That(report.Detail).Contains(nameof(RegistryValueKind.MultiString));
                await Assert.That(key.GetValueKind(RegistryUserPathStore.ValueName)).IsEqualTo(RegistryValueKind.MultiString);
                await Assert.That(string.Join('|', (string[])key.GetValue(RegistryUserPathStore.ValueName)!)).IsEqualTo(string.Join('|', held));
            }
        });
    }

    /// <summary>A change of a value that is not the one named any more writes nothing.</summary>
    [Test]
    public async Task AValueThatIsNoLongerTheOneThatWasReadIsNotReplaced()
    {
        await InAScratchKeyAsync(async subKey =>
        {
            var opened = 0;
            var store = new RegistryUserPathStore(Registry.CurrentUser, subKey, announce: false, (hive, key) =>
            {
                opened++;
                return TransactedKey.Open(hive, key);
            });

            var first = new UserPathValue(@"C:\Tools", RegistryValueKind.String);
            var second = first with { Kind = RegistryValueKind.ExpandString };

            await Assert.That(store.TryReplace(first, second)).IsFalse();
            await Assert.That(store.Read()).IsNull();

            await Assert.That(store.TryReplace(null, first)).IsTrue();
            await Assert.That(store.TryReplace(null, second)).IsFalse();
            await Assert.That(store.TryReplace(second, null)).IsFalse();
            await Assert.That(store.Read()).IsEqualTo(first);

            await Assert.That(store.TryReplace(first, second)).IsTrue();
            await Assert.That(store.Read()).IsEqualTo(second);
            await Assert.That(store.TryReplace(second, null)).IsTrue();
            await Assert.That(store.Read()).IsNull();

            // The control: each of them was made in a transaction.
            await Assert.That(opened).IsEqualTo(6);
        });
    }

    /// <summary>The registry store keeps a value's kind and gives its text back unexpanded.</summary>
    /// <remarks>
    /// Over a scratch key in the real registry, because a store in memory cannot show this.
    /// </remarks>
    [Test]
    public async Task TheRegistryStoreKeepsTheKindAndTheUnexpandedText()
    {
        const string Entry = @"C:\Users\someone\AppData\Local\BrowserAI.app\current";

        await InAScratchKeyAsync(async subKey =>
        {
            var store = new RegistryUserPathStore(Registry.CurrentUser, subKey, announce: false);

            foreach (var before in new[]
            {
                new UserPathValue(@"%SystemRoot%\x;C:\Tools", RegistryValueKind.ExpandString),
                new UserPathValue(@"C:\Tools;", RegistryValueKind.String),
            })
            {
                await SetAsync(store, before);

                _ = UserPath.Add(store, Entry);

                await Assert.That(store.Read()?.Kind).IsEqualTo(before.Kind);
                await Assert.That(store.Read()?.Text).IsEqualTo($"{before.Text};{Entry}");

                _ = UserPath.Remove(store, Entry);

                await Assert.That(store.Read()).IsEqualTo(before);
            }

            await SetAsync(store, null);

            _ = UserPath.Add(store, Entry);

            await Assert.That(store.Read()).IsEqualTo(new UserPathValue(Entry, RegistryValueKind.ExpandString));

            _ = UserPath.Remove(store, Entry);

            await Assert.That(store.Read()).IsNull();
        });
    }

    /// <summary>Runs a test over a key of its own in the real registry, which is gone afterwards.</summary>
    private static async Task InAScratchKeyAsync(Func<string, Task> test)
    {
        var subKey = $@"Software\BrowserAI.Tests\UserPath-{Guid.NewGuid():N}";

        try
        {
            await test(subKey);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }
    }

    private static async Task SetAsync(RegistryUserPathStore store, UserPathValue? value)
    {
        await Assert.That(store.TryReplace(store.Read(), value)).IsTrue();
        await Assert.That(store.Read()).IsEqualTo(value);
    }

    /// <summary>Writes one value as another program does, with a key it opens itself.</summary>
    private static void Write(string subKey, string name, string text)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);

        key.SetValue(name, text, RegistryValueKind.ExpandString);
    }

    private static void Delete(string subKey)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);

        key.DeleteValue(RegistryUserPathStore.ValueName);
    }

    /// <summary>Runs one hook against a scratch PATH.</summary>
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
            ask: _ => Task.FromResult(false))).PathEntry;
}
