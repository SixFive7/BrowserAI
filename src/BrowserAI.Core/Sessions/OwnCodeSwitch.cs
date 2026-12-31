// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;

namespace BrowserAI.Sessions;

/// <summary>What reading the switch found.</summary>
/// <param name="On">Whether agents may run code of their own on this PC.</param>
/// <param name="Unread">Why the switch counts as off although its file is there, or <see langword="null"/>.</param>
internal readonly record struct OwnCodeReading(bool On, string? Unread);

/// <summary>
/// The person's switch for tools that run an agent's own code outside the page: one word, <c>on</c> or
/// <c>off</c>, in a file under the data root.
/// </summary>
/// <remarks>
/// <para>
/// A file of its own and not a line in <c>settings.json</c>: a change there waits for a run of RegisterAI
/// and for the hook of an update, and this switch has to work at once. An older BrowserAI does not know the
/// file and leaves it alone.
/// </para>
/// <para>
/// Everything but the word <c>on</c> is off, so a missing file, a damaged one and one that another program
/// keeps held are all off. The file is read for each call and never remembered.
/// </para>
/// <para>
/// Only a click on BrowserAI's page writes it. A start argument, a link, a message on the pipe or a tool
/// that did would let an agent switch it on.
/// </para>
/// </remarks>
/// <param name="path">The file.</param>
internal sealed class OwnCodeSwitch(string path)
{
    /// <summary>The file's name, directly under the data root.</summary>
    public const string FileName = "own-code.txt";

    private const string OnWord = "on";
    private const string OffWord = "off";

    /// <summary>Where the file is.</summary>
    public string Where => path;

    /// <summary>The switch of one data root.</summary>
    public static OwnCodeSwitch In(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        return new OwnCodeSwitch(Path.Combine(dataRoot, FileName));
    }

    /// <summary>Reads the switch. Never throws for a file that is missing, held or damaged.</summary>
    /// <param name="clock">What the wait for a program that holds the file is counted on, or <see langword="null"/> for the PC's clock.</param>
    public async Task<OwnCodeReading> ReadAsync(TimeProvider? clock = null)
    {
        var (text, unreadable) = await TextRecord.ReadAsync(path, clock).ConfigureAwait(false);

        return text?.Trim() switch
        {
            null => new OwnCodeReading(On: false, unreadable),
            OnWord => new OwnCodeReading(On: true, Unread: null),
            OffWord => new OwnCodeReading(On: false, Unread: null),
            _ => new OwnCodeReading(On: false, $"'{path}' holds neither '{OnWord}' nor '{OffWord}'."),
        };
    }

    /// <summary>Writes the switch. A call that reads it meanwhile finds the old word or the new one.</summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be written.</exception>
    public Task SwitchAsync(bool on) => TextRecord.WriteAsync(path, (on ? OnWord : OffWord) + "\n");
}
