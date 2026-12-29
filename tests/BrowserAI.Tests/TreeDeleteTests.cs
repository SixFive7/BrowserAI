// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The product's one recursive delete, and the line it must not cross: a link to another folder is
/// removed as a link and never followed.
/// </summary>
/// <remarks>
/// <para>
/// <c>browserai_destroy</c> takes the folder from the model, and a browser profile can hold a junction
/// to another volume. A delete that walks into it empties the target.
/// </para>
/// <para>
/// The junction is a real one, made with <c>mklink /J</c>, which needs no privilege.
/// <c>Directory.CreateSymbolicLink</c> needs one, and the test would then depend on the machine.
/// </para>
/// </remarks>
internal sealed class TreeDeleteTests
{
    [Test]
    public async Task AJunctionInsideTheTreeIsUnlinkedAndItsTargetIsLeftAlone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("tree-delete-junction");

        var target = Path.Combine(scratch.Path, "target");
        var precious = Path.Combine(target, "on-the-other-side.txt");

        _ = Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(precious, "this file is not under the tree being deleted");

        var tree = Path.Combine(scratch.Path, "tree");
        var nested = Path.Combine(tree, "nested");
        var ordinary = Path.Combine(nested, "really-under-the-tree.txt");

        _ = Directory.CreateDirectory(nested);
        await File.WriteAllTextAsync(ordinary, "this one goes");

        var link = Path.Combine(tree, "link");

        await PathAliases.JunctionAsync(link, target);

        // The junction works. Without it every assertion below would pass.
        await Assert.That(File.Exists(Path.Combine(link, "on-the-other-side.txt"))).IsTrue();

        var failures = new List<string>();

        await TreeDelete.RemoveAsync(tree, failures);

        await Assert.That(string.Join(Environment.NewLine, failures)).IsEmpty();
        await Assert.That(Directory.Exists(tree)).IsFalse();
        await Assert.That(File.Exists(ordinary)).IsFalse();

