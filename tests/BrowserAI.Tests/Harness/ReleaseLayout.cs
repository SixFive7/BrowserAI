// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What a release looks like on disk, read out of the release script so that the suite
/// cannot agree with names the script no longer uses.
/// </summary>
/// <remarks>
/// The pack id names the install directory; the download id names the two files a person
/// downloads. <c>Releases/</c> keeps old files, so whether an installer has the current
/// layout is read from the feed manifest, which <c>vpk pack</c> writes on every pack.
/// </remarks>
internal static partial class ReleaseLayout
{
    /// <summary>The channel the release script packs by default.</summary>
    public const string Channel = "win";

    /// <summary>
    /// The variable that points the suite at another feed directory than <c>Releases/</c>. A
    /// directory and not a file, because the installer and its feed manifest have to agree.
    /// </summary>
    public const string FeedVariable = "BROWSERAI_RELEASE_FEED";

    /// <summary>Where <c>vpk</c> writes.</summary>
    public static string Directory { get; } =
        Environment.GetEnvironmentVariable(FeedVariable) is { Length: > 0 } feed
            ? feed
            : Path.Combine(RepositoryLayout.Root.FullName, "Releases");

    /// <summary>The Velopack pack id, which is also the install directory's name.</summary>
    public static string PackId { get; } = ReadVariable("packId");

    /// <summary>The name the downloads are renamed to.</summary>
    public static string DownloadId { get; } = ReadVariable("downloadId");

    /// <summary>
    /// The pack id the suite installs, which is never published. Velopack keeps one Add/Remove
    /// Programs key for each pack id and user, wherever the install is, and an uninstall deletes
    /// it without looking at the location. A test under the shipping id would remove the entry
    /// of a person's own install.
    /// </summary>
    public static string TestPackId { get; } = ReadVariable("testPackId");

    /// <summary>The title of the shipping pack, which names its Start Menu shortcut.</summary>
    public static string PackTitle { get; } = ReadVariable("packTitle");

    /// <summary>
    /// The title of the suite's pack. Velopack 1.2.0 names the Start Menu shortcut after the
    /// title and not the id, also for a silent install, so with a shared title a test's
    /// uninstall would remove the shortcut of a person's own install.
    /// </summary>
    public static string TestPackTitle { get; } = ReadVariable("testPackTitle");

    /// <summary>The user's Start Menu folder, where Velopack puts the shortcut.</summary>
    public static string StartMenuPrograms { get; } =
        Environment.GetFolderPath(Environment.SpecialFolder.Programs);

    /// <summary>The name of the suite's own installer, chosen so that nobody takes it for a release.</summary>
    public static string TestDownloadId { get; } = ReadVariable("testDownloadId");

    /// <summary>
    /// What the download names carry after the id: nothing on the default channel, and the
    /// channel's name on any other, so that two packs into one directory do not overwrite each
    /// other.
    /// </summary>
    public static string DownloadSuffix { get; } =
        string.Equals(Channel, ReadVariable("defaultChannel"), StringComparison.Ordinal)
            ? string.Empty
            : $"-{Channel}";

    /// <summary>The installer a person downloads, if this machine has built one.</summary>
    public static string SetupExecutable { get; } = Path.Combine(Directory, $"{DownloadId}{DownloadSuffix}.exe");

    /// <summary>The portable archive beside it.</summary>
    public static string PortableArchive { get; } = Path.Combine(Directory, $"{DownloadId}{DownloadSuffix}.zip");

    /// <summary>The feed manifest <c>vpk</c> writes on every pack.</summary>
    public static string FeedManifest { get; } = Path.Combine(Directory, $"releases.{Channel}.json");

    /// <summary>Where the suite's pack goes: a directory of its own, so that an upload of the feed directory cannot pick it up.</summary>
    public static string TestDirectory { get; } = Path.Combine(Directory, "test-pack");

