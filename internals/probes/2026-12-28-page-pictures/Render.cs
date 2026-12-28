// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// Writes BrowserAI's own page to files, through the product's own composers, for a state that is
// made up: three conversations, five sessions and every name, path and number in them.
// render.ps1 compiles it under the name of the test assembly, which the product lets see its
// internal types.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using BrowserAI.App;
using BrowserAI.App.Page;
using BrowserAI.Coordination;
using BrowserAI.Proxy;
using BrowserAI.Registration;
using BrowserAI.Updates;

public static class Render
{
    const string Checkout = @"C:\Work\webshop\sessions\checkout-rounding";
    const string Invoices = @"C:\Work\bookkeeping\sessions\supplier-invoices";
    const string Phone = @"C:\Work\webshop\sessions\booking-on-a-phone";
    const string Trains = @"C:\Work\trip\sessions\train-times";
    const string Login = @"C:\Work\webshop\sessions\login-after-reload";

    static ServerDescription D(int pid, string role, IReadOnlyList<HeldSession> s, string client = null, string v = null, string folder = @"C:\Work", int flight = 0, DateTimeOffset? last = null) =>
        new ServerDescription(pid, 0, client is null ? null : new ClientIdentity(client, null, v), folder, last, flight, s, role);

    static SessionsSnapshot Busy(DateTimeOffset now)
    {
        var c = CensusPageSessions.Compose(now, new (string, ServerDescription)[]
        {
            ("background", D(900, ServerDescription.Roles.Host, new[]
            {
                new HeldSession(Checkout, "reproducing the rounding error in the checkout total", true, DrivenBy: "claude-code", DrivenThrough: 301, IdleCloseAt: now.AddMinutes(9).AddSeconds(42), LastUsedAt: now.AddSeconds(-18)),
                new HeldSession(Phone, "checking the new booking page as a phone", true, DrivenBy: "claude-code", DrivenThrough: 301, IdleCloseAt: now.AddMinutes(6).AddSeconds(5), LastUsedAt: now.AddMinutes(-4)),
                new HeldSession(Invoices, "downloading last month's invoices from three suppliers", true, Headed: true, DrivenBy: "codex-mcp-client", DrivenThrough: 302, IdleCloseAt: now.AddMinutes(57).AddSeconds(12), LastUsedAt: now.AddMinutes(-3)),
                new HeldSession(Trains, "comparing train times for the trip in March", true, DrivenBy: "dsh-mcp-client", DrivenThrough: 303, IdleCloseAt: now.AddMinutes(8).AddSeconds(31), LastUsedAt: now.AddMinutes(-1)),
                new HeldSession(Login, "checking that the sign-in survives a reload", true, Kept: true, IdleCloseAt: now.AddMinutes(4).AddSeconds(20), LastUsedAt: now.AddMinutes(-6)),
            })),
            ("a", D(301, ServerDescription.Roles.Relay, Array.Empty<HeldSession>(), "claude-code", "2.1.326", @"C:\Work\webshop", 1, now.AddSeconds(-1))),
            ("b", D(302, ServerDescription.Roles.Relay, Array.Empty<HeldSession>(), "codex-mcp-client", "0.172.0", @"C:\Work\bookkeeping", 0, now.AddMinutes(-3))),
            ("c", D(303, ServerDescription.Roles.Relay, Array.Empty<HeldSession>(), "dsh-mcp-client", "1.4.0", @"C:\Work\trip", 1, now.AddMinutes(-1))),
        }, Array.Empty<string>());

        return c with { Servers = c.Servers.Select(s => s.Description.ProcessId switch
        {
            301 => s with { Conversation = new ConversationName("Fix the checkout total", true), Window = new ClientWindow("1200-134360600000000000", @"C:\Work\webshop"), Reconnect = RelayReconnect.None },
            302 => s with { Conversation = new ConversationName("Collect last month's invoices", true), Reconnect = RelayReconnect.NewConversation },
            303 => s with { Reconnect = RelayReconnect.NewConversation },
            _ => s,
        }).ToList() };
    }

    static AppState Apps()
    {
        const string Exe = @"C:\Users\sam\AppData\Local\BrowserAI.app\current\BrowserAI.exe";
        ClientState One(string key, string name, string path, string file) => new ClientState
        {
            Client = new AiApp(key, name), ClientPath = path, ServerComposed = true,
            UserScope = new RegistrationView(file, Exe, RegistrationOwnership.OursAndPresent, null, Exe, "approve", null),
        };
        return new AppState
        {
            Version = "2.1.0", InstallRoot = @"C:\Users\sam\AppData\Local\BrowserAI.app", DataRoot = @"C:\Users\sam\AppData\Local\BrowserAI", ServerCommand = Exe, ServerRefusal = null,
            Clients = new[]
            {
                One("claude-code", "Claude Code", @"C:\Users\sam\.local\bin\claude.exe", @"C:\Users\sam\.claude.json"),
                One("codex", "Codex", @"C:\Users\sam\AppData\Roaming\npm\codex.cmd", @"C:\Users\sam\.codex\config.toml"),
                One("deepseek-harness", "DeepSeek Harness", @"C:\Users\sam\.local\bin\dsh.exe", @"C:\Users\sam\.dsh\settings.json"),
            },
        };
    }

