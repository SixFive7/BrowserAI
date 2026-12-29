// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Tests.Harness;
using Velopack;

namespace BrowserAI.Tests;

/// <summary>
/// How the suite makes an update out of its own pack: the version it takes, and how it writes that version
/// into the program.
/// </summary>
internal sealed class HigherPackTests
{
    /// <summary>The version is higher by Velopack's own comparison and as long as the one before it.</summary>
    [Test]
    [Arguments("2.1.0", "2.1.1")]
    [Arguments("2.1.9", "2.2.9")]
    [Arguments("2.1.10", "2.1.11")]
    [Arguments("2.9.19", "3.9.19")]
    [Arguments("2.1.1-alpha.0.99", "2.1.1-blpha.0.99")]
    public async Task TheNextVersionIsHigherAndAsLong(string version, string next)
    {
        var after = HigherPack.VersionAfter(version);

        await Assert.That(after).IsEqualTo(next);
        await Assert.That(after.Length).IsEqualTo(version.Length);
        await Assert.That(SemanticVersion.Parse(after) > SemanticVersion.Parse(version)).IsTrue();
    }

    /// <summary>A version with no higher one of its length is refused, and never packed as an update that nobody finds.</summary>
    [Test]
    [Arguments("9.9.9")]
    [Arguments("2.1.0-zeta")]
    public async Task AVersionWithNoHigherOneOfItsLengthIsRefused(string version)
    {
        var refused = Assert.Throws<ArgumentException>(() => HigherPack.VersionAfter(version));

        await Assert.That(refused!.Message).Contains(version);
    }

    /// <summary>
    /// Only a text with its length before it is changed, and the program keeps its size. A program without one
    /// gives none.
    /// </summary>
    [Test]
    public async Task OnlyTheVersionInTheProgramsMetadataIsChanged()
    {
        // Ten is twice the five characters of the version, and fourteen twice the seven of the longer text.
        var program = Encoding.UTF8.GetBytes("2.1.0 loose\u000e2.1.0.0\u000a2.1.0 kept");
        var size = program.Length;

        await Assert.That(HigherPack.ChangeVersion(program, "2.1.0", "2.1.1")).IsEqualTo(1);
        await Assert.That(Encoding.UTF8.GetString(program)).IsEqualTo("2.1.0 loose\u000e2.1.0.0\u000a2.1.1 kept");
        await Assert.That(program.Length).IsEqualTo(size);

        await Assert.That(HigherPack.ChangeVersion(program, "2.1.0", "2.1.1")).IsEqualTo(0);
    }
}
