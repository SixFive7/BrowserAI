// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>Every file of one sensitive kind.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Files">The files, by their path in the session, each with its size.</param>
/// <param name="Bytes">How many bytes they come to, with everything that belongs to them.</param>
internal sealed record SensitiveFiles(SensitiveKind Kind, IReadOnlyList<SessionFile> Files, long Bytes);
