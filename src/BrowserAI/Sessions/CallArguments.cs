// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>Reads the arguments of a call of BrowserAI's own tools.</summary>
/// <remarks>
/// Every method that cannot use what it finds throws a <see cref="SessionToolException"/> with the
/// refusal, so that a tool reads its arguments first and changes nothing when one is wrong.
/// </remarks>
internal static class CallArguments
{
    internal static string Required(JsonObject? arguments, string name) =>
        Optional(arguments, name)
        ?? throw new SessionToolException(
            $"'{name}' is required and was not given. BrowserAI has no default for it, because a default is a decision made on the caller's behalf that the caller never notices making.");

    public static string? Optional(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        if (value.GetValueKind() is not JsonValueKind.String)
        {
            throw new SessionToolException($"'{name}' must be a string, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
        }

        var text = value.GetValue<string>();

        return string.IsNullOrWhiteSpace(text)
            ? throw new SessionToolException($"'{name}' was given as an empty string, which names nothing. Give it a value or leave it out.")
            : text;
    }

    /// <summary>The <c>why</c> that a call of BrowserAI's own about a session must carry.</summary>
    /// <remarks>
    /// Its refusal is the one the upstream tools use, and not that of <see cref="Required"/>,
    /// because it has to say what a reason is for.
    /// </remarks>
    public static string Why(JsonObject? arguments, string tool) =>
        Optional(arguments, SessionToolSurface.WhyParameter)
        ?? throw new SessionToolException(SessionErrors.WhyMissing(tool));

    /// <summary>
    /// A whole number that an argument carried, or <c>null</c> when it carried none.
    /// </summary>
    /// <remarks>
    /// A string such as "3" and a fraction are refused, because the schema says <c>integer</c>, and
    /// accepting them would teach a model that the schema does not count.
    /// </remarks>
    public static long? Number(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        if (value.GetValueKind() is not JsonValueKind.Number)
        {
            throw new SessionToolException(
                $"'{name}' must be a whole number, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
        }

        return value.GetValue<JsonElement>().TryGetInt64(out var number)
            ? number
            : throw new SessionToolException(
                $"'{name}' must be a whole number, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
    }

    private static bool? Flag(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new SessionToolException($"'{name}' must be true or false, and it arrived as {ArgumentKind.Of(value)}. Nothing was done."),
        };
    }

    /// <summary>The browser a call named, in the spelling upstream uses.</summary>
    /// <remarks>
    /// The comparison ignores case, and what is returned is the member of the accepted set, because
    /// it is written into the record and into the config.
    /// </remarks>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="name">The parameter to read, which differs between the two callers.</param>
    /// <param name="fallback">What an absent argument means, or <c>null</c> to require one.</param>
    /// <param name="accepted">
    /// What this caller accepts, which the refusal lists. <c>browserai_init</c> passes
    /// <see cref="ProvisionedBrowsers.Families"/>, and a reinstall
    /// <see cref="ProvisionedBrowsers.ReinstallTargets"/>, which also has <c>shared</c>. No session
    /// can be opened against that one.
    /// </param>
    public static string Browser(JsonObject? arguments, string name, string? fallback, IReadOnlyList<string> accepted)
    {
        var asked = (fallback is null ? Required(arguments, name) : Optional(arguments, name)) ?? fallback;

        foreach (var value in accepted)
        {
            if (string.Equals(asked, value, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        throw new SessionToolException(
            $"'{asked}' is not something this build provisions. The {accepted.Count.ToString(CultureInfo.InvariantCulture)} accepted values are: "
            + $"{string.Join(", ", accepted)}. Nothing was changed.");
    }

    /// <summary>
    /// The settings that an <c>init</c> or a <c>resume</c> asks for, every optional one it left out
    /// at its default.
    /// </summary>
    /// <remarks>
    /// A call that leaves out a setting that has to be stated is refused with all of those it left
    /// out, before anything is read or created. Throws a <see cref="SessionToolException"/> for
    /// that, and for a value of the wrong type.
    /// </remarks>
    public static SessionRunSettings Asked(string tool, JsonObject? arguments, Func<HostRegion> hostRegion)
    {
        var missing = RunSettingNames.Stated.Where(name => arguments?[name] is null).ToList();

        if (missing.Count is not 0)
        {
            throw new SessionToolException(SessionErrors.SettingsNotStated(tool, missing));
        }

        return new SessionRunSettings(
            Flag(arguments, RunSettingNames.Headed) ?? false,
            Flag(arguments, RunSettingNames.Transcript) ?? false,
            Flag(arguments, RunSettingNames.Debug) ?? false,
            Run(arguments, hostRegion),
            IdleSetting.From(arguments) ?? throw new SessionToolException(SessionErrors.SettingsNotStated(tool, [IdleSetting.ParameterName])));
    }

    /// <summary>
    /// The settings for one run that an <c>init</c> or a <c>resume</c> gave, read the same way on
    /// both.
    /// </summary>
    /// <remarks>
    /// A setting that is left out gets its default and never what the session had before.
    /// </remarks>
    private static RunOptions Run(JsonObject? arguments, Func<HostRegion> hostRegion)
    {
        // The machine as it is at this call, because this process can outlive a journey to another
        // time zone. See HostRegion.
        var machine = hostRegion();

        return new()
        {
            Viewport = Viewport(arguments),
            Device = Device(arguments),
            Locale = Optional(arguments, "locale") ?? machine.Locale,
            TimeZone = Optional(arguments, "timezone") ?? machine.TimeZone,
            IgnoreHttpsErrors = Flag(arguments, "ignoreHTTPSErrors") ?? false,
            CaptureNetwork = Flag(arguments, "captureNetwork") ?? false,
        };
    }

    /// <summary>
    /// Playwright's name for the device a call named, or <c>null</c> when it named none.
    /// </summary>
    /// <remarks>
    /// Throws a <see cref="SessionToolException"/> for a name Playwright does not have, and for a
    /// call that names a viewport as well.
    /// </remarks>
    private static string? Device(JsonObject? arguments)
    {
        if (Optional(arguments, RunSettingNames.Device) is not { } asked)
        {
            return null;
        }

        if (DeviceCatalogue.Find(asked) is not { } device)
        {
            throw new SessionToolException(SessionErrors.DeviceUnknown(asked, DeviceCatalogue.Near(asked)));
        }

        return arguments?[RunSettingNames.Viewport] is null ? device.Name : throw new SessionToolException(SessionErrors.DeviceAndViewport());
    }

    /// <summary>The viewport a call named, or the default.</summary>
    /// <remarks>
    /// Refused and not rounded: a caller that got another size than it wrote would take every
    /// screenshot at a size it never chose.
    /// </remarks>
    private static ViewportSize Viewport(JsonObject? arguments)
    {
        if (Optional(arguments, "viewport") is not { } asked)
        {
            return BrowserConfiguration.DefaultViewport;
        }

        return ViewportSize.TryParse(asked, out var size)
            ? size
            : throw new SessionToolException(
                $"'viewport' = '{asked}' is not a size BrowserAI accepts. Write it as WIDTHxHEIGHT in CSS pixels -- '{BrowserConfiguration.DefaultViewport}' is the default -- with each side between "
                + $"{ViewportSize.Smallest.ToString(CultureInfo.InvariantCulture)} and {ViewportSize.Largest.ToString(CultureInfo.InvariantCulture)}. "
                + "Nothing was created and nothing was changed. It is refused, not rounded to the nearest thing that works, because a size you did not choose is one every later screenshot is silently taken at.");
    }

    /// <summary>
    /// The argument object of <c>browserai_page_tool</c>, checked for being an object and for
    /// nothing else.
    /// </summary>
    /// <remarks>
    /// The page wrote the schema for what is inside, which BrowserAI has never seen, and upstream
    /// hands the object to the page's handler unchecked too. It is a copy, because the SDK may
    /// still read the caller's own after this call.
    /// </remarks>
    public static JsonNode ArgumentObject(JsonObject? arguments)
    {
        if (arguments?[SessionToolSurface.ArgumentsParameter] is not { } value
            || value.GetValueKind() is JsonValueKind.Null)
        {
            throw new SessionToolException(
                $"'{SessionToolSurface.ArgumentsParameter}' is required and was not given. Pass an empty object for a page tool that takes nothing: BrowserAI will not invent one, because what reaches the page is exactly what you wrote here.");
        }

        return value.GetValueKind() is JsonValueKind.Object
            ? value.DeepClone()
            : throw new SessionToolException(
                $"'{SessionToolSurface.ArgumentsParameter}' must be an object, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
    }

    /// <summary>
    /// Resolves a path that a caller named to a session path, or refuses it with a
    /// <see cref="SessionToolException"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="CanonicalPath.Of"/> returns a verdict and does not throw, because the index also
    /// reads its entries through it, and there a refusal is only a problem of one entry. Every tool
    /// goes through here, so that a path on a share is refused before anything touches it, which
    /// could take twenty seconds.
    /// </remarks>
    /// <param name="directory">The path the caller named.</param>
    /// <param name="argument">Which argument it arrived in.</param>
    public static SessionPath Resolve(string directory, string argument) => Resolve(directory, argument, out _);

    /// <inheritdoc cref="Resolve(string, string)"/>
    /// <param name="directory">The path the caller named.</param>
    /// <param name="argument">Which argument it arrived in.</param>
    /// <param name="verdict">
    /// What was made of it, so that <c>init</c> and <c>resume</c> can say in their answer that the
    /// spelling moved.
    /// </param>
    public static SessionPath Resolve(string directory, string argument, out PathVerdict verdict)
    {
        verdict = CanonicalPath.Of(directory, PathOrigin.Named, argument);

        if (verdict.Refusal is { } refusal)
        {
            throw new SessionToolException(refusal);
        }

        try
        {
            return SessionPath.For(verdict.Canonical!);
        }
        catch (ArgumentException failure)
        {
            throw new SessionToolException(SessionErrors.DirectoryUnusable(argument, directory, failure.Message));
        }
    }

    /// <summary>
    /// The line an answer carries when the folder a caller named is not what the filesystem calls
    /// it, or when that could not be found out.
    /// </summary>
    /// <remarks>
    /// A note and no refusal, because the caller often did not choose the other spelling: a
    /// <c>subst</c> drive, a redirected profile or a junction.
    /// </remarks>
    /// <param name="named">What the caller wrote.</param>
    /// <param name="location">What it resolved to.</param>
    /// <param name="verdict">The verdict, for a spelling that could not be confirmed.</param>
    /// <returns>The note, or <c>null</c> when there is nothing to say.</returns>
    public static string? SpellingNote(string named, SessionPath location, PathVerdict verdict)
    {
        if (verdict.Unestablished is { } unestablished)
        {
            return $"BrowserAI could not confirm this directory's spelling: {unestablished}.";
        }

        // Without regard to case, because a difference in case is no second spelling: Git Bash
        // writes the drive letter in lower case, and every session opened from it would get this
        // note.
        return string.Equals(named.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), location.FullPath, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"The directory you named is a second spelling: the session is at '{location.FullPath}', which is what the filesystem calls it. That is the path BrowserAI records and the one to pass back.";
    }

    /// <summary>
    /// The subtree that <c>browserai_list</c> was pointed at, as a path to show and as a prefix to
    /// compare with.
    /// </summary>
    /// <remarks>
    /// Through <see cref="CanonicalPath"/>, as at every other tool, so that a junction or a
    /// <c>subst</c> drive finds the sessions under the real path. Without it the answer would be
    /// that there are none. A volume root is allowed here, and only <see cref="SessionPath.For"/>
    /// refuses one, because it may not be a session.
    /// </remarks>
    public static (string Root, string Prefix) Subtree(string directory)
    {
        var verdict = CanonicalPath.Of(directory, PathOrigin.Named, "directory");

        if (verdict.Refusal is { } refusal)
        {
            throw new SessionToolException(refusal);
        }

        return (verdict.Canonical!, CanonicalPath.PrefixOf(verdict.Canonical!));
    }
}
