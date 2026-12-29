// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using Microsoft.Win32;

namespace BrowserAI.Tests;

/// <summary>
/// The scheme of the page's folder links: what each pack's is called, the command Windows starts for
/// it, and the hooks' step that registers it and removes it.
/// </summary>
/// <remarks>
/// No test touches <c>HKCU\Software\Classes\browserai</c>, which is this PC's real registration. The
/// step is handed a scratch key under <c>HKCU\Software\BrowserAI.Tests</c>, and the suite's
/// banned-symbol list refuses <c>LinkScheme.UserClasses</c>.
/// </remarks>
internal sealed class LinkSchemeTests
{
    /// <summary>
    /// No pack but the shipping one gets <c>browserai</c>, however its id is spelled, or a test install
    /// would take over the real links.
    /// </summary>
    [Test]
    public async Task OnlyTheShippingPackIsNamedBrowserAiAndTheTestPackHasASchemeOfItsOwn()
    {
        await Assert.That(LinkScheme.NameFor(StandardLocation.ShippingPackId)).IsEqualTo("browserai");
        await Assert.That(LinkScheme.NameFor("browserai.APP")).IsEqualTo("browserai");
        await Assert.That(LinkScheme.NameFor(ReleaseLayout.TestPackId)).IsEqualTo("browserai-test");
        await Assert.That(LinkScheme.NameFor(null)).IsNull();
        await Assert.That(LinkScheme.NameFor(string.Empty)).IsNull();

        string[] others = ["BrowserAI.app.test", "BrowserAI", "browserai", "Other.Product", "BrowserAI.app.", "BrowserAI.app.x-y_z", "Pack With Spaces"];

        foreach (var id in others)
        {
            var scheme = LinkScheme.NameFor(id);

            await Assert.That(scheme).IsNotNull().Because(id);
            await Assert.That(scheme).IsNotEqualTo(LinkScheme.ShippingScheme).Because(id);
            await Assert.That(scheme!.StartsWith(LinkScheme.ShippingScheme + "-", StringComparison.Ordinal)).IsTrue().Because(id);
            await Assert.That(scheme.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '-')).IsTrue().Because(scheme);
        }
    }

    [Test]
    public async Task TheStepRegistersTheInstallsCommandUnderTheKeyItIsHandedAndTakesItBack()
    {
        using var scratch = await ScratchDirectory.CreateAsync("link-scheme");
        var path = $@"Software\BrowserAI.Tests\LinkClasses-{Guid.NewGuid():N}";

        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(path, writable: true);

            var installRoot = Path.Combine(scratch.Path, "install");
            var dataRoot = Path.Combine(scratch.Path, "data");
            var executable = Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);

            var said = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Install, installRoot, ReleaseLayout.TestPackId, new InstallerSettings(dataRoot, null));

            await Assert.That(said).Contains("Registered 'browserai-test:'");

            using (var key = classes.OpenSubKey("browserai-test"))
            {
                await Assert.That(key).IsNotNull();
                await Assert.That(key!.GetValue(string.Empty) as string).IsEqualTo("URL:BrowserAI");
                await Assert.That(key.GetValueNames()).Contains(LinkScheme.UrlProtocolValue);
                await Assert.That(key.GetValue(LinkScheme.UrlProtocolValue) as string).IsEqualTo(string.Empty);
            }

            await Assert.That(LinkScheme.CommandOf(classes, "browserai-test"))
                .IsEqualTo($"\"{executable}\" --link \"%1\" --data-root \"{dataRoot}\"");

            // Nothing of the shipping scheme, which a test install must never touch.
            using (var shipping = classes.OpenSubKey(LinkScheme.ShippingScheme))
            {
                await Assert.That(shipping).IsNull();
            }

            // An update writes the same over it, and the shipping install's names no data root.
            _ = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Update, installRoot, StandardLocation.ShippingPackId, InstallerSettings.None);

            await Assert.That(LinkScheme.CommandOf(classes, "browserai")).IsEqualTo($"\"{executable}\" --link \"%1\"");

            var removed = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Uninstall, installRoot, ReleaseLayout.TestPackId, new InstallerSettings(dataRoot, null));

            await Assert.That(removed).IsEqualTo("Removed 'browserai-test:'.");

            using (var gone = classes.OpenSubKey("browserai-test"))
            {
                await Assert.That(gone).IsNull();
            }

            // A pack without an id registers nothing.
            await Assert.That(LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Install, installRoot, null, InstallerSettings.None)).StartsWith("Not changed");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// Two installs of one pack share one scheme, and the one that registered last owns it.
    /// </summary>
    [Test]
    public async Task AnUninstallLeavesASchemeWhoseCommandStartsAnotherInstallsProgram()
    {
        using var scratch = await ScratchDirectory.CreateAsync("link-scheme-other");
        var path = $@"Software\BrowserAI.Tests\LinkClasses-{Guid.NewGuid():N}";

        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(path, writable: true);

            var mine = Path.Combine(scratch.Path, "mine");
            var other = Path.Combine(scratch.Path, "other");

            _ = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Install, mine, ReleaseLayout.TestPackId, InstallerSettings.None);
            _ = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Install, other, ReleaseLayout.TestPackId, InstallerSettings.None);

            var said = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Uninstall, mine, ReleaseLayout.TestPackId, InstallerSettings.None);

            await Assert.That(said).StartsWith("Left 'browserai-test:'");
            await Assert.That(LinkScheme.CommandOf(classes, "browserai-test")).Contains(other);

            // The owner's own uninstall takes it.
            _ = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Uninstall, other, ReleaseLayout.TestPackId, InstallerSettings.None);

            await Assert.That(LinkScheme.CommandOf(classes, "browserai-test")).IsNull();
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// Another program can have had the scheme first, and can put a verb of its own under BrowserAI's. Neither is
    /// BrowserAI's to write over or to delete.
    /// </summary>
    [Test]
    public async Task WhatAnotherProgramHasUnderTheSchemeStays()
    {
        using var scratch = await ScratchDirectory.CreateAsync("link-scheme-foreign");
        var path = $@"Software\BrowserAI.Tests\LinkClasses-{Guid.NewGuid():N}";
        const string Foreign = @"""C:\Elsewhere\other.exe"" ""%1""";

        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(path, writable: true);

            using (var key = classes.CreateSubKey("browserai-test", writable: true))
            {
                key.SetValue(string.Empty, "URL:Something else");
                key.SetValue(LinkScheme.UrlProtocolValue, string.Empty);
            }

            using (var open = classes.CreateSubKey(@"browserai-test\shell\open\command", writable: true))
            {
                open.SetValue(string.Empty, Foreign);
            }

            using (var verb = classes.CreateSubKey(@"browserai-test\shell\edit\command", writable: true))
            {
                verb.SetValue(string.Empty, Foreign);
            }

            var said = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Install, scratch.Path, ReleaseLayout.TestPackId, InstallerSettings.None);

            await Assert.That(said).StartsWith("Left 'browserai-test:'");
            await Assert.That(LinkScheme.CommandOf(classes, "browserai-test")).IsEqualTo(Foreign);

            // The same without a command: it is still not BrowserAI's to delete.
            classes.DeleteSubKeyTree(@"browserai-test\shell\open");
            _ = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Uninstall, scratch.Path, ReleaseLayout.TestPackId, InstallerSettings.None);

            using (var key = classes.OpenSubKey("browserai-test"))
            {
                await Assert.That(key?.GetValue(string.Empty) as string).IsEqualTo("URL:Something else");
            }

            // BrowserAI's own, with a verb that another program added to it.
            classes.DeleteSubKeyTree("browserai-test");

            await Assert.That(LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Install, scratch.Path, ReleaseLayout.TestPackId, InstallerSettings.None)).StartsWith("Registered");

            using (var verb = classes.CreateSubKey(@"browserai-test\shell\edit\command", writable: true))
            {
                verb.SetValue(string.Empty, Foreign);
            }

            _ = LinkSchemeStep.ApplyTo(classes, RegistrationIntent.Uninstall, scratch.Path, ReleaseLayout.TestPackId, InstallerSettings.None);

            await Assert.That(LinkScheme.CommandOf(classes, "browserai-test")).IsNull();

            using (var verb = classes.OpenSubKey(@"browserai-test\shell\edit\command"))
            {
                await Assert.That(verb?.GetValue(string.Empty) as string).IsEqualTo(Foreign);
            }

            using (var open = classes.OpenSubKey(@"browserai-test\shell\open"))
            {
                await Assert.That(open).IsNull();
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }
}
