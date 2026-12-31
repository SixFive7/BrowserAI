// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The suite asks for the deletion of no folder but its own, whatever a test names and whatever the program would
/// have answered.
/// </summary>
/// <remarks>The folders of the person at this PC are named here to the guard alone. Nothing in this class sends one.</remarks>
internal sealed class DestroyGuardTests
{
    [Test]
    public async Task AFolderOfThePersonIsRefusedHoweverItIsNamed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("destroy-guard");

        var root = ScratchRoot.PathAsComposed;
        var wayOut = Path.Combine(scratch.Path, "way-out");

        await PathAliases.JunctionAsync(wayOut, RepositoryLayout.Root.FullName);

        try
        {
            string[] theirs =
            [
                Folder(Environment.SpecialFolder.MyDocuments),
                Folder(Environment.SpecialFolder.UserProfile),
                Folder(Environment.SpecialFolder.LocalApplicationData),
                Path.GetPathRoot(root)!,
                RepositoryLayout.Root.FullName,
                root,
                root + @"\",
                root + "-of-somebody-else",
                Path.Combine(root, "..", "..", "src"),
                Path.Combine(wayOut, "src"),
                @"relative\path",
                string.Empty,
            ];

            foreach (var folder in theirs)
            {
                await Assert.That(DestroyGuard.RefusalFor(Destroying(folder)) ?? "it would be sent").Contains("nothing was sent").Because($"'{folder}'");
                await Assert.That(DestroyGuard.RefusalFor(WithAnEscape(Destroying(folder))) ?? "it would be sent").Contains("nothing was sent").Because($"'{folder}', with an escape in the tool's name");
            }

            // The suite's own folders, also under another name, and a share where nothing answers.
            using var letter = DosDeviceAlias.Substituting(scratch.Path);

            string[] ours =
            [
                scratch.Path,
                Path.Combine(scratch.Path, "not there yet"),
                scratch.Path.Replace('\\', '/'),
                @"\\?\" + scratch.Path,
                Path.Combine(letter.Root, "session"),
                Path.Combine(ScratchRoot.ProfileScratchAsComposed, "session"),
                @"\\" + DosDeviceAlias.UnreachableShare + @"\session",
            ];

            foreach (var folder in ours)
            {
                await Assert.That(DestroyGuard.RefusalFor(Destroying(folder))).IsNull().Because($"'{folder}'");
            }
        }
        finally
        {
            Directory.Delete(wayOut);
        }

        // Only a request to delete is looked at.
        await Assert.That(DestroyGuard.RefusalFor(Calling(SessionToolSurface.CatchUp, "session", RepositoryLayout.Root.FullName))).IsNull();
        await Assert.That(DestroyGuard.RefusalFor($$$"""{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"{{{SessionToolSurface.Destroy}}}"}]}}""")).IsNull();
        await Assert.That(DestroyGuard.RefusalFor($"{SessionToolSurface.Destroy} in a line that is no JSON")).IsNull();

        // Half of a surrogate pair is no text to the program either, and a test sends one.
        await Assert.That(DestroyGuard.RefusalFor("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"\ud83d","arguments":{}}}""")).IsNull();
    }

    /// <summary>A request that is refused leaves nothing on the way to the program.</summary>
    [Test]
    public async Task EveryClientOfTheSuiteAsksTheGuardBeforeItWrites()
    {
        using var scratch = await ScratchDirectory.CreateAsync("destroy-guard-clients");

        // Not in the suite's scratch folder, and not there.
        var theirs = Path.Combine(RepositoryLayout.Root.FullName, "a folder that is not the suite's");
        var parameters = JsonNode.Parse(Destroying(theirs))!["params"]!;

        // The way out of the pipe client, of the relay's rig and of the background's.
        using var written = new MemoryStream();
        using var channel = new FrameChannel(Stream.Null, written);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => channel.WriteFrameAsync(Destroying(theirs), CancellationToken.None));

        await Assert.That(refused!.Message).Contains("nothing was sent");

        // The background's rig sends text as a test wrote it, and the program reads this name as the same one.
        refused = await Assert.ThrowsAsync<InvalidOperationException>(() => channel.WriteFrameAsync(WithAnEscape(Destroying(theirs)), CancellationToken.None));

        await Assert.That(refused!.Message).Contains("nothing was sent");
        await Assert.That(written.Length).IsEqualTo(0);
        await Assert.That(channel.Sent).IsEmpty();

        await channel.WriteFrameAsync(Destroying(scratch.Path), CancellationToken.None);
        await Assert.That(channel.Sent.Count).IsEqualTo(1);

        // A program that is no BrowserAI and ends at once.
        await using var client = await RawStdioClient.StartAsync(Path.Combine(AppContext.BaseDirectory, ProbeImage.Name + ".exe"), PublishedSlice.Mcp, scratch.Path, new Dictionary<string, string>());

        refused = await Assert.ThrowsAsync<InvalidOperationException>(() => client.EnvelopeAsync("tools/call", parameters.DeepClone()));

        await Assert.That(refused!.Message).Contains("nothing was sent");
    }

    private static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>The same request with one character of the tool's name as a JSON escape.</summary>
    private static string WithAnEscape(string frame) =>
        frame.Replace(SessionToolSurface.Destroy, SessionToolSurface.Destroy.Replace("_", "\\u005f", StringComparison.Ordinal), StringComparison.Ordinal);

    private static string Destroying(string folder) => Calling(SessionToolSurface.Destroy, "directory", folder);

    private static string Calling(string tool, string names, string folder) =>
        JsonRpc.Request(1, "tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = new JsonObject { [names] = folder, ["why"] = "the suite asking its own guard" },
        }).ToJsonString();
}
