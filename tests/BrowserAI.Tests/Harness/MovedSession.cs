// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A closed session as a person moves one: the file that tells that it is one, something in its profile, and
/// something that it saved.
/// </summary>
internal sealed class MovedSession
{
    private readonly string[] _files;

    private MovedSession(string folder, string file)
    {
        Folder = folder;
        _files =
        [
            Path.Combine(folder, file),
            Path.Combine(folder, SessionLayout.ProfileFolderName, "Default", "Login Data"),
            Path.Combine(folder, SessionLayout.OutputFolderName, "saved.txt"),
        ];
    }

    /// <summary>The session's folder.</summary>
    public string Folder { get; }

    /// <summary>Whether everything in it is still there.</summary>
    public bool IsWhole => _files.All(File.Exists);

    /// <summary>Lays a session down in a folder.</summary>
    /// <param name="folder">The session's folder, which is made when it is not there.</param>
    /// <param name="file">The file at its root that tells that it is a session.</param>
    public static async Task<MovedSession> LayDownAsync(string folder, string file = SessionLayout.DataFileName)
    {
        var session = new MovedSession(folder, file);

        foreach (var path in session._files)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "somebody's");
        }

        return session;
    }
}
