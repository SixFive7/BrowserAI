// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Keeps every client of the suite from asking for the deletion of a folder that is not the suite's.
/// </summary>
/// <remarks>
/// <c>browserai_destroy</c> deletes a whole folder, and whether it refuses is what the tests ask. So a test that
/// names a folder of the person at this PC counts on the very thing it tests: that folder can hold a session, or
/// the refusal can be broken. The frame is looked at where it is written, in <see cref="FrameChannel"/> and in
/// <see cref="RawStdioClient"/>, because every request goes out there.
/// </remarks>
internal static class DestroyGuard
{
    /// <summary>
    /// Why a frame is not sent, or <see langword="null"/>. Text that is no JSON names no folder to the program either.
    /// </summary>
    public static string? RefusalFor(string frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        // Any letter of the name can be written as an escape, so a frame with a backslash is read too.
        if (!frame.Contains(SessionToolSurface.Destroy, StringComparison.Ordinal) && !frame.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        List<string> folders;

        try
        {
            using var parsed = JsonDocument.Parse(frame);

            folders = parsed.RootElement is { ValueKind: JsonValueKind.Object } message
                && message.TryGetProperty("method", out var method)
                && method.ValueKind is JsonValueKind.String
                && method.ValueEquals("tools/call")
                && message.TryGetProperty("params", out var parameters)
                && parameters.ValueKind is JsonValueKind.Object
                && parameters.TryGetProperty("name", out var name)
                && name.ValueKind is JsonValueKind.String
                && name.ValueEquals(SessionToolSurface.Destroy)
                && parameters.TryGetProperty("arguments", out var arguments)
                && arguments.ValueKind is JsonValueKind.Object
                    ? [.. arguments.EnumerateObject()
                        .Where(static argument => argument.NameEquals("directory") && argument.Value.ValueKind is JsonValueKind.String)
                        .Select(static argument => argument.Value.GetString()!)]
                    : [];
        }
        catch (Exception unread) when (unread is JsonException or InvalidOperationException)
        {
            // The second is half of a surrogate pair, which .NET gives to no reader and so not to the program.
            return null;
        }

        return folders.Select(RefusalForFolder).FirstOrDefault(static refusal => refusal is not null);
    }

    /// <summary>Throws when a frame may not be sent.</summary>
    /// <exception cref="InvalidOperationException">It asks for the deletion of a folder that is not the suite's.</exception>
    public static void Check(string frame)
    {
        if (RefusalFor(frame) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }
    }

    private static string? RefusalForFolder(string named)
    {
        // Nothing answers at that share, and a test asks what the program says of a network path.
        if (WindowWatch.IsUnder(named, @"\\" + DosDeviceAlias.UnreachableShare))
        {
            return null;
        }

        // Where the path leads, because a junction or a drive letter can lead out of the scratch folder and into it.
        // A folder whose rights a test took away does not say, and then its path has to do.
        var leads = Path.IsPathFullyQualified(named)
            ? VolumeIdentity.DosSpellingOf(Path.GetFullPath(named), CanonicalPath.AncestorWalkLimit).Spelling ?? Path.GetFullPath(named)
            : null;

        string[] ours = [ScratchRoot.PathAsComposed, ScratchRoot.ProfileScratchAsComposed];

        return leads is not null && ours.Any(root => WindowWatch.IsUnder(leads.TrimEnd('\\'), root))
            ? null
            : $"{SessionToolSurface.Destroy} would delete '{named}'{(leads is null || leads == named ? string.Empty : $", which is '{leads}',")} and that is no folder in the suite's scratch folders, {string.Join(" and ", ours)}, so nothing was sent. "
                + $"Give the test a folder of its own with {nameof(ScratchDirectory)}.";
    }
}
