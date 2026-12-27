// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Registration;
using BrowserAI.TestProbe;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The stand-ins the registration arms are driven through answer with documents the payload's
/// RegisterAI could have written: each is held to the JSON Schema <c>RegisterAI.exe describe</c>
/// publishes of its own output.
/// </summary>
/// <remarks>
/// <b>Added 2026-12-26 with RegisterAI 1.0.0's contract.</b> Every arm about what BrowserAI makes of
/// an answer reads one of these documents, so a stand-in that drifts from the tool would keep those
/// arms green over a tool that answers something else. The schema is read from the payload in the
/// run, and never copied here.
/// </remarks>
internal sealed class FakeRegisterAiTests
{
    /// <summary>
    /// Every document <see cref="FakeRegisterAi"/> writes, over every state, verb and approval it
    /// models, and the ones the second process's stand-in writes, are valid by the published schema.
    /// </summary>
    /// <remarks>
    /// One allowance, and it is stated: the schema lists the ids of the apps this RegisterAI knows,
    /// and the invented app is not one of them. Red against a fake without <c>dryRun</c> or an
    /// entry's <c>enabled</c>, and against one that gave a status an <c>action</c> in place of a state.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryDocumentTheStandInsWriteIsOneRegisterAiPublishes()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var install = await ScratchDirectory.CreateAsync("fake-registerai");
        using var shared = await ScratchDirectory.CreateAsync("fake-registerai-shared");
        using var describe = await DescribeAsync(install.Path);

        var schema = PublishedSchema.Of(describe.RootElement);
        var server = InstalledLayout.ServerIn(install.Path);

        _ = await InstalledLayout.CreateAsync(install.Path);

        var faults = new List<string>();
        var documents = 0;

        foreach (var (what, make) in States(server))
        {
            foreach (var approval in new[] { null, ApprovalWords.Approve, ApprovalWords.Unset })
            {
                var tool = make();

                tool.Knows.Add(TestApps.UnheardHarness);

                foreach (var verb in new[] { "status", "register", "register", "status", "unregister", "unregister" })
                {
                    await heldAsync(
                        await tool.RunAsync(McpRegistrar.Arguments(verb, apps: null, install.Path, replace: false, server, ["--mcp"], toolApproval: verb is "register" ? approval : null), McpRegistrar.ToolBudget),
                        $"{verb} over {what} with {approval ?? "no word"}");
                }

                // And with apps left out, since 2026-12-27: one, and every one.
                foreach (var leftOut in new List<string>[] { [TestApps.Codex.Key], Ids })
                {
                    tool = make();
                    tool.Knows.Add(TestApps.UnheardHarness);

                    await heldAsync(
                        await tool.RunAsync(McpRegistrar.Arguments("register", apps: null, install.Path, replace: false, server, ["--mcp"], toolApproval: approval, leftOut: leftOut), McpRegistrar.ToolBudget),
                        $"register without {string.Join(" ", leftOut)} over {what} with {approval ?? "no word"}");
                }
            }
        }

        // One app by name, and a usage error, which has no result.
        await heldAsync(await new FakeRegisterAi().RunAsync(McpRegistrar.Arguments("register", ["codex"], install.Path, replace: true, server), McpRegistrar.ToolBudget), "register --harness codex --replace");
        await heldAsync(await new FakeRegisterAi().RunAsync(McpRegistrar.Arguments("register", ["cursor"], install.Path, replace: false, server), McpRegistrar.ToolBudget), "a usage error");

        foreach (var verb in new[] { "status", "register", "status", "unregister", "unregister" })
        {
            await heldAsync(await new SharedRegisterAi(shared.Path, "suite").RunAsync(McpRegistrar.Arguments(verb, apps: null, install.Path, replace: false, server), McpRegistrar.ToolBudget), $"the second process's {verb}");
        }