    /// <summary>The installer the suite may run.</summary>
    public static string TestSetupExecutable { get; } = Path.Combine(TestDirectory, $"{TestDownloadId}-installer.exe");

    /// <summary>
    /// Where <c>New-Release.ps1 -TestPackOnly</c> packs the same publish again under the shipping
    /// id. Two packs of one publish can be compared; the last release's pack is another publish.
    /// </summary>
    public static string TwinDirectory { get; } = Path.Combine(TestDirectory, "twin");

    /// <summary>
    /// The shipping-id package of the same version as a test pack: the twin, or in a release run
    /// the shipping pack itself. <see langword="null"/> when that is not there.
    /// </summary>
    public static FileInfo? ShippingTwinOf(FileInfo testPackage) => ShippingTwinOf(testPackage, Directory, SuiteEnvironment.IsReleaseRun);

    /// <summary>The same, in a release folder and for a run that a test names.</summary>
    /// <remarks>
    /// A release run counts for the package at the top of the folder, which was packed before the
    /// run began. The gate makes a twin as well, and a fault in the package is not in that one.
    /// </remarks>
    internal static FileInfo? ShippingTwinOf(FileInfo testPackage, string releases, bool isReleaseRun)
    {
        ArgumentNullException.ThrowIfNull(testPackage);

        var prefix = $"{TestPackId}-";
        var suffix = "-full.nupkg";

        if (!testPackage.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !testPackage.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var version = testPackage.Name[prefix.Length..^suffix.Length];
        var name = $"{PackId}-{version}{suffix}";

        string[] places = isReleaseRun ? [releases] : [Path.Combine(releases, Path.GetRelativePath(Directory, TwinDirectory)), releases];

        return places.Select(place => new FileInfo(Path.Combine(place, name))).FirstOrDefault(static candidate => candidate.Exists);
    }

    /// <summary>
    /// The binary this run's test pack carries, as an entry name in the package, and the publish
    /// it has to equal: the release publish in a release run, the ordinary one in any other.
    /// </summary>
    public static IReadOnlyList<(string Entry, string Published)> PackedBinaries => LazyPackedBinaries.Value;

    /// <summary>Where a release publishes the executable, and packs its test installer from.</summary>
    public static string ReleasePublish => Path.Combine(RepositoryLayout.Root.FullName, "artifacts", "publish-release");

    private static readonly Lazy<IReadOnlyList<(string Entry, string Published)>> LazyPackedBinaries =
        new(() => PackedBinariesFor(fromReleasePublish: SuiteEnvironment.IsReleaseRun));

    /// <summary>The binary a pack carries, and the file it has to equal.</summary>
    public static IReadOnlyList<(string Entry, string Published)> PackedBinariesFor(bool fromReleasePublish) =>
        fromReleasePublish
            ? [("lib/app/BrowserAI.exe", Path.Combine(ReleasePublish, "BrowserAI.exe"))]
            : [("lib/app/BrowserAI.exe", PublishedSlice.Executable)];

    /// <summary>
    /// Why the test pack does not carry the binaries this run tests, or <see langword="null"/>.
    /// The installer tests would otherwise run the hooks of an older build. Compared by bytes,
    /// because two publishes of one tree differ. Read once per run.
    /// </summary>
    public static Task<string?> TestPackMismatchAsync() => LazyTestPackMismatch.Value;

    private static readonly Lazy<Task<string?>> LazyTestPackMismatch = new(() =>
        FullPackage(test: true) is { } package
            ? MismatchBetweenAsync(package.FullName, PackedBinaries)
            : Task.FromResult<string?>($"there is no {TestPackId} package under {TestDirectory}"));

    /// <summary>The first difference between a package and these published binaries, or <see langword="null"/>.</summary>
    public static async Task<string?> MismatchBetweenAsync(string package, IReadOnlyList<(string Entry, string Published)> binaries)
    {
        ArgumentNullException.ThrowIfNull(binaries);

        var name = Path.GetFileName(package);

        try
        {
            await using var archive = await System.IO.Compression.ZipFile.OpenReadAsync(package, CancellationToken.None);

            foreach (var (entry, published) in binaries)
            {
                if (archive.GetEntry(entry) is not { } packed)
                {
                    return $"{name} carries no {entry}";
                }

                if (!File.Exists(published))
                {
                    return $"{published} is not there to compare {name} against";
                }

                string inside;

                await using (var stream = await packed.OpenAsync(CancellationToken.None))
                {
                    inside = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream));
                }

                var outside = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(published)));

