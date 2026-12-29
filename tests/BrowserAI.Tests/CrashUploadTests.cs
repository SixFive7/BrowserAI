// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The minidump a crash leaves in a Chromium profile is sent nowhere. Chromium writes one although Playwright
/// passes <c>--disable-breakpad</c>, and the memory in it can hold a login.
/// </summary>
/// <remarks>
/// Crashpad uploads only for a handler that was started with <c>--url</c>, and only while bit 0 of the options
/// in <c>Crashpad\settings.dat</c> is set. In Chrome for Testing 160.0.8195.19 neither is the case. A later
/// Chromium could change one of them without an error anywhere, so both are read from the started browser and
/// its profile. How to make a real crash is in <c>internals/facts/chromium.md</c>.
/// </remarks>
internal sealed class CrashUploadTests
{
    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealChromiumACrashsMinidumpHasNowhereToGo()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        var chromium = await PlainChromium.SharedAsync();
        var handlers = await chromium.CrashHandlers;

        await Assert.That(handlers).IsNotEmpty().Because("the session's Chromium runs a crash handler, and a reading that found none would say nothing about its address");

        foreach (var handler in handlers)
        {
            await Assert.That(handler).DoesNotContain("--url").Because("Crashpad uploads only for a handler that was given an address");
        }

        var settings = await chromium.CrashSettings;

        // The control: the same file with that one bit set reads as allowing it.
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
}
