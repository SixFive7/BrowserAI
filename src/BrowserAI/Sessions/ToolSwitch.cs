// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>What a verdict row says of an allowed tool that a call reaches only while the person has it switched on (<see cref="OwnCodeSwitch"/>).</summary>
/// <param name="Instead">What a caller reads after BrowserAI's own first sentence: which tools do the work without the switch.</param>
/// <param name="Why">The record of the judgement. For people only.</param>
/// <param name="Since">The ISO date it was judged.</param>
internal sealed record ToolSwitch(string Instead, string Why, string Since)
{
    /// <summary>The refusal that answers a call of this tool now, or <see langword="null"/> while the switch is on.</summary>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="setting">The person's switch.</param>
    public async Task<string?> RefusalAsync(string tool, OwnCodeSwitch setting)
    {
        ArgumentNullException.ThrowIfNull(setting);

        var read = await setting.ReadAsync().ConfigureAwait(false);

        return read.On ? null : SessionErrors.ToolIsSwitchedOff(tool, Instead, read.Unread);
    }
}