        // The target and its file are still there.
        await Assert.That(Directory.Exists(target)).IsTrue();
        await Assert.That(File.Exists(precious)).IsTrue();
    }

    [Test]
    public async Task AJunctionNamedDirectlyIsRemovedAsTheLinkItIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("tree-delete-junction-named");

        var target = Path.Combine(scratch.Path, "target");
        var precious = Path.Combine(target, "on-the-other-side.txt");

        _ = Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(precious, "this file is not under the link being deleted");

        var link = Path.Combine(scratch.Path, "link");

        await PathAliases.JunctionAsync(link, target);
        await Assert.That(File.Exists(Path.Combine(link, "on-the-other-side.txt"))).IsTrue();

        var failures = new List<string>();

        await TreeDelete.RemoveAsync(link, failures);

        await Assert.That(string.Join(Environment.NewLine, failures)).IsEmpty();
        await Assert.That(Directory.Exists(link)).IsFalse();
        await Assert.That(File.Exists(precious)).IsTrue();
    }

    [Test]
    public async Task AnOrdinaryTreeIsStillRemovedWholeAndWhatWillNotGoIsNamed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("tree-delete-ordinary");

        var tree = Path.Combine(scratch.Path, "tree");
        var deep = Path.Combine(tree, "a", "b", "c");

        _ = Directory.CreateDirectory(deep);
        await File.WriteAllTextAsync(Path.Combine(deep, "leaf.txt"), "goes");
        await File.WriteAllTextAsync(Path.Combine(tree, "root.txt"), "also goes");

        var held = Path.Combine(tree, "a", "held.bin");

        await File.WriteAllTextAsync(held, "stays, because this test is holding it");

        var failures = new List<string>();

        await using (var _ = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
        {
            await TreeDelete.RemoveAsync(tree, failures);
        }

        // Every node it could not remove: the held file, the folder around it, and the root above that.
        await Assert.That(failures.Count).IsEqualTo(3);
        await Assert.That(failures.Any(line => line.Contains("held.bin", StringComparison.Ordinal))).IsTrue();
        await Assert.That(File.Exists(held)).IsTrue();
        await Assert.That(Directory.Exists(deep)).IsFalse();
    }

    /// <summary>A read-only file is deleted, and so is every folder above it.</summary>
    /// <remarks>
    /// Windows refuses to delete a read-only file with <c>ERROR_ACCESS_DENIED</c>, the same answer a held
    /// handle gives. Read-only files are ordinary: git writes every loose object that way. The held file
    /// in the same tree checks that clearing the attribute does not hide a real sharing violation.
    /// </remarks>
    [Test]
    public async Task AReadOnlyFileIsRemovedRatherThanReportedAsANodeThatWouldNotGo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("tree-delete-readonly");

        var tree = Path.Combine(scratch.Path, "tree");
        var objects = Path.Combine(tree, "objects", "06");

        _ = Directory.CreateDirectory(objects);

        // What git leaves behind: a read-only file under folders that are not.
        var loose = Path.Combine(objects, "e1985daea2cbd300fc423a1bf6bc4283dfbc36");

        await File.WriteAllTextAsync(loose, "a loose object");
        File.SetAttributes(loose, FileAttributes.ReadOnly);

        // A read-only folder as well, because Windows can refuse RemoveDirectory for the same reason.
        var marked = Path.Combine(tree, "marked");

        _ = Directory.CreateDirectory(marked);
        await File.WriteAllTextAsync(Path.Combine(marked, "ordinary.txt"), "goes");
        File.SetAttributes(marked, File.GetAttributes(marked) | FileAttributes.ReadOnly);

        // A real sharing violation still has to be reported.
        var held = Path.Combine(tree, "held.bin");

        await File.WriteAllTextAsync(held, "stays, because this test is holding it");

        var failures = new List<string>();

        await using (var _ = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
        {
            await TreeDelete.RemoveAsync(tree, failures);
        }

        await Assert.That(File.Exists(loose)).IsFalse();
        await Assert.That(Directory.Exists(objects)).IsFalse();
        await Assert.That(Directory.Exists(marked)).IsFalse();
        await Assert.That(failures.Any(line => line.Contains("e1985daea2cb", StringComparison.Ordinal))).IsFalse();

        // The held file and the one folder above it.
        await Assert.That(File.Exists(held)).IsTrue();
        await Assert.That(failures.Any(line => line.Contains("held.bin", StringComparison.Ordinal))).IsTrue();
        await Assert.That(failures.Count).IsEqualTo(2);
    }

    /// <summary>A browser that is ending removes its own temporary folders, also between the listing and the delete.</summary>
    [Test]
    public async Task AFileWhoseFolderWentAfterTheListingIsNoFailure()
    {
        using var scratch = await ScratchDirectory.CreateAsync("tree-delete-gone");

        var tree = Path.Combine(scratch.Path, "tree");
        var going = Path.Combine(tree, "scoped_dir");

        _ = Directory.CreateDirectory(going);
        await File.WriteAllTextAsync(Path.Combine(going, "one.tmp"), "goes with its folder");
        await File.WriteAllTextAsync(Path.Combine(going, "two.tmp"), "goes with its folder");

        var failures = new List<string>();

        TreeDelete.Walk(tree, failures, new SomebodyElseDeletes(going));

        await Assert.That(string.Join(Environment.NewLine, failures)).IsEmpty();
        await Assert.That(Directory.Exists(tree)).IsFalse();
    }

    /// <summary>The ordinary calls, and a folder that somebody else removes as soon as its files are listed.</summary>
    private sealed class SomebodyElseDeletes(string going) : ITreeCalls
    {
        public IReadOnlyList<string> Files(string directory)
        {
            var files = SuiteTreeCalls.Instance.Files(directory);

            if (directory == going)
            {
                TreeDelete.Walk(directory, [], SuiteTreeCalls.Instance);
            }

            return files;
        }

        public IReadOnlyList<string> Directories(string directory) => SuiteTreeCalls.Instance.Directories(directory);

        public void DeleteFile(string path) => SuiteTreeCalls.Instance.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => SuiteTreeCalls.Instance.DeleteEmptyDirectory(path);
    }
}
