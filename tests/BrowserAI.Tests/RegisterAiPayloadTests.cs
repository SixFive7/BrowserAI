// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// How RegisterAI gets into the payload: only when it matches the checksum list published beside it,
/// and with a record of which release it was.
/// </summary>
internal sealed partial class RegisterAiPayloadTests
{
    private const string Script = "Get-RegisterAi.ps1";

    /// <summary>The variable the script takes the token for its API read from. <c>gh</c> does not read it.</summary>
    private const string TokenVariable = "REGISTERAI_GITHUB_TOKEN";

    /// <summary>The hourly limit GitHub gives an address that reads its API unsigned, as its <c>/rate_limit</c> says.</summary>
    private const long UnsignedHourlyLimit = 60;

    /// <summary>What one run of the script did: its exit code, and its two outputs joined.</summary>
    private sealed record ScriptRun(int Exit, string Everything);

    /// <summary>
    /// A file whose hash is not on its list, or a list with no line for it, is refused and nothing is
    /// written. With the release's own list the file is taken and both records are written.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ThePayloadTakesRegisterAiOnlyWhenItMatchesItsChecksumList()
    {
        var exe = await RequireTheRegisterAiThePayloadCarriesAsync();

        using var scratch = await ScratchDirectory.CreateAsync("registerai-payload");

        var from = Directory.CreateDirectory(Path.Combine(scratch.Path, "release")).FullName;
        var payload = Directory.CreateDirectory(Path.Combine(scratch.Path, "payload")).FullName;
        var stamp = Path.Combine(scratch.Path, "registerai.json");
        var placed = Path.Combine(payload, "registerai", "RegisterAI.exe");
        var sums = Path.Combine(from, "SHA256SUMS");
        var hash = await HashAsync(exe);

        await TestFiles.CopyAsync(exe, Path.Combine(from, "RegisterAI.exe"));
        await File.WriteAllTextAsync(Path.Combine(payload, "payload.json"), "{ \"builtUtc\": \"2026-10-03T00:00:00Z\" }");

        string[] arguments = ["-From", from, "-PayloadRoot", payload, "-StampPath", stamp];

        // A list that names another hash.
        await File.WriteAllTextAsync(sums, new string('0', 64) + "  RegisterAI.exe\n");

        var mismatched = await RunAsync(arguments);

        await Assert.That(mismatched.Exit).IsNotEqualTo(0);
        await Assert.That(mismatched.Everything).Contains("Nothing was put in the payload");
        await Assert.That(File.Exists(placed)).IsFalse();
        await Assert.That(File.Exists(stamp)).IsFalse();

        // A list with no line for this file.
        await File.WriteAllTextAsync(sums, hash + "  SomethingElse.exe\n");

        var unlisted = await RunAsync(arguments);

        await Assert.That(unlisted.Exit).IsNotEqualTo(0);
        await Assert.That(unlisted.Everything).Contains("carries no line for RegisterAI.exe");
        await Assert.That(File.Exists(placed)).IsFalse();

        // The release's own list.
        await File.WriteAllTextAsync(sums, hash + "  RegisterAI.exe\n");

        var taken = await RunAsync(arguments);

        await Assert.That(taken.Exit).IsEqualTo(0).Because(taken.Everything);
        await Assert.That(await HashAsync(placed)).IsEqualTo(hash);

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(payload, "payload.json")));
        using var record = JsonDocument.Parse(await File.ReadAllTextAsync(stamp));

        var block = manifest.RootElement.GetProperty("registerai");

        await Assert.That(manifest.RootElement.GetProperty("builtUtc").GetString()).IsEqualTo("2026-10-03T00:00:00Z");
        await Assert.That(block.GetProperty("sha256").GetString()).IsEqualTo(hash);
        await Assert.That(block.GetProperty("source").GetString()).IsEqualTo("folder");
        await Assert.That(record.RootElement.GetProperty("sha256").GetString()).IsEqualTo(hash);
        await Assert.That(record.RootElement.GetProperty("version").GetString()).IsEqualTo(block.GetProperty("version").GetString());
    }

    /// <summary>
    /// With <c>-FromLock</c> only the file the committed record names is taken, and the record stays as it
    /// is.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task FromTheLockOnlyTheRegisterAiTheRecordNamesIsTaken()
    {
        var exe = await RequireTheRegisterAiThePayloadCarriesAsync();

        using var scratch = await ScratchDirectory.CreateAsync("registerai-from-lock");

        var from = Directory.CreateDirectory(Path.Combine(scratch.Path, "release")).FullName;
        var payload = Directory.CreateDirectory(Path.Combine(scratch.Path, "payload")).FullName;
        var stamp = Path.Combine(scratch.Path, "registerai.json");
        var placed = Path.Combine(payload, "registerai", "RegisterAI.exe");
        var hash = await HashAsync(exe);

        await TestFiles.CopyAsync(exe, Path.Combine(from, "RegisterAI.exe"));
        await File.WriteAllTextAsync(Path.Combine(from, "SHA256SUMS"), hash + "  RegisterAI.exe\n");

        string[] arguments = ["-FromLock", "-From", from, "-PayloadRoot", payload, "-StampPath", stamp];

        // A record of another file than the one that matches its own list.
        await File.WriteAllTextAsync(stamp, $$"""{ "tag": "v9.9.9", "sha256": "{{new string('0', 64)}}" }""");

        var other = await RunAsync(arguments);

        await Assert.That(other.Exit).IsNotEqualTo(0);
        await Assert.That(other.Everything).Contains("Nothing was put in the payload");
        await Assert.That(File.Exists(placed)).IsFalse();

        // The record of this file.
        var record = $$"""{ "tag": "v9.9.9", "sha256": "{{hash}}" }""";

        await File.WriteAllTextAsync(stamp, record);

        var taken = await RunAsync(arguments);

        await Assert.That(taken.Exit).IsEqualTo(0).Because(taken.Everything);
        await Assert.That(await HashAsync(placed)).IsEqualTo(hash);
        await Assert.That(await File.ReadAllTextAsync(stamp)).IsEqualTo(record);
    }

    /// <summary>
    /// With no folder named, the newest release is read and its two files are downloaded with no sign-in,
    /// as a build on any other PC does it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It needs the network. <c>gh</c> gets an empty configuration folder and no variable it takes a token
    /// from, so a script that needs <c>gh</c> fails here.
    /// </para>
    /// <para>
    /// Only the one API read is signed in, with the token the developer's own <c>gh</c> holds. Unsigned it
    /// would share GitHub's 60 calls an hour with everything else at this address, and fail when they are
    /// spent. With no token it goes out unsigned. The downloads are never signed in, so a release that is
    /// no longer public fails here. No file, log or message may carry the token.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ThePayloadTakesTheNewestRegisterAiReleaseWithNoGitHubSignIn()
    {
        using var scratch = await ScratchDirectory.CreateAsync("registerai-public");

        var payload = Directory.CreateDirectory(Path.Combine(scratch.Path, "payload")).FullName;
        var stamp = Path.Combine(scratch.Path, "registerai.json");
        var placed = Path.Combine(payload, "registerai", "RegisterAI.exe");
        var token = await GitHubTokenAsync();
        var signedOut = SignedOut(Directory.CreateDirectory(Path.Combine(scratch.Path, "gh")).FullName, token);

        // The control: with these variables gh is signed in to nothing, so the script cannot borrow an
        // account.
        var gh = await TryStartAsync("gh", ["auth", "status"], signedOut);

        await Assert.That(gh is null || gh.Exit != 0).IsTrue().Because($"gh auth status exited 0 under an empty configuration folder, so this run could still sign in: {Scrubbed(gh?.Everything, token)}");

        var taken = await RunAsync(["-PayloadRoot", payload, "-StampPath", stamp], signedOut);
        var said = Scrubbed(taken.Everything, token);

        await Assert.That(token is null || !taken.Everything.Contains(token, StringComparison.Ordinal)).IsTrue()
            .Because("the script printed the token it was handed");
        await Assert.That(taken.Exit).IsEqualTo(0).Because(said);

        // Which read the script made, in its own words, and GitHub's limit for it.
        var read = ApiRead().Match(said);

        await Assert.That(read.Success).IsTrue().Because($"the script named no API read and no limit GitHub answered it with: {said}");

        if (token is null)
        {
            await Assert.That(read.Groups["how"].Value).IsEqualTo("with no sign-in").Because(said);
        }
        else
        {
            await Assert.That(read.Groups["how"].Value).IsEqualTo("signed in with the token handed in " + TokenVariable).Because(said);
            await Assert.That(long.Parse(read.Groups["limit"].Value, CultureInfo.InvariantCulture)).IsGreaterThan(UnsignedHourlyLimit)
                .Because($"GitHub counted a read handed a token against an address's {UnsignedHourlyLimit} calls an hour: {said}");
        }

        using var record = JsonDocument.Parse(await File.ReadAllTextAsync(stamp));

        var root = record.RootElement;
        var tag = root.GetProperty("tag").GetString();

        await Assert.That(root.GetProperty("source").GetString()).IsEqualTo("release");
        await Assert.That(root.GetProperty("repository").GetString()).IsEqualTo("SixFive7/RegisterAI");
        await Assert.That(tag).IsEqualTo("v" + root.GetProperty("version").GetString());
        await Assert.That(root.GetProperty("release").GetString()).IsEqualTo("https://github.com/SixFive7/RegisterAI/releases/tag/" + tag);
        await Assert.That(await HashAsync(placed)).IsEqualTo(root.GetProperty("sha256").GetString());
    }

    /// <summary>
    /// The committed stamp, <c>upstream/payload/registerai.json</c>, names the RegisterAI the payload carries,
    /// by version and by hash.
    /// </summary>
    [Test]
    public async Task TheCommittedStampNamesTheRegisterAiThePayloadCarries()
    {
        var exe = await RequireTheRegisterAiThePayloadCarriesAsync();

        using var stamp = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "upstream", "payload", "registerai.json")));
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryPayload.Layout.Root, "payload.json")));

        var block = manifest.RootElement.GetProperty("registerai");

        await Assert.That(stamp.RootElement.GetProperty("version").GetString()).IsEqualTo(block.GetProperty("version").GetString());
        await Assert.That(stamp.RootElement.GetProperty("sha256").GetString()).IsEqualTo(block.GetProperty("sha256").GetString());
        await Assert.That(await HashAsync(exe)).IsEqualTo(stamp.RootElement.GetProperty("sha256").GetString());
    }

    /// <summary>The committed stamp names a stable RegisterAI release, taken from GitHub.</summary>
    /// <remarks>
    /// A payload can be built from a folder, to work offline or to try a RegisterAI before its release. The
    /// stamp of such a build is refused here, so it cannot be committed.
    /// </remarks>
    [Test]
    public async Task TheCommittedStampNamesAStableRegisterAiRelease()
    {
        var committed = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "upstream", "payload", "registerai.json"));

        await Assert.That(string.Join(Environment.NewLine, NotAStableRelease(committed))).IsEmpty();

        // The controls: every way a stamp can name something else, each one step from the stamp that passes.
        const string Release = "https://github.com/SixFive7/RegisterAI/releases/tag/";

        await Assert.That(NotAStableRelease(stampOf("9.9.9", "v9.9.9", "release", "SixFive7/RegisterAI", Release + "v9.9.9"))).IsEmpty();
        await Assert.That(NotAStableRelease(stampOf("9.9.9", null, "folder", "SixFive7/RegisterAI", null))).IsNotEmpty();
        await Assert.That(NotAStableRelease(stampOf("9.9.10-alpha.0.1", "v9.9.10-alpha.0.1", "release", "SixFive7/RegisterAI", Release + "v9.9.10-alpha.0.1"))).IsNotEmpty();
        await Assert.That(NotAStableRelease(stampOf("9.9.9", "v9.9.8", "release", "SixFive7/RegisterAI", Release + "v9.9.8"))).IsNotEmpty();
        await Assert.That(NotAStableRelease(stampOf("9.9.9", "v9.9.9", "release", "SomebodyElse/RegisterAI", "https://github.com/SomebodyElse/RegisterAI/releases/tag/v9.9.9"))).IsNotEmpty();
        await Assert.That(NotAStableRelease(stampOf("9.9.9", "v9.9.9", "release", "SixFive7/RegisterAI", Release + "v9.9.8"))).IsNotEmpty();

        static string stampOf(string version, string? tag, string source, string repository, string? release) =>
            JsonSerializer.Serialize(new Dictionary<string, string?>
            {
                ["version"] = version,
                ["tag"] = tag,
                ["source"] = source,
                ["repository"] = repository,
                ["release"] = release,
            });
    }

    /// <summary>
    /// The published slice carries the payload's RegisterAI, byte for byte, at the path an install looks for
    /// it beside its own image.
    /// </summary>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedSliceCarriesTheRegisterAiOfThePayload()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var exe = await RequireTheRegisterAiThePayloadCarriesAsync();
        var published = Path.Combine(PublishedSlice.Directory, "payload", BrowserAI.Registration.RegisterAiTool.FolderName, BrowserAI.Registration.RegisterAiTool.FileName);

        await Assert.That(File.Exists(published)).IsTrue().Because($"the published slice holds no '{published}'. Publish again: {PublishedSlice.PublishCommand}");
        await Assert.That(await HashAsync(published)).IsEqualTo(await HashAsync(exe));
        await Assert.That(BrowserAI.Registration.RegisterAiTool.Beside(PublishedSlice.Executable).Executable).IsEqualTo(published);
    }

    private static async Task<string> RequireTheRegisterAiThePayloadCarriesAsync()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var exe = RepositoryPayload.RegisterAi;

        return File.Exists(exe)
            ? exe
            : throw new InvalidOperationException($"The payload holds no '{exe}'. Run: pwsh -File build/payload/Build-Payload.ps1 -FromLock");
    }

    private static async Task<string> HashAsync(string file) =>
        Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(file)));

    /// <summary>Every way a stamp names something other than a stable RegisterAI release, one sentence each.</summary>
    private static List<string> NotAStableRelease(string stamp)
    {
        using var document = JsonDocument.Parse(stamp);

        var root = document.RootElement;
        var version = text(root, "version");
        var tag = text(root, "tag");
        var source = text(root, "source");
        var repository = text(root, "repository");
        var release = text(root, "release");
        var problems = new List<string>();

        if (source is not "release")
        {
            problems.Add($"The stamp's source is '{source}', not 'release': the payload was built from a folder and not from a RegisterAI release. Put the stamp back as the commit has it, and then run: pwsh -File build/payload/Get-RegisterAi.ps1 -FromLock");
        }

        if (repository is not "SixFive7/RegisterAI")
        {
            problems.Add($"The stamp names the repository '{repository}', not SixFive7/RegisterAI.");
        }

        if (version?.Split('.') is not { Length: 3 } parts || !Array.TrueForAll(parts, part => part.Length > 0 && part.All(char.IsAsciiDigit)))
        {
            problems.Add($"The stamp names version '{version}', which is not a stable release: three numbers and no pre-release part.");
        }

        if (tag != "v" + version)
        {
            problems.Add($"The stamp names tag '{tag}' for version '{version}'; a RegisterAI release is tagged v<version>.");
        }

        if (release != "https://github.com/" + repository + "/releases/tag/" + tag)
        {
            problems.Add($"The stamp names the release page '{release}', which is not the page of tag '{tag}'.");
        }

        return problems;

        static string? text(JsonElement owner, string name) =>
            owner.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;
    }

    /// <summary>
    /// The variables of a PC with no GitHub sign-in, for the child alone: an empty configuration folder for
    /// <c>gh</c>, no variable <c>gh</c> takes a token from, and no prompt. The token for the one API read is
    /// in the variable only the script reads.
    /// </summary>
    private static Dictionary<string, string?> SignedOut(string emptyConfiguration, string? token) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["GH_CONFIG_DIR"] = emptyConfiguration,
        ["GH_TOKEN"] = null,
        ["GITHUB_TOKEN"] = null,
        ["GH_ENTERPRISE_TOKEN"] = null,
        ["GITHUB_ENTERPRISE_TOKEN"] = null,
        ["GH_PROMPT_DISABLED"] = "1",
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GCM_INTERACTIVE"] = "never",
        [TokenVariable] = token,
    };

    /// <summary>
    /// The token the developer's own <c>gh</c> holds, or <see langword="null"/> when <c>gh</c> is not
    /// installed or holds no sign-in.
    /// </summary>
    /// <remarks>
    /// It goes to the script in its environment, and never into a file, a log or a message: every text of a
    /// child that is printed here goes through <see cref="Scrubbed"/>.
    /// </remarks>
    private static async Task<string?> GitHubTokenAsync()
    {
        ChildRunner.Result asked;

        try
        {
            asked = await ChildRunner.RunAsync(
                "gh",
                ["auth", "token"],
                Environment.CurrentDirectory,
                TestDefaults.ProcessHang,
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["GH_PROMPT_DISABLED"] = "1",
                    ["GIT_TERMINAL_PROMPT"] = "0",
                    ["GCM_INTERACTIVE"] = "never",
                },
                encoding: new UTF8Encoding(false));
        }
        catch (Exception failure) when (failure is Win32Exception or FileNotFoundException)
        {
            return null;
        }

        var token = asked.StandardOutput.Trim();

        return asked.ExitCode is 0 && token.Length > 0 && !token.Any(char.IsWhiteSpace) ? token : null;
    }

    /// <summary>A child's text with the token taken out, for a message.</summary>
    private static string Scrubbed(string? text, string? token) =>
        token is null || text is null ? text ?? string.Empty : text.Replace(token, "<the token>", StringComparison.Ordinal);

    /// <summary>The line in which the script names its API read and the hourly limit GitHub answered it with.</summary>
    [GeneratedRegex(@"GitHub API read (?<how>[^;\r\n]+); GitHub answered it with an hourly limit of (?<limit>\d+)\.")]
    private static partial Regex ApiRead();

    /// <summary>Runs the script.</summary>
    private static Task<ScriptRun> RunAsync(string[] arguments, IReadOnlyDictionary<string, string?>? environment = null) =>
        StartAsync("pwsh", ["-NoProfile", "-NonInteractive", "-File", RepositoryLayout.Script(Script), .. arguments], environment);

    /// <summary>Runs a program that may not be installed: <see langword="null"/> when it is not.</summary>
    private static async Task<ScriptRun?> TryStartAsync(string file, string[] arguments, IReadOnlyDictionary<string, string?> environment)
    {
        try
        {
            return await StartAsync(file, arguments, environment);
        }
        catch (Exception failure) when (failure is Win32Exception or FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Runs a program, with these variables changed for it alone.</summary>
    private static async Task<ScriptRun> StartAsync(string file, string[] arguments, IReadOnlyDictionary<string, string?>? environment)
    {
        var run = await ChildRunner.RunAsync(
            file,
            arguments,
            Environment.CurrentDirectory,
            TestDefaults.ProcessHang,
            environment,
            encoding: new UTF8Encoding(false));

        return new ScriptRun(run.ExitCode ?? -1, run.StandardOutput + run.StandardError);
    }
}
