// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The background's update source, read from <c>--update-source</c>: without the argument it is the
/// production feed, a folder is a folder, a URL is a URL, and anything else is refused.
/// </summary>
/// <remarks>
/// The source is an argument that the install hooks write, and never an environment variable, because
/// a process the Task Scheduler starts does not see the installer's environment.
/// </remarks>
internal sealed class UpdateSourceTests
{
    [Test]
    public async Task NoArgumentMeansTheProductionFeed()
    {
        var reading = UpdateSource.Read(ReleaseLayout.TestPackId, ["--background"]);

        await Assert.That(reading.Refusal).IsNull();
        await Assert.That(reading.Source).IsNotNull();
        await Assert.That(reading.Source!.IsNamed).IsFalse();
        await Assert.That(reading.Source.IsFolder).IsFalse();
        await Assert.That(reading.Source.Feed.ManifestUrl)
            .IsEqualTo(UpdateFeed.Create(UpdateConfiguration.ProductionBaseUrl!).ManifestUrl);
    }

    [Test]
    public async Task AFolderIsAFolderSourceAndAUrlIsNot()
    {
        var folder = UpdateSource.Read(ReleaseLayout.TestPackId, [UpdateSource.Argument, @"C:\feeds\dev\"]);

        await Assert.That(folder.Source).IsNotNull();
        await Assert.That(folder.Source!.IsFolder).IsTrue();
        await Assert.That(folder.Source.IsNamed).IsTrue();
        await Assert.That(folder.Source.Feed.BaseUrl).IsEqualTo(@"C:\feeds\dev");
        await Assert.That(folder.Source.Feed.Channel).IsEqualTo(UpdateFeed.DefaultChannel);

        var share = UpdateSource.Read(ReleaseLayout.TestPackId, [UpdateSource.Argument, @"\\server\share\feed"]);

        await Assert.That(share.Source).IsNotNull();
        await Assert.That(share.Source!.IsFolder).IsTrue();

        var url = UpdateSource.Read(ReleaseLayout.TestPackId, ["--background", UpdateSource.Argument, "https://example.invalid/browserai/"]);

        await Assert.That(url.Source).IsNotNull();
        await Assert.That(url.Source!.IsFolder).IsFalse();
        await Assert.That(url.Source.Feed.ManifestUrl).IsEqualTo("https://example.invalid/browserai/releases.win.json");
    }

    /// <remarks>
    /// A relative path means another folder in a process the Task Scheduler starts than in the hook that
    /// wrote it. Velopack would read a <c>file:</c> URI as a folder with the whole URI as its name. A URL
    /// that ends in the channel is one <see cref="UpdateFeed"/> refuses.
    /// </remarks>
    [Test]
    public async Task AnArgumentThatNamesNoUsableSourceIsRefusedAndNeverFallsBack()
    {
        string[][] refused =
        [
            [UpdateSource.Argument],
            [UpdateSource.Argument, "--background"],
            [UpdateSource.Argument, @"feeds\dev"],
            [UpdateSource.Argument, @"C:feeds\dev"],
            [UpdateSource.Argument, "file:///C:/feeds/dev"],
            [UpdateSource.Argument, "ftp://example.invalid/feed"],
            [UpdateSource.Argument, "https://example.invalid/browserai/win"],
            [UpdateSource.Argument, @"C:\feeds\a", UpdateSource.Argument, @"C:\feeds\b"],
        ];

        foreach (var arguments in refused)
        {
            var reading = UpdateSource.Read(ReleaseLayout.TestPackId, arguments);

            await Assert.That(reading.Source).IsNull().Because(string.Join(' ', arguments));
            await Assert.That(reading.Refusal).IsNotNull().Because(string.Join(' ', arguments));
        }
    }

    /// <summary>
    /// The shipping install takes the production feed whatever its arguments name, also when they name
    /// nothing usable. A build that is not installed takes the argument, as the test pack does.
    /// </summary>
    [Test]
    public async Task TheShippingInstallAlwaysTakesTheProductionFeed()
    {
        string[][] handed =
        [
            [],
            [UpdateSource.Argument, @"C:\feeds\dev"],
            [UpdateSource.Argument, "https://example.invalid/browserai"],
            [UpdateSource.Argument],
            [UpdateSource.Argument, @"C:\feeds\a", UpdateSource.Argument, @"C:\feeds\b"],
        ];

        foreach (var arguments in handed)
        {
            var reading = UpdateSource.Read(ReleaseLayout.PackId, arguments);

            await Assert.That(reading.Refusal).IsNull().Because(string.Join(' ', arguments));
            await Assert.That(reading.Source).IsSameReferenceAs(UpdateSource.Production).Because(string.Join(' ', arguments));
        }

        await Assert.That(UpdateSource.Read(packId: null, [UpdateSource.Argument, @"C:\feeds\dev"]).Source!.Feed.BaseUrl).IsEqualTo(@"C:\feeds\dev");
    }
}