        foreach (var before in new[] { "register", "unregister" })
        {
            _ = await new SharedRegisterAi(shared.Path, "suite").RunAsync(McpRegistrar.Arguments(before, apps: null, install.Path, replace: false, server), McpRegistrar.ToolBudget);
            await heldAsync(await new SharedRegisterAi(shared.Path, "suite").RunAsync(McpRegistrar.Arguments("register", apps: null, install.Path, replace: false, server, leftOut: [TestApps.Codex.Key]), McpRegistrar.ToolBudget), $"the second process's register without an app, after its {before}");
        }

        await Assert.That(string.Join(Environment.NewLine, faults)).IsEmpty();
        await Assert.That(documents).IsGreaterThan(100);

        async Task heldAsync(ToolRun run, string what)
        {
            documents++;

            using var document = JsonDocument.Parse(run.Output);

            faults.AddRange(schema.FaultsOf(document.RootElement).Select(fault => $"{what}: {fault}"));

            // The exit code of the process is the one in the document, by the contract.
            await Assert.That(run.ExitCode).IsEqualTo(document.RootElement.GetProperty("exitCode").GetInt32()).Because(what);
        }
    }

    /// <summary>
    /// What RegisterAI refuses as a usage error the stand-in refuses too, with the same exit code, no
    /// result and a sentence of its own, and the stand-in's <c>describe</c> names the apps the way
    /// RegisterAI's does.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-27, for the maintainer's 16 b</b>: an id RegisterAI does not know, passed to
    /// the option that leaves an app out, ends the whole call, so BrowserAI asks which it knows
    /// first; a stand-in that let such an id through would keep a pass that never asks green. The
    /// real one is asked in the run and changes nothing: a usage error starts no app. <i>Corrected
    /// the same day (previously <c>WhatRegisterAiRefusesAsAUsageErrorTheStandInRefusesInTheSameWords</c>,
    /// which compared the sentences)</i>: RegisterAI may word a refusal otherwise in any version, and
    /// BrowserAI reads the code.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhatRegisterAiRefusesAsAUsageErrorTheStandInRefusesToo()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var install = await ScratchDirectory.CreateAsync("fake-registerai-usage");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var server = InstalledLayout.ServerIn(install.Path);
        var real = (await ScratchHomes.CreateAsync(Path.Combine(install.Path, "homes"))).Tool(RepositoryPayload.RegisterAi);
        var fake = new FakeRegisterAi();

        foreach (var (verb, apps, leftOut) in new (string Verb, List<string>? Apps, List<string> LeftOut)[]
        {
            ("register", null, ["nonesuch"]),
            ("register", null, ["codex", "nonesuch"]),
            ("register", null, ["all"]),
            ("register", ["codex"], ["claude-code"]),
            ("register", ["nonesuch"], []),
            ("status", null, ["codex"]),
            ("unregister", null, ["codex"]),
        })
        {
            var arguments = McpRegistrar.Arguments(verb, apps, install.Path, replace: false, server, leftOut: leftOut);
            var (theirs, ours) = (await real.RunAsync(arguments, McpRegistrar.ToolBudget), await fake.RunAsync(arguments, McpRegistrar.ToolBudget));
            var what = string.Join(" ", arguments);

            using var refused = JsonDocument.Parse(theirs.Output);
            using var stood = JsonDocument.Parse(ours.Output);

            await Assert.That(theirs.ExitCode).IsEqualTo(2).Because(what);
            await Assert.That(ours.ExitCode).IsEqualTo(theirs.ExitCode).Because(what);

            foreach (var document in new[] { refused, stood })
            {
                await Assert.That(document.RootElement.GetProperty("results").GetArrayLength()).IsEqualTo(0).Because(what);
                await Assert.That(document.RootElement.GetProperty("error").GetString()).IsNotNullOrWhiteSpace().Because(what);
            }
        }

        using var published = JsonDocument.Parse((await real.RunAsync(["describe"], McpRegistrar.ToolBudget)).Output);
        using var described = JsonDocument.Parse((await fake.RunAsync(["describe"], McpRegistrar.ToolBudget)).Output);

        await Assert.That(harnesses(described)).IsEqualTo(harnesses(published));
        await Assert.That(described.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(published.RootElement.GetProperty("schema").GetInt32());
        await Assert.That(string.Join(", ", described.RootElement.EnumerateObject().Select(static key => key.Name).Except(published.RootElement.EnumerateObject().Select(static key => key.Name)))).IsEmpty();

        static string harnesses(JsonDocument document) =>
            string.Join(", ", document.RootElement.GetProperty("harnesses").EnumerateArray().Select(static harness => $"{harness.GetProperty("id").GetString()} {harness.GetProperty("name").GetString()}"));
    }

    /// <summary>
    /// The control: a document that is not what the schema says is found out, for each kind of
    /// rule the schema uses, and a schema with a rule this reader does not know is refused.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADocumentThatIsNotWhatIsPublishedIsFoundOut()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var install = await ScratchDirectory.CreateAsync("fake-registerai-control");
        using var describe = await DescribeAsync(install.Path);

        var schema = PublishedSchema.Of(describe.RootElement);
        var run = await new FakeRegisterAi().RunAsync(McpRegistrar.Arguments("register", apps: null, install.Path, replace: false, @"C:\x\BrowserAI.exe"), McpRegistrar.ToolBudget);

        foreach (var (what, doctor) in new (string What, Action<JsonNode> Doctor)[]
        {
            ("a key that is missing", document => document.AsObject().Remove("dryRun")),
            ("another schema", document => document["schema"] = 2),
            ("an exit code nobody publishes", document => document["exitCode"] = 9),
            ("a word where a number goes", document => document["exitCode"] = "0"),
            ("an action nobody publishes", document => document["results"]![0]!["action"] = "client-not-found"),
            ("an advice nobody publishes", document => document["results"]![0]!["advice"]![0]!["code"] = "codex-new-thread"),
            ("a key of an entry that is missing", document => document["results"]![1]!["after"]!.AsObject().Remove("enabled")),
            ("a list that is a word", document => document["results"]![1]!["ran"] = "nothing"),
        })
        {
            var document = JsonNode.Parse(run.Output)!;

            doctor(document);

            using var doctored = JsonDocument.Parse(document.ToJsonString());

            await Assert.That(schema.FaultsOf(doctored.RootElement)).IsNotEmpty().Because(what);
        }

        using var plain = JsonDocument.Parse(run.Output);

        await Assert.That(string.Join("; ", schema.FaultsOf(plain.RootElement))).IsEmpty();

        using var later = JsonDocument.Parse("""{"output":{"type":"object","minProperties":3}}""");

        await Assert.That(() => PublishedSchema.Of(later.RootElement).FaultsOf(plain.RootElement)).Throws<NotSupportedException>().WithMessageContaining("minProperties", StringComparison.Ordinal);
    }

    /// <summary>The apps the suite speaks of are ones the payload's RegisterAI knows, each by the name it publishes.</summary>
    /// <remarks>An app RegisterAI learns later needs nothing here: this holds the names that are used, and lists none that are not.</remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheAppsTheSuiteSpeaksOfAreRegisterAisByIdAndName()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var known = await HarnessVariables.AppsAsync();

        await Assert.That(string.Join(", ", TestApps.All.Except(known))).IsEmpty();
        await Assert.That(string.Join(", ", new FakeRegisterAi().Knows.Select(harness => new AiApp(harness.Id, harness.Name)).Except(known))).IsEmpty();
        await Assert.That(known).DoesNotContain(TestApps.Unheard);
    }

    /// <summary>Every state the fake models, each made anew for one run.</summary>
    private static IEnumerable<(string What, Func<FakeRegisterAi> Make)> States(string server)
    {
        const string Theirs = @"D:\someone\else\current\BrowserAI.exe";

        yield return ("nothing", () => new FakeRegisterAi());
        yield return ("entries of ours", () => registered(server));
        yield return ("entries of ours, approved", () => with(registered(server), tool => (tool.Claude.Allows, tool.Approvals["codex"]) = (true, ApprovalWords.Approve)));
        yield return ("entries of others", () => registered(Theirs));
        yield return ("entries whose program is gone", () => with(registered(server), tool => tool.ProgramIsGone.UnionWith(Ids)));
        yield return ("entries switched off", () => with(registered(server), tool => tool.SwitchedOff.UnionWith(Ids)));
        yield return ("settings that cannot be read", () => with(new FakeRegisterAi(), tool => tool.Unreadable.UnionWith(Ids)));
        yield return ("no app at all", () => with(new FakeRegisterAi(), tool => tool.Missing.UnionWith(Ids)));
        yield return ("entries of ours and no app", () => with(registered(server), tool => tool.Missing.UnionWith(Ids)));
        yield return ("writes that fail", () => with(new FakeRegisterAi(), tool => tool.Failing.UnionWith(Ids)));
        yield return ("removals that fail and take the entry out all the same", () => with(registered(server), tool => with(tool, failing => failing.Failing.UnionWith(Ids)).LosingTheEntry.UnionWith(Ids)));
        yield return ("an approval without an entry", () => with(new FakeRegisterAi(), tool => tool.Claude.Allows = true));
        yield return ("a settings file that cannot be read and no entry", () => with(new FakeRegisterAi(), tool => tool.Claude.Unreadable = "it is not strict JSON"));
        yield return ("approvals that are not kept", () => with(registered(server), tool => tool.NotKeeping.UnionWith(Ids)));
        yield return ("approvals that are not read back", () => with(registered(server), tool => tool.ReadBackSpent.UnionWith(Ids)));
        yield return ("a status with something wrong", () => with(registered(server), tool => tool.StatusErrors["codex"] = "Its settings could not all be read."));
        yield return ("a deny rule", () => with(registered(server), tool => tool.Claude.Denies = true));
        yield return ("an ask rule for every server", () => with(registered(server), tool => tool.Claude.AsksForEveryServer = true));
        yield return ("a settings file that cannot be read", () => with(registered(server), tool => tool.Claude.Unreadable = "it is not strict JSON"));
        yield return ("a settings file that cannot be written", () => with(registered(server), tool => (tool.Claude.Allows, tool.Claude.WriteProblem) = (true, "it is read-only")));

        static FakeRegisterAi registered(string command)
        {
            var tool = new FakeRegisterAi();

            foreach (var id in Ids)
            {
                tool.Register(id, command);
            }

            return tool;
        }

        static FakeRegisterAi with(FakeRegisterAi tool, Action<FakeRegisterAi> change)
        {
            change(tool);
            return tool;
        }
    }

    /// <summary>Every app of these runs, by id.</summary>
    private static List<string> Ids => [.. TestApps.All.Append(TestApps.Unheard).Select(static app => app.Key)];

    private static async Task<JsonDocument> DescribeAsync(string directory)
    {
        var homes = await ScratchHomes.CreateAsync(Path.Combine(directory, "homes"));
        var run = await homes.Tool(RepositoryPayload.RegisterAi).RunAsync(["describe"], McpRegistrar.ToolBudget);

        await Assert.That(run.Failure).IsNull();
        return JsonDocument.Parse(run.Output);
    }

    /// <summary>
    /// The part of JSON Schema 2020-12 that RegisterAI's published schema uses, and nothing more:
    /// a rule it does not know is refused, so that a later schema is never read for less than it says.
    /// </summary>
    /// <param name="root">The schema.</param>
    private sealed class PublishedSchema(JsonElement root)
    {
        /// <summary>What a schema says about itself, which no document is held to.</summary>
        private static readonly HashSet<string> Annotations = [with(StringComparer.Ordinal), "$schema", "$defs", "title", "description"];

        /// <summary>Reads the schema out of what <c>describe</c> prints.</summary>
        /// <param name="describe">The document.</param>
        /// <returns>The schema of RegisterAI's own output.</returns>
        public static PublishedSchema Of(JsonElement describe) => new(describe.GetProperty("output"));

        /// <summary>What of a document is not as the schema says.</summary>
        /// <param name="document">The document.</param>
        /// <returns>One sentence per fault.</returns>
        public List<string> FaultsOf(JsonElement document)
        {
            var faults = new List<string>();

            Hold(document, root, "the document", faults);
            return faults;
        }

        private void Hold(JsonElement value, JsonElement schema, string at, List<string> faults)
        {
            foreach (var rule in schema.EnumerateObject())
            {
                switch (rule.Name)
                {
                    case "type":
                        List<string> types = rule.Value.ValueKind is JsonValueKind.Array ? [.. rule.Value.EnumerateArray().Select(static type => type.GetString()!)] : [rule.Value.GetString()!];

                        if (!types.Exists(type => IsOfType(value, type)))
                        {
                            faults.Add($"{at} is {value.ValueKind}, and not {string.Join(" or ", types)}");
                            return;
                        }

                        break;

                    case "const":
                        if (!JsonElement.DeepEquals(value, rule.Value))
                        {
                            faults.Add($"{at} is {value.GetRawText()}, and not {rule.Value.GetRawText()}");
                        }

                        break;

                    case "enum":
                        // The invented app's id, which is what no RegisterAI has heard of.
                        if (!rule.Value.EnumerateArray().Any(allowed => JsonElement.DeepEquals(value, allowed)) && !(at.EndsWith(".harness", StringComparison.Ordinal) && value.ValueEquals(TestApps.Unheard.Key)))
                        {
                            faults.Add($"{at} is {value.GetRawText()}, and not one of {rule.Value.GetRawText()}");
                        }

                        break;

                    case "required":
                        faults.AddRange(rule.Value.EnumerateArray().Select(static name => name.GetString()!).Where(name => value.ValueKind is JsonValueKind.Object && !value.TryGetProperty(name, out _)).Select(name => $"{at} has no '{name}'"));
                        break;

                    case "properties":
                        foreach (var property in rule.Value.EnumerateObject())
                        {
                            if (value.ValueKind is JsonValueKind.Object && value.TryGetProperty(property.Name, out var inner))
                            {
                                Hold(inner, property.Value, $"{at}.{property.Name}", faults);
                            }
                        }

                        break;

                    case "items":
                        if (value.ValueKind is JsonValueKind.Array)
                        {
                            foreach (var (index, item) in value.EnumerateArray().Index())
                            {
                                Hold(item, rule.Value, $"{at}[{index}]", faults);
                            }
                        }

                        break;

                    case "$ref":
                        Hold(value, Referred(rule.Value.GetString()!), at, faults);
                        break;

                    case "allOf":
                        foreach (var part in rule.Value.EnumerateArray())
                        {
                            Hold(value, part, at, faults);
                        }

                        break;

                    case "oneOf":
                        var tried = rule.Value.EnumerateArray().Select(option =>
                        {
                            var found = new List<string>();

                            Hold(value, option, at, found);
                            return found;
                        }).ToList();

                        if (tried.Count(static found => found.Count is 0) is not 1)
                        {
                            faults.Add($"{at} is not exactly one of {tried.Count} forms: {string.Join(" / ", tried.Select(static found => string.Join(", ", found)))}");
                        }

                        break;

                    default:
                        if (!Annotations.Contains(rule.Name))
                        {
                            throw new NotSupportedException($"RegisterAI's schema uses '{rule.Name}' at {at}, which this reader does not know.");
                        }

                        break;
                }
            }
        }

        private JsonElement Referred(string reference)
        {
            const string Definitions = "#/$defs/";

            return reference.StartsWith(Definitions, StringComparison.Ordinal)
                ? root.GetProperty("$defs").GetProperty(reference[Definitions.Length..])
                : throw new NotSupportedException($"RegisterAI's schema refers to '{reference}', which this reader does not know.");
        }

        private static bool IsOfType(JsonElement value, string type) => type switch
        {
            "null" => value.ValueKind is JsonValueKind.Null,
            "string" => value.ValueKind is JsonValueKind.String,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "integer" => value.ValueKind is JsonValueKind.Number && value.TryGetInt64(out _),
            "number" => value.ValueKind is JsonValueKind.Number,
            "object" => value.ValueKind is JsonValueKind.Object,
            "array" => value.ValueKind is JsonValueKind.Array,
            _ => throw new NotSupportedException($"RegisterAI's schema names the type '{type}', which this reader does not know."),
        };
    }
}
