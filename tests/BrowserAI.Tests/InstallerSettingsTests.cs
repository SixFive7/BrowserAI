// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The hooks' one read of the installer's settings: the installer's environment first, and for a
/// setting it does not name, what the install wrote into its task.
/// </summary>
/// <remarks>
/// No running BrowserAI reads a <c>BROWSERAI_</c> variable: the hooks read them once and write
/// <c>--data-root</c> and <c>--update-source</c> into the task's action. The environment is a parameter
/// here, so no test sets a process-wide variable.
/// </remarks>
internal sealed class InstallerSettingsTests
{
    private const string Folder = @"C:\BrowserAI-feed";

    /// <summary>
    /// An update hook keeps the data root and the update folder that the install wrote into its task.
    /// </summary>
    /// <remarks>
    /// Velopack runs the update hook under <c>Update.exe</c>, which the background started, and the Task
    /// Scheduler built the background's environment, so the hook sees no <c>BROWSERAI_</c> variable. Read
    /// from the environment alone, the first update would register the task again with neither setting.
    /// </remarks>
    [Test]
    public async Task AnUpdateHookWithNoInstallersVariablesKeepsWhatTheInstallWroteIntoItsTask()
    {
        using var install = await ScratchDirectory.CreateAsync("installer-settings-update");
        var dataRoot = Path.Combine(install.Path, "Tom & Jerry's data");

        await SaveAsync(install.Path, SignInTask.ArgumentsFor(dataRoot, Folder));

        var read = await InstallerSettings.ReadAsync(install.Path, ReleaseLayout.TestPackId, NoVariables);

        await Assert.That(read.DataRoot).IsEqualTo(dataRoot);
        await Assert.That(read.UpdateSource).IsEqualTo(Folder);

        // It is the same read a person's start makes for its data root.
        await Assert.That(SignInTask.DataRootIn(await SignInTask.SavedDefinitionAsync(install.Path))).IsEqualTo(dataRoot);
    }

    [Test]
    public async Task TheInstallersEnvironmentWinsAndWithNeitherThereIsNothing()
    {
        using var install = await ScratchDirectory.CreateAsync("installer-settings-environment");
        var saved = Path.Combine(install.Path, "saved");
        var named = Path.Combine(install.Path, "named");

        await SaveAsync(install.Path, SignInTask.ArgumentsFor(saved, Folder));

        var read = await InstallerSettings.ReadAsync(
            install.Path,
            ReleaseLayout.TestPackId,
            name => name switch
            {
                LocalAppDataPaths.RootVariable => named,
                UpdateConfiguration.FeedVariable => @"C:\another-feed",
                _ => null,
            });

        await Assert.That(read.DataRoot).IsEqualTo(named);
        await Assert.That(read.UpdateSource).IsEqualTo(@"C:\another-feed");

        // A fresh install has no saved definition: nothing named, nothing saved.
        using var fresh = await ScratchDirectory.CreateAsync("installer-settings-fresh");
        var nothing = await InstallerSettings.ReadAsync(fresh.Path, ReleaseLayout.TestPackId, NoVariables);

        await Assert.That(nothing.DataRoot).IsNull();
        await Assert.That(nothing.UpdateSource).IsNull();

        // A task written with neither setting names neither.
        await SaveAsync(fresh.Path, SignInTask.ArgumentsFor(null, null));

        var plain = await InstallerSettings.ReadAsync(fresh.Path, ReleaseLayout.TestPackId, NoVariables);

        await Assert.That(plain.DataRoot).IsNull();
        await Assert.That(plain.UpdateSource).IsNull();
    }

    /// <summary>
    /// A relative data root is ignored and not resolved, from the environment and from a saved definition
    /// alike, because it would land under the current directory of whoever reads it. A definition that is
    /// not XML names nothing.
    /// </summary>
    [Test]
    public async Task ARelativeRootIsIgnoredAndADefinitionThatIsNotXmlNamesNothing()
    {
        using var install = await ScratchDirectory.CreateAsync("installer-settings-relative");

        await SaveAsync(install.Path, SignInTask.ArgumentsFor("relative\\root", null));

        var read = await InstallerSettings.ReadAsync(install.Path, ReleaseLayout.TestPackId, name => name == LocalAppDataPaths.RootVariable ? "also\\relative" : null);

        await Assert.That(read.DataRoot).IsNull();

        await File.WriteAllTextAsync(Path.Combine(install.Path, SignInTask.SavedDefinitionFileName), "not a task <");

        await Assert.That(SignInTask.DataRootIn(await SignInTask.SavedDefinitionAsync(install.Path))).IsNull();
        await Assert.That(SignInTask.UpdateSourceIn(await SignInTask.SavedDefinitionAsync(install.Path))).IsNull();
    }

    /// <summary>
    /// The shipping install reads no data root at all: not the installer's <c>BROWSERAI_ROOT</c>, and not
    /// one that the task of an older build saved. It still reads the update source, and the suite's test
    /// pack keeps both.
    /// </summary>
    /// <remarks>
    /// The shipping install always uses <c>%LOCALAPPDATA%\BrowserAI</c>, so that a project's own setup
    /// resolves on every developer's PC.
    /// </remarks>
    [Test]
    public async Task TheShippingInstallReadsNoDataRootFromTheInstallerOrFromItsTask()
    {
        using var install = await ScratchDirectory.CreateAsync("installer-settings-shipping");
        var saved = Path.Combine(install.Path, "saved");
        var named = Path.Combine(install.Path, "named");

        await SaveAsync(install.Path, SignInTask.ArgumentsFor(saved, Folder));

        string? installers(string name) => name switch
        {
            LocalAppDataPaths.RootVariable => named,
            _ => null,
        };

        await Assert.That(StandardLocation.ShippingPackId).IsEqualTo(ReleaseLayout.PackId);

        var shipping = await InstallerSettings.ReadAsync(install.Path, ReleaseLayout.PackId, installers);

        await Assert.That(shipping.DataRoot).IsNull();
        await Assert.That(shipping.UpdateSource).IsEqualTo(Folder);
        await Assert.That(shipping.RelayArguments).IsEquivalentTo([RegistrationTarget.McpArgument]);

        // What a page's Register reads for the shipping install names none either.
        await Assert.That((await InstallerSettings.SavedForAsync(install.Path, ReleaseLayout.PackId)).DataRoot).IsNull();

        // The positive control: the test pack keeps both.
        await Assert.That((await InstallerSettings.ReadAsync(install.Path, ReleaseLayout.TestPackId, installers)).DataRoot).IsEqualTo(named);
        await Assert.That((await InstallerSettings.SavedForAsync(install.Path, ReleaseLayout.TestPackId)).DataRoot).IsEqualTo(saved);
    }

    private static readonly Func<string, string?> NoVariables = static _ => null;

    /// <summary>Saves a definition the way the hooks do, beside the install.</summary>
    private static async Task SaveAsync(string installRoot, string arguments) =>
        await File.WriteAllTextAsync(
            Path.Combine(installRoot, SignInTask.SavedDefinitionFileName),
            SignInTask.DefinitionFor(Path.Combine(installRoot, "current", "BrowserAI.exe"), NamedPipes.CurrentUserSid(), installRoot, arguments));
}
