// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// What Velopack's CheckForUpdatesAsync offers an installed version, one feed at a time.
// It installs nothing and reaches no network: the "installed" application is a
// TestVelopackLocator, every feed is a folder this program writes, and the call is the one
// BrowserAI's update core makes, with the option it sets, AllowVersionDowngrade.
// usage: FeedOffer <empty output folder>

using System.Reflection;
using System.Text;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

const string Id = "FeedOffer.probe";
const string Installed = "2.0.0";

if (args is not [var root] || (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()))
{
    Console.Error.WriteLine("usage: FeedOffer <empty output folder>");
    return 2;
}

var version = typeof(UpdateManager).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

Console.WriteLine($"Velopack {version}, installed {Installed}, .NET {Environment.Version}");

// A null manifest is a folder with no releases.win.json in it.
(string Name, string Installed, string[]? Versions)[] cells =
[
    ("a newer release", Installed, ["2.1.0"]),
    ("the installed version", Installed, [Installed]),
    ("an older release", Installed, ["1.1.0"]),
    ("two older releases", Installed, ["1.0.0", "1.1.0"]),
    ("an older and a newer release", Installed, ["1.1.0", "2.1.0"]),
    ("installed pre-release above the latest", "2.1.0-alpha.0.5", [Installed]),
    ("a manifest that lists nothing", Installed, []),
    ("no manifest and no package", Installed, null),
];

var failed = false;

foreach (var (name, installed, versions) in cells)
{
    foreach (var allow in new[] { false, true })
    {
        var cell = Path.Combine(root, name.Replace(' ', '-') + (allow ? "-allowed" : "-refused"));
        var feed = Directory.CreateDirectory(Path.Combine(cell, "feed"));
        var packages = Directory.CreateDirectory(Path.Combine(cell, "packages"));

        if (versions is not null)
        {
            await File.WriteAllTextAsync(Path.Combine(feed.FullName, "releases.win.json"), Manifest(versions));
        }

        var log = new Remembering();
        var locator = new TestVelopackLocator(Id, installed, packages.FullName, log);
        var manager = new UpdateManager(new SimpleFileSource(feed), new UpdateOptions { AllowVersionDowngrade = allow }, locator);

        string answer;

        try
        {
            var info = await manager.CheckForUpdatesAsync();
            answer = info is null
                ? "nothing"
                : $"{info.TargetFullRelease.Version}, IsDowngrade={info.IsDowngrade}, deltas={info.DeltasToTarget.Length}";
        }
        catch (Exception e)
        {
            failed = true;
            answer = $"{e.GetType().Name}: {e.Message}";
        }

        Console.WriteLine($"{name} | installed {installed} | AllowVersionDowngrade={allow} | {answer}");

        foreach (var line in log.Lines.Where(static line => line.Contains("feed", StringComparison.OrdinalIgnoreCase) || line.Contains("remote", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("    " + line.Replace(root, "<out>", StringComparison.OrdinalIgnoreCase));
        }
    }
}

return failed ? 1 : 0;

static string Manifest(string[] versions)
{
    var assets = versions.Select(static version =>
        $$"""{"PackageId":"{{Id}}","Version":"{{version}}","Type":"Full","FileName":"{{Id}}-{{version}}-full.nupkg","SHA1":"{{new string('0', 40)}}","SHA256":"{{new string('0', 64)}}","Size":1}""");

    return new StringBuilder("{\"Assets\":[").AppendJoin(',', assets).Append("]}").ToString();
}

internal sealed class Remembering : IVelopackLogger
{
    public List<string> Lines { get; } = [];

    public void Log(VelopackLogLevel logLevel, string? message, Exception? exception) => Lines.Add($"[{logLevel}] {message}");
}
