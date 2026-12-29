// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Page.Start;

/// <summary>How a person's start ends: with the address of a tab, or without a page and with what the person reads then.</summary>
/// <remarks>
/// The person who clicked sees nothing but the page or that text. So an end without a page cannot be made
/// without one, and a way of failing that is added later has to bring its own (<see cref="WhyNoPage"/>).
/// </remarks>
internal abstract record PersonStartEnd
{
    private PersonStartEnd()
    {
    }

    /// <summary>The background handed out a tab.</summary>
    internal sealed record Page(string Address) : PersonStartEnd;

    /// <summary>No tab, and what the person reads.</summary>
    /// <param name="Matter">What is the matter.</param>
    /// <param name="Remedy">What to do about it.</param>
    internal sealed record NoPage(string Matter, string Remedy) : PersonStartEnd
    {
        /// <summary>The whole text of the box.</summary>
        public string Text => $"{Matter}\n\n{Remedy}";
    }
}