                if (!string.Equals(inside, outside, StringComparison.Ordinal))
                {
                    return $"{name}'s {entry} is not {published}, so the pack is not the build this run tested. "
                        + "Publish the program and run: pwsh -File build/release/New-Release.ps1 -TestPackOnly (every gate driver does)";
                }
            }

            return null;
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return $"{package} could not be read: {failure.Message}";
        }
    }

    /// <summary>The feed manifest beside the suite's installer.</summary>
    public static string TestFeedManifest { get; } = Path.Combine(TestDirectory, $"releases.{Channel}.json");

    /// <summary>The newest full package of the test pack or the shipping pack, or <see langword="null"/>.</summary>
    public static FileInfo? FullPackage(bool test) =>
        FullPackageIn(test ? TestDirectory : Directory, test ? TestPackId : PackId, SearchOption.TopDirectoryOnly);

    /// <summary>The newest full package with this id in a folder, or <see langword="null"/>.</summary>
    /// <remarks>
    /// Only one with a whole version in its name and nothing else, as <c>vpk</c> writes it. Somebody can keep an older
    /// one there under a name of his own to compare with, and <c>Clear-TestPackFeed.ps1</c> leaves that alone.
    /// </remarks>
    internal static FileInfo? FullPackageIn(string folder, string packId, SearchOption depth)
    {
        var directory = new DirectoryInfo(folder);

        return directory.Exists
            ? directory.EnumerateFiles($"{packId}-*-full.nupkg", depth)
                .Where(file => WholeVersion().IsMatch(file.Name[(packId.Length + 1)..^"-full.nupkg".Length]))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault()
            : null;
    }

    [GeneratedRegex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$")]
    private static partial Regex WholeVersion();

    /// <summary>
    /// The Add/Remove Programs keys of this user. Velopack names a key for the pack id and not
    /// the location, so two installs of one id share it.
    /// </summary>
    public const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>The key the suite's own installs write, and the only one it judges.</summary>
    public static string TestUninstallKey { get; } = $@"{UninstallKeyPath}\{TestPackId}";

    /// <summary>The command that removes a leftover key by hand.</summary>
    public static string ClearTheLeftoverKey { get; } = $@"reg delete ""HKCU\{TestUninstallKey}"" /f";

    /// <summary>What an uninstall entry on this machine is.</summary>
    internal enum UninstallKeyState
    {
        /// <summary>No key.</summary>
        Absent,

        /// <summary>A key whose install location is gone, or lies under the suite's scratch root.</summary>
        Dangling,

        /// <summary>A key of a directory that exists and is not the suite's.</summary>
        Real,
    }

    /// <summary>
    /// Classifies an uninstall entry by its <c>InstallLocation</c>, <see langword="null"/> when
    /// there is no key. It reads no registry, so a test can drive every case. Only the test id is
    /// judged: a person's own install under the shipping id is no fault.
    /// </summary>
    internal static UninstallKeyState Judge(string? installLocation, string scratchRoot)
    {
        if (installLocation is null)
        {
            return UninstallKeyState.Absent;
        }

        if (installLocation.Length is 0 || !System.IO.Directory.Exists(installLocation))
        {
            return UninstallKeyState.Dangling;
        }

        // The scratch root itself counts as well.
        return WindowWatch.IsUnder(Path.GetFullPath(installLocation) + "\\", Path.GetFullPath(scratchRoot))
            ? UninstallKeyState.Dangling
            : UninstallKeyState.Real;
    }

    private static readonly ConcurrentDictionary<string, byte> UnderWay = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The roots this run has an install of the suite's pack in at this moment.</summary>
    internal static ICollection<string> RootsUnderWay => UnderWay.Keys;

    /// <summary>
    /// Says that this run installs the suite's pack into a root, until the result is disposed. A test does
    /// that before it starts the installer, and ends it once it has taken everything back.
    /// </summary>
    /// <remarks>
    /// Other tests run beside an installer test, and some of them read what this machine can do. The entry
    /// of an install that is under way is no leftover, and would tell them that there is no installer.
    /// </remarks>
    public static IDisposable InstallingInto(string installRoot) => new InstallUnderWay(installRoot);

    /// <summary>
    /// The <c>InstallLocation</c> of a leftover entry under the test id: empty when the key has
    /// none, <see langword="null"/> when there is no key, or when this run's own install wrote it and
    /// is still under way.
    /// </summary>
    public static string? LeftoverTestInstallLocation()
    {
        // Read before the key. An install that ends in between takes its key along first.
        var underWay = RootsUnderWay;

        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(TestUninstallKey);

        return key is null ? null : Leftover(key.GetValue("InstallLocation") as string, underWay);
    }

    /// <summary>
    /// What an entry with this location leaves behind, while installs into these roots are under way: the
    /// location, empty for an entry without one, or <see langword="null"/> when the entry is theirs.
    /// </summary>
    /// <remarks>
    /// The installer makes the key first and writes its values after that, so an entry without a location is
    /// theirs as well for as long as one is under way.
    /// </remarks>
    internal static string? Leftover(string? installLocation, ICollection<string> underWay)
    {
        ArgumentNullException.ThrowIfNull(underWay);

        return installLocation is { Length: > 0 }
            ? underWay.Any(root => string.Equals(root, AsRoot(installLocation), StringComparison.OrdinalIgnoreCase)) ? null : installLocation
            : underWay.Count > 0 ? null : string.Empty;
    }

    /// <summary>A root in the one spelling the two sides are compared in.</summary>
    private static string AsRoot(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>One install this run has under way.</summary>
    private sealed class InstallUnderWay : IDisposable
    {
        private readonly string _root;

        public InstallUnderWay(string installRoot)
        {
            _root = AsRoot(installRoot);

            if (!UnderWay.TryAdd(_root, 0))
            {
                throw new InvalidOperationException($"This run installs into '{_root}' already.");
            }
        }

        public void Dispose() => _ = UnderWay.TryRemove(_root, out _);
    }

    /// <summary>
    /// Whether this run removed an entry that a stopped run left. Done once, before the entry is
    /// judged, so that one this run leaves is still seen.
    /// </summary>
    private static readonly Lazy<bool> StoppedRunsEntryRemoved = new(static () => RemoveAStoppedRunsEntry(TestUninstallKey, ScratchRoot.ProfileScratchAsComposed, InstallerLock.IsHeldForThisRun));

    /// <summary>
    /// Removes an uninstall entry whose install lay under the suite's scratch root and is gone,
    /// which a test host stopped between an install and its uninstall leaves. A folder that still
    /// exists can be an install under way, and an entry without a location can be anybody's, so
    /// both stay. So does every entry when this run does not hold the installer lock, because
    /// another run is then at work under the same id.
    /// </summary>
    internal static bool RemoveAStoppedRunsEntry(string keyPath, string scratchRoot, bool holdsTheLock)
    {
        if (!holdsTheLock)
        {
            return false;
        }

        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keyPath))
        {
            if (key?.GetValue("InstallLocation") is not string { Length: > 0 } location
                || System.IO.Directory.Exists(location)
                || !Path.GetFullPath(location).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(scratchRoot)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        return true;
    }

    /// <summary>
    /// Whether the suite's installer is there and its feed manifest names the test id.
    /// <see langword="false"/> is no defect: the release script has not run, or it ran before the
    /// layout changed.
    /// </summary>
    public static async Task<bool> HasCurrentInstallerAsync()
    {
        _ = StoppedRunsEntryRemoved.Value;

        if (!File.Exists(TestSetupExecutable) || !File.Exists(TestFeedManifest) || LeftoverTestInstallLocation() is not null)
        {
            return false;
        }

        try
        {
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(TestFeedManifest));

            if (!manifest.RootElement.TryGetProperty("Assets", out var assets))
            {
                return false;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.TryGetProperty("PackageId", out var id)
                    && string.Equals(id.GetString(), TestPackId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception failure) when (failure is JsonException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What is wrong, or what is there, for the coverage block.</summary>
    public static async Task<string> WitnessAsync() =>
        !File.Exists(TestSetupExecutable)
            ? $"{TestSetupExecutable} (nothing has packed one)"
            : LeftoverTestInstallLocation() is { } leftover
                ? $"HKCU\\{TestUninstallKey} survived a previous run, pointing at '{(leftover.Length is 0 ? "<no InstallLocation>" : leftover)}'. "
                    + "Every key under the TEST id is one this suite wrote, so one that outlived a run is a run that did not clean up -- and Settings is showing an uninstall entry for something that is not there. "
                    + $"Clear it with: {ClearTheLeftoverKey}"
                : await HasCurrentInstallerAsync()
                    ? TestSetupExecutable + (StoppedRunsEntryRemoved.Value ? $" (HKCU\\{TestUninstallKey}, which a stopped run left, was removed first)" : string.Empty)
                    : $"{TestSetupExecutable} exists but {Path.GetFileName(TestFeedManifest)} names no package with the id '{TestPackId}', so it was packed under a different layout";

    /// <summary>
    /// The asset names a release publishes, as the script writes them: templates with the
    /// script's own variables in them.
    /// </summary>
    public static IReadOnlyList<string> UploadSet { get; } =
        ReadUploadSet(RepositoryCopy.Text(RepositoryCopy.ReleaseScript));

    /// <summary>The quoted names inside the script's <c>$uploadSet</c> declaration, in their order.</summary>
    internal static List<string> ReadUploadSet(string script)
    {
        var block = UploadSetBlock().Match(script);

        if (!block.Success)
        {
            throw new InvalidOperationException(
                "build/release/New-Release.ps1 no longer declares $uploadSet as an @( ) list of double-quoted names, "
                + "so the suite cannot read what a release publishes out of it -- and an upload set nothing reads back is a judgement again.");
        }

        return [.. QuotedName().Matches(block.Groups["body"].Value).Select(name => name.Groups["name"].Value)];
    }

    /// <summary>The declaration, from <c>$uploadSet = @(</c> to the closing parenthesis in column one.</summary>
    [GeneratedRegex(@"(?ms)^\$uploadSet\s*=\s*@\(\s*?$(?<body>.*?)^\)")]
    private static partial Regex UploadSetBlock();

    [GeneratedRegex("\"(?<name>[^\"]+)\"")]
    private static partial Regex QuotedName();

    /// <summary>
    /// One variable the release script assigns. Read from the copy the build compiled in, because
    /// the callers are static initialisers, which cannot await a file.
    /// </summary>
    private static string ReadVariable(string name)
    {
        var script = RepositoryCopy.Text(RepositoryCopy.ReleaseScript);
        var match = Regex.Match(script, $@"(?m)^\${name}\s*=\s*'(?<value>[^']+)'");

        return match.Success
            ? match.Groups["value"].Value
            : throw new InvalidOperationException(
                $"build/release/New-Release.ps1 no longer assigns ${name} as a single-quoted literal, so the suite cannot read the release layout out of it.");
    }
}