    static PageUsage Usage(DateTimeOffset now, SessionsSnapshot s)
    {
        const long M = 1024 * 1024;
        var sessions = new Dictionary<string, SessionUsage>(StringComparer.Ordinal)
        {
            [CensusPageSessions.IdOf(Checkout)] = new SessionUsage(0.021, 318 * M, 74 * M),
            [CensusPageSessions.IdOf(Phone)] = new SessionUsage(0.002, 241 * M, 71 * M),
            [CensusPageSessions.IdOf(Invoices)] = new SessionUsage(0.006, 402 * M, 73 * M),
            [CensusPageSessions.IdOf(Trains)] = new SessionUsage(0.014, 287 * M, 72 * M),
            [CensusPageSessions.IdOf(Login)] = new SessionUsage(0.001, 226 * M, 70 * M),
        };
        var own = new UsageMemory(sessions.Values.Sum(x => x.BrowserBytes), sessions.Values.Sum(x => x.ServerBytes), 41 * M, 3 * 12 * M);
        var h = new List<UsagePoint>();
        for (var i = 23; i >= 0; i--)
        {
            var cpu = 0.03 + 0.018 * Math.Sin(i / 4.0) + 0.012 * Math.Sin(i / 1.7) + (i % 13 == 0 ? 0.03 : 0);
            h.Add(new UsagePoint(now.AddSeconds(-5 * i), Math.Max(0.004, cpu), (long)(own.Total * (0.97 + 0.02 * Math.Sin(i / 9.0)))));
        }
        return new PageUsage { At = now, Cpu = 0.044, Own = own, Shared = 210 * M, Sessions = sessions, Relays = new Dictionary<int, RelayUsage> { [301] = new(0.001, 12 * M), [302] = new(0, 12 * M), [303] = new(0, 12 * M) }, History = h };
    }

    public static string Go(string outDir)
    {
        const long MiB = 1024 * 1024;
        var now = DateTimeOffset.Now;
        var facts = new PageFacts
        {
            Version = "2.1.0", InstallRoot = @"C:\Users\sam\AppData\Local\BrowserAI.app", DataRoot = @"C:\Users\sam\AppData\Local\BrowserAI", LogDirectory = @"C:\Users\sam\AppData\Local\BrowserAI\logs",
            ServerCommand = @"C:\Users\sam\AppData\Local\BrowserAI.app\current\BrowserAI.exe", ServerRefusal = null,
            StartedAt = now.AddHours(-3).AddMinutes(-12), StartedHow = BackgroundStart.SignIn, RelayHold = TimeSpan.FromMinutes(10),
        };
        SessionFolder F(string p, long m) => new SessionFolder(CensusPageSessions.IdOf(p), p, m * MiB);
        var sessions = Busy(now);
        var folders = new FolderMeasure(now, new[] { F(@"C:\Work\webshop\sessions\search-slow-network", 377), F(Invoices, 214), F(Trains, 188), F(Checkout, 96), F(Phone, 74), F(Login, 61), F(@"C:\Work\docs\sessions\screenshots", 12) });
        var view = new PageView(facts, sessions, null, new RegistrationSnapshot(now, Apps(), null, new RegistrationSettingsReading(RegistrationSettings.Defaults, null)))
        {
            Tab = 1, Now = now, Folders = folders, OpensTraces = true,
            Updates = new UpdateWatch(UpdateChecks.Checking, UpdateSourceKind.GitHubReleases, null, null, now.AddMinutes(-7)),
            Usage = Usage(now, sessions),
            Holds = UpdateHoldSnapshot.Nothing(now),
        };
        File.WriteAllText(Path.Combine(outDir, "page.css"), PageAssets.Css);
        File.WriteAllText(Path.Combine(outDir, "page.js"), PageAssets.Script);
        foreach (var (kind, name) in new[] { (PageKind.Status, "home"), (PageKind.Sessions, "sessions"), (PageKind.Setup, "setup"), (PageKind.Storage, "storage"), (PageKind.Install, "install") })
            File.WriteAllText(Path.Combine(outDir, name + ".html"), PageContent.Document(view, kind, 1, Occasion.Ordinary, now));
        File.WriteAllText(Path.Combine(outDir, "session.txt"), CensusPageSessions.IdOf(Invoices));
        return "written";
    }
}
