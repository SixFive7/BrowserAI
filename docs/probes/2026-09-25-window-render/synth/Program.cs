// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// Scratch host for the Q303 rendering pass. Not part of the repository.
// Renders ConfigurationDialog.Page for a state this machine cannot produce
// (a client that is not installed), through the app's own TaskDialogHost.
// Every sentence, link and flag comes from the app's assembly; this file only
// builds the AppState and opens the host.

using System.Linq.Expressions;
using System.Reflection;

namespace Synth;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var scenario = args[0];
        var lib = args[1];
        var installRoot = args[2];
        var dataRoot = args[3];
        var claudeDir = args[4];

        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var candidate = Path.Combine(lib, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
        };

        var app = Assembly.LoadFrom(Path.Combine(lib, "BrowserAI.dll"));
        var core = Assembly.LoadFrom(Path.Combine(lib, "BrowserAI.Core.dll"));

        Type T(Assembly a, string name) => a.GetType(name, throwOnError: true)!;

        var tClient = T(core, "BrowserAI.Registration.RegistrationClient");
        var tView = T(core, "BrowserAI.Registration.RegistrationView");
        var tScope = T(core, "BrowserAI.Registration.RegistrationScope");
        var tOwnership = T(core, "BrowserAI.Registration.RegistrationOwnership");
        var tCodexView = T(core, "BrowserAI.Registration.CodexRegistryView");
        var tClientState = T(app, "BrowserAI.App.ClientState");
        var tAppState = T(app, "BrowserAI.App.AppState");
        var tOccasion = T(app, "BrowserAI.App.Occasion");
        var tDialog = T(app, "BrowserAI.App.ConfigurationDialog");
        var tPage = T(app, "BrowserAI.App.Ui.TaskDialogPage");
        var tHost = T(app, "BrowserAI.App.Ui.TaskDialogHost");
        var tOutcome = T(app, "BrowserAI.App.Ui.ClickOutcome");

        var claude = tClient.GetProperty("ClaudeCode")!.GetValue(null)!;
        var codex = tClient.GetProperty("Codex")!.GetValue(null)!;
        var server = Path.Combine(installRoot, "current", "BrowserAI.Server.exe");

        object View(string scope, string file, string? command, string ownership, string? unreadable) =>
            Activator.CreateInstance(tView, Enum.Parse(tScope, scope), file, command, Enum.Parse(tOwnership, ownership), unreadable)!;

        object CodexWithoutAClient() =>
            tCodexView.GetMethod("WithoutAClient", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, [Enum.Parse(tScope, "User"), null])!;

        object State(object who, string? clientPath, object userScope)
        {
            var state = Activator.CreateInstance(tClientState)!;
            tClientState.GetProperty("Client")!.SetValue(state, who);
            tClientState.GetProperty("ClientPath")!.SetValue(state, clientPath);
            tClientState.GetProperty("UserScope")!.SetValue(state, userScope);
            tClientState.GetProperty("ProjectScope")!.SetValue(state, null);
            tClientState.GetProperty("ProjectDirectory")!.SetValue(state, null);
            tClientState.GetProperty("ServerComposed")!.SetValue(state, true);
            return state;
        }

        var claudeFile = Path.Combine(claudeDir, ".claude.json");
        var claudeExe = @"%USERPROFILE%\.local\bin\claude.exe";
        string? note = null;

        object claudeState;
        object codexState;

        switch (scenario)
        {
            case "codex-not-found":
                claudeState = State(claude, claudeExe, View("User", claudeFile, server, "OursAndPresent", null));
                codexState = State(codex, null, CodexWithoutAClient());
                break;

            case "no-client-found":
                claudeState = State(claude, null, View("User", claudeFile, null, "Absent", null));
                codexState = State(codex, null, CodexWithoutAClient());
                break;

            case "click-failed":
                claudeState = State(claude, claudeExe, View("User", claudeFile, server, "OursAndPresent", null));
                codexState = State(codex, @"%USERPROFILE%\.codex\plugins\.plugin-appserver\codex.exe", View("User", "CODEX_HOME's own config.toml", server, "OursAndPresent", null));

                // The note ConfigurationSession.OnFailure writes, around an example exception message.
                note = "Something went wrong and BrowserAI has changed nothing: Access to the path '" + Path.Combine(dataRoot, "logs") + "' is denied.";
                break;

            case "overflow":
                claudeState = State(claude, claudeExe, View("User", claudeFile, server, "OursAndPresent", null));
                codexState = State(codex, @"%USERPROFILE%\.codex\plugins\.plugin-appserver\codex.exe", View("User", "CODEX_HOME's own config.toml", server, "OursAndPresent", null));
                break;

            default:
                throw new ArgumentException($"unknown scenario {scenario}");
        }

        var clients = Array.CreateInstance(tClientState, 2);
        clients.SetValue(claudeState, 0);
        clients.SetValue(codexState, 1);

        var appState = Activator.CreateInstance(tAppState)!;
        tAppState.GetProperty("Version")!.SetValue(appState, "1.1.1-alpha.0.127");
        tAppState.GetProperty("InstallRoot")!.SetValue(appState, installRoot);
        tAppState.GetProperty("DataRoot")!.SetValue(appState, dataRoot);
        tAppState.GetProperty("ServerCommand")!.SetValue(appState, server);
        tAppState.GetProperty("ServerRefusal")!.SetValue(appState, null);
        tAppState.GetProperty("Clients")!.SetValue(appState, clients);

        var page = tDialog.GetMethod("Page", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [appState, Enum.Parse(tOccasion, "Ordinary"), note, null])!;

        if (scenario == "overflow")
        {
            // Not the product's page: the product's host, handed a page with many
            // command links, to see what a task dialog does when it is taller than
            // the monitor's work area. A probe for the sessions page, nothing more.
            var tCommand = T(app, "BrowserAI.App.Ui.TaskDialogCommand");
            var count = int.Parse(args.Length > 5 ? args[5] : "40", System.Globalization.CultureInfo.InvariantCulture);
            var commands = Array.CreateInstance(tCommand, count);
            for (var i = 0; i < count; i++)
            {
                commands.SetValue(Activator.CreateInstance(tCommand, 1000 + i, $"Overflow probe link {i + 1}\nThe second line of link {i + 1}, as long as an ordinary explanatory line."), i);
            }

            var probe = Activator.CreateInstance(tPage)!;
            tPage.GetProperty("Title")!.SetValue(probe, tPage.GetProperty("Title")!.GetValue(page));
            tPage.GetProperty("Instruction")!.SetValue(probe, tPage.GetProperty("Instruction")!.GetValue(page));
            tPage.GetProperty("Content")!.SetValue(probe, "Overflow probe: the configuration window's own host with " + count + " command links.");
            tPage.GetProperty("Footer")!.SetValue(probe, tPage.GetProperty("Footer")!.GetValue(page));
            tPage.GetProperty("Commands")!.SetValue(probe, commands);
            page = probe;
        }

        var stay = Enum.ToObject(tOutcome, 0);
        var pageFactory = Expression.Lambda(typeof(Func<>).MakeGenericType(tPage), Expression.Constant(page, tPage)).Compile();
        var onCommand = Expression.Lambda(typeof(Func<,>).MakeGenericType(typeof(int), tOutcome), Expression.Constant(stay, tOutcome), Expression.Parameter(typeof(int))).Compile();
        var onLink = Expression.Lambda(typeof(Action<string>), Expression.Empty(), Expression.Parameter(typeof(string))).Compile();
        var onTick = Expression.Lambda(typeof(Func<>).MakeGenericType(tOutcome), Expression.Constant(stay, tOutcome)).Compile();
        var onFailure = Expression.Lambda(typeof(Action<Exception>), Expression.Empty(), Expression.Parameter(typeof(Exception))).Compile();

        var host = Activator.CreateInstance(tHost, pageFactory, onCommand, onLink, onTick, onFailure)!;

        try
        {
            return (int)tHost.GetMethod("Show")!.Invoke(host, null)!;
        }
        finally
        {
            ((IDisposable)host).Dispose();
        }
    }
}
