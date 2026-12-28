// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The look over the program folder before an update closes anything: which program it names,
/// held to what Windows itself does with the rename the installer makes.
/// </summary>
/// <remarks>
/// <para>
/// <b>His question 260 of 2026-12-28.</b> The folder is a scratch one with the shape of an
/// install, <c>current\payload\index.js</c>, and every program in it is a process of this
/// suite's or the test host itself.
/// </para>
/// <para>
/// <b>Every arm asks Windows as well</b>, by renaming <c>current\</c> away and back
/// (<see cref="CanBeReplaced"/>), so an answer of the look is never held to another reading of
/// the same call.
/// </para>
/// </remarks>
internal sealed class InstallFolderLookTests
{
    private const string Probe = "BrowserAI.TestProbe.exe";

    private static string ProbePath => Path.Combine(AppContext.BaseDirectory, Probe);

    /// <summary>A program that has a file open is named, with that file; and nobody is once it has gone.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AProgramThatHasAFileOpenIsNamedWithTheFile()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-file");
        var install = await PlantAsync(scratch);
        var file = Path.Combine(install.Current, "payload", "index.js");
        var ready = Path.Combine(scratch.Path, "ready.json");

        await Assert.That(await install.LookAsync()).IsNull();
        await Assert.That(CanBeReplaced(install.Current)).IsTrue();

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(ProbePath, scratch.Path, "hold-file", file, ready);
            _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

