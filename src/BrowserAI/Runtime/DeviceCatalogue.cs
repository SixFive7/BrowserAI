// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>A device a session can act as, from Playwright's own list.</summary>
/// <param name="Name">Playwright's name for it, which a call gives and the browser server is handed.</param>
/// <param name="IsMobile">Whether it is a phone or a tablet, for which Chromium lays a page out as one does.</param>
/// <param name="UserAgent">The user agent the device's own browser sends.</param>
internal sealed record Device(string Name, bool IsMobile, string UserAgent);

/// <summary>The devices the Playwright of this build knows, compiled into the binary.</summary>
/// <remarks>
/// They come from the <c>devices</c> member of <c>upstream/snapshots/tools-list.json</c>, which
/// <c>build/payload/upstream-snapshots.mjs</c> writes from the payload and every build compares with it. The size, the
/// sharpness and the touch are not read, because the name goes to the browser server's own <c>--device</c>, which does
/// the rest.
/// </remarks>
internal static class DeviceCatalogue
{
    /// <summary>How many near names a refusal gives.</summary>
    private const int NearNames = 5;

    /// <summary>What Playwright puts behind the name of a device that is turned on its side.</summary>
    /// <remarks>The scan of the product's words, <c>HouseRuleTests.NoMaintainedProseCarriesATell</c>, lets this one literal through.</remarks>
    internal const string OnItsSide = " landscape";

    // Lazy: read only when a call names a device, or when a hidden Chromium could not be asked for
    // its user agent (HeadedUserAgent.Expected).
    private static readonly Lazy<FrozenDictionary<string, Device>> Known = new(Read);

    /// <summary>Every device, by Playwright's name.</summary>
    public static IReadOnlyDictionary<string, Device> All => Known.Value;

    /// <summary>The device of a name, spelled as Playwright spells it, or <see langword="null"/>.</summary>
    public static Device? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return Known.Value.GetValueOrDefault(name);
    }

    /// <summary>The few names nearest to one that is no device, nearest first.</summary>
    /// <remarks>
    /// Compared by letters and digits alone, so <c>pixel7</c> finds <c>Pixel 7</c>, and by how many of them have to change.
    /// A name that holds the other whole counts as half as far, so <c>ipad</c> finds the iPads before any other four
    /// letters. A device on its side is left out unless the name asked for one.
    /// </remarks>
    public static IReadOnlyList<string> Near(string asked)
    {
        ArgumentNullException.ThrowIfNull(asked);

        var wanted = Letters(asked);
        var turned = asked.Contains(OnItsSide.Trim(), StringComparison.OrdinalIgnoreCase);

        return
        [
            .. Known.Value.Keys
                .Where(name => turned || !name.EndsWith(OnItsSide, StringComparison.Ordinal))
                .OrderBy(name => Distance(wanted, Letters(name)))
                .ThenBy(static name => name, StringComparer.Ordinal)
                .Take(NearNames),
        ];
    }

    private static string Letters(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    /// <summary>Twice the number of characters to add, drop or change; the difference in length where one name holds the other.</summary>
    private static int Distance(string left, string right)
    {
        if (left.Length is not 0 && (right.Contains(left, StringComparison.Ordinal) || left.Contains(right, StringComparison.Ordinal)))
        {
            return Math.Abs(left.Length - right.Length);
        }

        var row = Enumerable.Range(0, right.Length + 1).ToArray();

        for (var at = 0; at < left.Length; at++)
        {
            var diagonal = row[0];
            row[0] = at + 1;

            for (var over = 0; over < right.Length; over++)
            {
                var changed = diagonal + (left[at] == right[over] ? 0 : 1);

                diagonal = row[over + 1];
                row[over + 1] = Math.Min(changed, Math.Min(row[over], diagonal) + 1);
            }
        }

        return row[^1] * 2;
    }

    private static FrozenDictionary<string, Device> Read()
    {
        var bytes = EmbeddedResource.BytesOf(typeof(DeviceCatalogue).Assembly, UpstreamToolList.ResourceName)
            ?? throw new InvalidOperationException($"This BrowserAI was built without its device list: the resource '{UpstreamToolList.ResourceName}' is not in the binary.");

        using var snapshot = JsonDocument.Parse(bytes);

        return snapshot.RootElement.GetProperty("devices").EnumerateObject()
            .Select(static device => new Device(device.Name, device.Value.GetProperty("isMobile").GetBoolean(), device.Value.GetProperty("userAgent").GetString()!))
            .ToFrozenDictionary(static device => device.Name, StringComparer.Ordinal);
    }
}
