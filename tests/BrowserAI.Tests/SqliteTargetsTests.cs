// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Xml.Linq;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>build/Sqlite.targets</c> says what is wrong when it cannot compile SQLite: no compiler to find, no
/// source, or no archive at the end.
/// </summary>
internal sealed class SqliteTargetsTests
{
    /// <summary>The name of the PC that has everything, on which the step raises no error.</summary>
    private const string Whole = "whole";

    /// <summary>
    /// A PC that the step runs on. The name is also the runtime identifier of its build, so that its archive
    /// has a path of its own.
    /// </summary>
    /// <param name="Name">What it is called.</param>
    /// <param name="VsWhere">What stands in for <c>vswhere.exe</c>. It need not exist.</param>
    /// <param name="Source">The folder with SQLite's source.</param>
    /// <param name="Error">What the build has to say, or <see langword="null"/> when nothing is wrong.</param>
    private sealed record Pc(string Name, string VsWhere, string Source, string? Error);

    /// <summary>Each fault raises its own error, and a PC that has everything raises none.</summary>
    /// <remarks>
    /// One start of MSBuild goes through all of them, in a project that imports the real file and compiles
    /// nothing: the compiler, <c>vswhere</c> and the installation of Visual Studio are command files.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task EveryFaultOfTheSqliteStepRaisesItsOwnError()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-targets");

        string at(params string[] names) => Path.Combine([scratch.Path, .. names]);

        var source = Directory.CreateDirectory(at("source")).FullName;
        var noSource = Directory.CreateDirectory(at("no-source")).FullName;

        await File.WriteAllTextAsync(Path.Combine(source, "sqlite3.c"), "/* never compiled */\n");
        await File.WriteAllTextAsync(Path.Combine(source, "sqlite3.h"), "/* never compiled */\n");

        // An installation of Visual Studio, and one with nothing in it.
        var installed = at("installed");
        _ = await CommandAsync(at("installed", "VC", "Auxiliary", "Build", "vcvarsall.bat"), "@exit /b 0\r\n");
        var incomplete = Directory.CreateDirectory(at("incomplete")).FullName;

        // The compiler does nothing, and lib makes an archive for the PC that has everything. They stand on the
        // PATH of the whole build. One that vcvarsall.bat sets would be lost before lib: these are command
        // files and no programs, and cmd.exe undoes that PATH when the first of them ends.
        var archive = at("obj", "sqlite", Whole, "sqlite3.lib");
        var tools = Path.GetDirectoryName(await CommandAsync(at("tools", "cl.cmd"), "@exit /b 0\r\n"))!;
        _ = await CommandAsync(at("tools", "lib.cmd"), $"@if /i \"%~3\"==\"{Path.ChangeExtension(archive, ".obj")}\" echo archive> \"{archive}\"\r\n@exit /b 0\r\n");

        var named = await CommandAsync(at("named.cmd"), $"@echo {installed}\r\n");

        var absent = at("absent", "vswhere.exe");

        Pc[] pcs =
        [
            new("no-vswhere", absent, source, $"vswhere.exe is not at '{absent}', so the C compiler that builds the vendored SQLite amalgamation cannot be located."),
            new("vswhere-fails", await CommandAsync(at("fails.cmd"), $"@echo {installed}\r\n@exit /b 87\r\n"), source, "vswhere found no Visual Studio installation carrying Microsoft.VisualStudio.Component.VC.Tools.x86.x64 (exit code 87)"),
            new("vswhere-finds-nothing", await CommandAsync(at("silent.cmd"), "@exit /b 0\r\n"), source, "vswhere found no Visual Studio installation carrying Microsoft.VisualStudio.Component.VC.Tools.x86.x64 (exit code 0)"),
            new("no-vcvarsall", await CommandAsync(at("incomplete.cmd"), $"@echo {incomplete}\r\n"), source, $"vswhere named '{incomplete}' as the Visual C++ installation and there is no vcvarsall.bat at '{Path.Combine(incomplete, "VC", "Auxiliary", "Build", "vcvarsall.bat")}'."),
            new("no-source", named, noSource, $"The vendored SQLite amalgamation is not at '{Path.Combine(noSource, "sqlite3.c")}'."),
            new("no-archive", named, source, $"The SQLite compile reported success and produced no archive at '{at("obj", "sqlite", "no-archive", "sqlite3.lib")}'."),
            new(Whole, named, source, Error: null),
        ];

        var project = at("sqlite-errors.proj");

        await File.WriteAllTextAsync(project, ProjectOf(pcs).ToString());

        var build = await ChildRunner.RunAsync(
            "dotnet",
            ["msbuild", project, "-nologo", "-m:1", "-nodeReuse:false", "-tl:off", "-v:minimal"],
            scratch.Path,
            TestDefaults.ProcessHang,
            new Dictionary<string, string?> { ["PATH"] = tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH") });

        var said = build.StandardOutput + build.StandardError;
        var unsaid = pcs.Where(pc => pc.Error is not null && !said.Contains(pc.Error, StringComparison.Ordinal)).Select(pc => pc.Name);

        await Assert.That(string.Join(", ", unsaid)).IsEmpty().Because($"the step did not raise the error that belongs to these PCs. MSBuild said:{Environment.NewLine}{said}");

        // The control: with everything there, the same step ends with an archive and raises no error.
        await Assert.That(File.Exists(archive)).IsTrue().Because(said);
        await Assert.That(said).DoesNotContain(archive);
    }

    /// <summary>
    /// A project that runs the real step once for each PC. A failed one does not stop the rest, and the
    /// properties given here win over those that the file sets.
    /// </summary>
    private static XElement ProjectOf(Pc[] pcs) =>
        new(
            "Project",
            new XAttribute("DefaultTargets", "Every"),
            new XElement(
                "PropertyGroup",
                new XElement("PublishAot", "true"),
                new XElement("BaseIntermediateOutputPath", @"obj\")),
            new XElement("Import", new XAttribute("Project", Path.Combine(RepositoryLayout.Root.FullName, "build", "Sqlite.targets"))),
            new XElement(
                "Target",
                new XAttribute("Name", "Every"),
                pcs.Select(pc => new XElement(
                    "MSBuild",
                    new XAttribute("Projects", "$(MSBuildProjectFullPath)"),
                    new XAttribute("Targets", "CompileTheVendoredSqliteAmalgamation"),
                    new XAttribute("Properties", $@"RuntimeIdentifier={pc.Name};_SqliteVsWhere={pc.VsWhere};SqliteAmalgamationDirectory={pc.Source}\"),
                    new XAttribute("ContinueOnError", "true")))));

    /// <summary>Writes a command file, and the folder it stands in, and returns its path.</summary>
    private static async Task<string> CommandAsync(string file, string text)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, text);

        return file;
    }
}
