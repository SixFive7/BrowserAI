// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>Tells the refusal that means "somebody else holds the file" from every other failure of a file.</summary>
internal static class SharingViolation
{
    private const int ErrorSharingViolation = 32;

    /// <summary>The same for a byte range that somebody has locked.</summary>
    private const int ErrorLockViolation = 33;

    extension(IOException failure)
    {
        /// <summary>
        /// Whether an open or a move was refused because somebody holds the file in a mode that excludes it.
        /// Every other failure leaves open whether anybody does.
        /// </summary>
        public bool IsSharingViolation => (failure.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation;
    }
}
