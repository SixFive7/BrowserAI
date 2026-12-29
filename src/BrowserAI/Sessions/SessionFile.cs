// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>One named file inside a session.</summary>
/// <param name="RelativePath">Its path relative to the session directory.</param>
/// <param name="Bytes">Its size.</param>
internal sealed record SessionFile(string RelativePath, long Bytes);
