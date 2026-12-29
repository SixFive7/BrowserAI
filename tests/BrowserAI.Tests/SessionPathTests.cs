// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// One directory has one identity. The mutex, the lock file and the index all key on it: if two of them
/// spelled it differently, a lock would report success and guard nothing.
/// </summary>
internal sealed class SessionPathTests
{
    [Test]
    public async Task ThreeSpellingsOfOneDirectoryProduceOneIdentity()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-identity");

        // Mixed case, because the case folding is what makes `c:\a` and `C:\A` one session.
        var directory = Path.Combine(scratch.Path, "Session One");
        _ = Directory.CreateDirectory(directory);

        var plain = SessionPath.For(directory);
        var trailing = SessionPath.For(directory + Path.DirectorySeparatorChar);
        var cased = SessionPath.For(directory.ToUpperInvariant());

        // No spelling with `..` here: SessionPath takes a path that CanonicalPath has already resolved,
        // and CanonicalPathTests holds that spelling.
        SessionPath[] spellings = [plain, trailing, cased];

        foreach (var spelling in spellings)
        {
            await Assert.That(spelling.MutexName).IsEqualTo(plain.MutexName);
            await Assert.That(spelling.IndexKey).IsEqualTo(plain.IndexKey);
            await Assert.That(spelling.Key).IsEqualTo(plain.Key);
        }

        // One file on disk and not one string: FullPath keeps the caller's casing, because Windows can make
        // a directory case sensitive, and an upper-cased path would then lead to another one.
        await File.WriteAllTextAsync(plain.LockFile, "{}");

        foreach (var spelling in spellings)
        {
            await Assert.That(File.Exists(spelling.LockFile)).IsTrue();
            await Assert.That(string.Equals(spelling.LockFile, plain.LockFile, StringComparison.OrdinalIgnoreCase)).IsTrue();
        }

        await Assert.That(Directory.GetFiles(directory).Length).IsEqualTo(1);
    }

    [Test]
    public async Task ARelativeSpellingIsRefusedFromAProcessItWouldHaveResolvedIn()
    {
        // A relative path resolves against this process's own directory, which is never the one the caller
        // meant, so it is refused. The probe runs in the directory where the path would have resolved:
        // anywhere else the refusal could mean only that there is no such directory.
        using var scratch = await ScratchDirectory.CreateAsync("session-identity-relative");

        var directory = Path.Combine(scratch.Path, "Session One");
        _ = Directory.CreateDirectory(directory);

        var report = Path.Combine(scratch.Path, "relative.json");
        var run = await ProbeProcess.RunInAsync(scratch.Path, "session-identity", @".\Session One", report);

        await Assert.That(run.ExitCode).IsEqualTo(0);

        var relative = await ProbeReport.ReadAsync(report, TestDefaults.ProcessHang);

        // Case-insensitive: the child reads its directory from Windows, and the drive letter here has the
        // case that the shell gave the test host.
        await Assert.That((string?)relative["workingDirectory"]).IsEqualTo(scratch.Path, StringComparison.OrdinalIgnoreCase);
        await Assert.That((string?)relative["canonical"]).IsNull();
        await Assert.That((string?)relative["refusal"]).Contains("must be an absolute local path");

        // The control: the absolute spelling of the same directory is accepted, in the same process, with
        // the identity this host gives it.
        var absolute = Path.Combine(scratch.Path, "absolute.json");

        await Assert.That((await ProbeProcess.RunInAsync(scratch.Path, "session-identity", directory, absolute)).ExitCode).IsEqualTo(0);

        var answered = await ProbeReport.ReadAsync(absolute, TestDefaults.ProcessHang);

        await Assert.That((string?)answered["refusal"]).IsNull();
        await Assert.That((string?)answered["mutexName"]).IsEqualTo(SessionPath.For(directory).MutexName);
        await Assert.That((string?)answered["indexKey"]).IsEqualTo(SessionPath.For(directory).IndexKey);
        await Assert.That((string?)answered["key"]).IsEqualTo(SessionPath.For(directory).Key);
    }

    [Test]
    public async Task TheMutexNameIsGlobalAndCarriesNoPathSeparator()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-mutex-name");
        var path = SessionPath.For(scratch.Path);

        await Assert.That(path.MutexName).StartsWith(@"Global\BrowserAI-");

        // Windows allows no backslash after the Global\ prefix, which is why the path is hashed.
        await Assert.That(path.MutexName[@"Global\".Length..]).DoesNotContain(@"\");
        await Assert.That(path.MutexName.Length).IsEqualTo(@"Global\BrowserAI-".Length + 32);

        // One hash: all of it for the index, half of it for the mutex.
        await Assert.That(path.IndexKey.Length).IsEqualTo(64);
        await Assert.That(path.IndexKey).StartsWith(path.MutexName[@"Global\BrowserAI-".Length..]);
    }

    [Test]
    public async Task AVolumeRootIsNotASessionDirectory()
    {
        // `C:\` trims to `C:`, which means the current directory on that drive. It is refused here and not
        // in CanonicalPath, because browserai_list may well be pointed at a volume root.
        var root = Assert.Throws<ArgumentException>(() => _ = SessionPath.For(@"C:\"));
        await Assert.That(root!.Message).Contains("volume root");

        // An ArgumentException adds "(Parameter 'x')" to its message when it has a name, and this message
        // goes to a model as it is.
        await Assert.That(root.Message).DoesNotContain("(Parameter '");
        await Assert.That(root.ParamName).IsNull();

        _ = Assert.Throws<ArgumentException>(() => _ = SessionPath.For("   "));
    }

    /// <summary>
    /// Windows cannot start a process in a directory longer than MAX_PATH. .NET makes such a tree without
    /// complaint, so a session there would fail only when its browser starts, with an error that blames the
    /// install. It is refused here and not in <c>CanonicalPath</c>, because a listing may go that deep.
    /// </summary>
    [Test]
    public async Task ADirectoryWithNoRoomLeftForItsOutputFolderIsNotASessionDirectory()
    {
        // One character more than fits.
        var overlong = @"C:\" + new string('d', SessionPath.LongestSessionDirectory - 2);

        await Assert.That(overlong.Length).IsEqualTo(SessionPath.LongestSessionDirectory + 1);

        var refused = Assert.Throws<ArgumentException>(() => _ = SessionPath.For(overlong));

        // The message says how long a path may be and what the rest is for.
        await Assert.That(refused!.Message).Contains(SessionPath.LongestSessionDirectory.ToString(CultureInfo.InvariantCulture));
        await Assert.That(refused.Message).Contains(SessionLayout.OutputFolderName);
        await Assert.That(refused.Message).DoesNotContain("(Parameter '");

        // One character shorter is accepted.
        var deepest = SessionPath.For(overlong[..^1]);

        await Assert.That(deepest.FullPath.Length).IsEqualTo(SessionPath.LongestSessionDirectory);
        await Assert.That(deepest.IndexKey.Length).IsEqualTo(64);

        // The folder a child is started in still fits, with its terminator.
        await Assert.That(Path.Combine(deepest.FullPath, SessionLayout.OutputFolderName).Length)
            .IsLessThan(SessionPath.MaxPath);
    }
}
