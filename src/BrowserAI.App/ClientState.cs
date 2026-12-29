// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.App;

/// <summary>
/// The state of one AI app, as the page shows it and <c>--report</c> writes it. Each app has its
/// own state and its own actions.
/// </summary>
internal sealed record ClientState
{
    public required AiApp Client { get; init; }

    /// <summary>The app's executable, or <see langword="null"/> when none was found.</summary>
    public required string? ClientPath { get; init; }

    public required RegistrationView UserScope { get; init; }

    /// <summary>
    /// Whether this install could compose a server command. It is the same for every app, and it is
    /// here so that <see cref="MayRegister"/> is a complete answer.
    /// </summary>
    public required bool ServerComposed { get; init; }

    /// <summary>What RegisterAI advises about the entry, in its own words, also with a code this build does not know.</summary>
    public IReadOnlyList<ToolAdvice> Advice { get; init; } = [];

    /// <summary>What RegisterAI could not read or found wrong about this app, in its own words, or <see langword="null"/>.</summary>
    public string? Error { get; init; }

    public bool ClientFound => ClientPath is { Length: > 0 };

    /// <summary>The one sentence about this app that a person reads first.</summary>
    public string StatusSentence()
    {
        if (!ClientFound)
        {
            return $"{Client.DisplayName} was not found on this PC, so BrowserAI has not been registered with it.";
        }

        if (UserScope.Unreadable is { } unreadable)
        {
            return unreadable;
        }

        return UserScope.Ownership switch
        {
            RegistrationOwnership.OursAndPresent when UserScope.Enabled is false =>
                $"Registered for all your {Client.DisplayName} projects, and switched off in {Client.DisplayName}, which does not start it.",
            RegistrationOwnership.OursAndPresent =>
                $"Registered for all your {Client.DisplayName} projects.",
            RegistrationOwnership.OursAndStale => StaleSentence(),
            RegistrationOwnership.Foreign =>
                $"Another BrowserAI is registered with {Client.DisplayName} at '{UserScope.Command}'. Nothing here will change it.",
            _ => $"Not registered for your {Client.DisplayName} projects.",
        };
    }

    /// <summary>
    /// The sentence for a stale entry. An entry is stale when its file is gone, and also when the
    /// file is there but is not this install's server, so the two get different words: a person can
    /// check whether the file exists.
    /// </summary>
    private string StaleSentence()
    {
        var named = UserScope.Command ?? "<none>";

        const string WayOut = "The next start of BrowserAI tries to put that right. BrowserAI's page does it at once, under Your AI apps, while the app is switched on there.";

        return File.Exists(UserScope.ResolvesTo ?? named)
            ? $"Registered with {Client.DisplayName} to the wrong binary: the entry names '{named}', which is not this install's BrowserAI. {WayOut}"
            : $"Registered with {Client.DisplayName}, but the entry names '{named}', which is not there any more. {WayOut}";
    }

    /// <summary>
    /// Whether registering is offered. It is also offered over an entry that is already correct, so
    /// that a person can put BrowserAI's version back after editing it. An entry of another install,
    /// or one that could not be read, is not ours to write over.
    /// </summary>
    public bool MayRegister =>
        ClientFound
        && ServerComposed
        && UserScope.Unreadable is null
        && UserScope.Ownership is not RegistrationOwnership.Foreign;

    /// <summary>
    /// Whether unregistering is offered: only for an entry of ours, because removing another one
    /// would uninstall somebody else's BrowserAI, and never when the configuration could not be read.
    /// </summary>
    public bool MayUnregister =>
        ClientFound
        && UserScope.Unreadable is null
        && UserScope.Ownership is RegistrationOwnership.OursAndPresent;

    public static ClientState From(ClientReading reading, bool serverComposed)
    {
        ArgumentNullException.ThrowIfNull(reading);

        return new ClientState
        {
            Client = reading.Client,
            ClientPath = reading.ClientPath,
            ServerComposed = serverComposed,
            UserScope = reading.UserScope,
            Advice = reading.Advice,
            Error = reading.Error,
        };
    }
}