            await Assert.That(await install.LookAsync()).IsEqualTo(new ProgramInTheWay(Probe, file));
            await Assert.That(CanBeReplaced(install.Current)).IsFalse();
        }

        // Its handles go with it, a moment after the job has ended it.
        await BackgroundServerRig.WaitUntilAsync(() => FileUsers.Of(file).Count is 0, "the file was still open after its process had ended");
        await Assert.That(await install.LookAsync()).IsNull();
        await Assert.That(CanBeReplaced(install.Current)).IsTrue();
    }

    /// <summary>
    /// A program that has no file open and only its current folder in the program folder is named
    /// with that folder, for a folder inside it and for the program folder itself.
    /// </summary>
    /// <param name="inside">The folder under <c>current\</c>, or nothing for that folder itself.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments("payload")]
    [Arguments("")]
    public async Task AProgramWithOnlyItsCurrentFolderThereIsNamedWithTheFolder(string inside)
    {
        ArgumentNullException.ThrowIfNull(inside);

        using var scratch = await ScratchDirectory.CreateAsync("folder-look-current");
        var install = await PlantAsync(scratch);
        var folder = inside.Length > 0 ? Path.Combine(install.Current, inside) : install.Current;
        var ready = Path.Combine(scratch.Path, "ready.json");

        using var scope = new JobObjectScope();

        _ = await scope.LaunchAsync(ProbePath, folder, "hold-file", Path.Combine(scratch.Path, "outside.bin"), ready);
        _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

        await Assert.That(await install.LookAsync()).IsEqualTo(new ProgramInTheWay(Probe, folder));
        await Assert.That(CanBeReplaced(install.Current)).IsFalse();
    }

    /// <summary>
    /// BrowserAI's own programs are not in the way, whatever they have open there: one that runs
    /// from the program folder, and one that runs from the data root, where its browsers are. The
    /// same second program is, for an install whose data root is somewhere else.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task BrowserAisOwnProgramsAreNotInTheWay()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-own");
        var install = await PlantAsync(scratch);
        var payload = Path.Combine(install.Current, "payload");
        var browsers = Path.Combine(install.Data, "browsers");
        List<int> own = [];

        using var scope = new JobObjectScope();

        foreach (var folder in (string[])[install.Current, browsers])
        {
            _ = Directory.CreateDirectory(folder);

            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(await PlantedProbe.ExecutablePathAsync())!))
            {
                await TestFiles.CopyAsync(file, Path.Combine(folder, Path.GetFileName(file)));
            }

            var ready = Path.Combine(scratch.Path, $"ready-{own.Count}.json");
            var started = await scope.LaunchAsync(Path.Combine(folder, Probe), payload, "hold-file", Path.Combine(scratch.Path, $"outside-{own.Count}.bin"), ready);

            _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);
            own.Add(started.Id);
        }

        // The control: Windows says that both have the folder.
        var users = FileUsers.Of(payload);

        await Assert.That(own.All(users.Contains)).IsTrue();
        await Assert.That(await install.LookAsync()).IsNull();

        var elsewhere = new InstallFolderLook(install.Root, Path.Combine(scratch.Path, "another-data-root"));

        await Assert.That(await elsewhere.LookAsync(CancellationToken.None)).IsEqualTo(new ProgramInTheWay(Probe, payload));
    }

    /// <summary>
    /// A window that lists the program folder shares its deletion and is not in the way, because
    /// the rename goes through; the same window on a folder inside it is, and so is a file open
    /// with everything shared.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFolderWindowOnTheProgramFolderItselfIsNotInTheWayAndOneInsideItIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-window");
        var install = await PlantAsync(scratch);
        var payload = Path.Combine(install.Current, "payload");
        var file = Path.Combine(payload, "index.js");
        var host = Path.GetFileName(Environment.ProcessPath)!;

        // An enumeration that has begun holds its folder open the way an Explorer window does.
        using (var listing = Directory.EnumerateFileSystemEntries(install.Current).GetEnumerator())
        {
            _ = listing.MoveNext();

            await Assert.That(FileUsers.Of(install.Current)).Contains(Environment.ProcessId);
            await Assert.That(await install.LookAsync()).IsNull();
            await Assert.That(CanBeReplaced(install.Current)).IsTrue();
        }

        using (var listing = Directory.EnumerateFileSystemEntries(payload).GetEnumerator())
        {
            _ = listing.MoveNext();

            await Assert.That(await install.LookAsync()).IsEqualTo(new ProgramInTheWay(host, payload));
            await Assert.That(CanBeReplaced(install.Current)).IsFalse();
        }

        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous))
        {
            await Assert.That(await install.LookAsync()).IsEqualTo(new ProgramInTheWay(host, file));
            await Assert.That(CanBeReplaced(install.Current)).IsFalse();
        }
    }

    /// <summary>A BrowserAI that is not installed, or whose program folder is not there, has nobody in the way.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WithNoProgramFolderNobodyIsInTheWay()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-none");

        await Assert.That(await new InstallFolderLook(null, scratch.Path).LookAsync(CancellationToken.None)).IsNull();
        await Assert.That(await new InstallFolderLook(Path.Combine(scratch.Path, "app"), scratch.Path).LookAsync(CancellationToken.None)).IsNull();
    }

    /// <summary>Whether Windows lets the folder be renamed, which is what the installer does with it; renamed back where it does.</summary>
    /// <param name="current">The folder.</param>
    /// <returns>Whether it does.</returns>
    private static bool CanBeReplaced(string current)
    {
        var aside = current + "-aside";

        try
        {
            Directory.Move(current, aside);
        }
        catch (Exception refusal) when (refusal is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        Directory.Move(aside, current);
        return true;
    }

    private static async Task<Install> PlantAsync(ScratchDirectory scratch)
    {
        var install = new Install(Path.Combine(scratch.Path, "app"), Path.Combine(scratch.Path, "data"));

        _ = Directory.CreateDirectory(Path.Combine(install.Current, "payload"));
        _ = Directory.CreateDirectory(install.Data);
        await File.WriteAllTextAsync(Path.Combine(install.Current, "payload", "index.js"), "// a file of the program folder");
        return install;
    }

    /// <summary>A scratch folder with the shape of an install.</summary>
    private sealed record Install(string Root, string Data)
    {
        public string Current { get; } = Path.Combine(Root, RegistrationTarget.CurrentDirectoryName);

        public Task<ProgramInTheWay?> LookAsync() => new InstallFolderLook(Root, Data).LookAsync(CancellationToken.None);
    }
}
