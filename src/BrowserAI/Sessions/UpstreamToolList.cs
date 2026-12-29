// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;

namespace BrowserAI.Sessions;

/// <summary>Playwright's half of the tool list, compiled into this binary: <c>tools/list</c> is answered from it, and each session's browser server is checked against it.</summary>
/// <remarks>
/// <para>
/// The source is <c>upstream-snapshots/tools-list.json</c>, which <c>build/upstream-snapshots.mjs</c> writes
/// from the bundled Playwright. The two are shipped together, so the list and the Playwright it describes
/// are one version.
/// </para>
/// <para>
/// The file is the server's own answer with an indent of two; without the indent it is the server's own
/// bytes (checked with <c>@playwright/mcp</c> 0.0.83, see <c>internals/kb/playwright/tools-and-artifacts.md</c>).
/// So the check compares bytes. Any difference is a broken install, and the session does not open.
/// </para>
/// </remarks>
internal sealed class UpstreamToolList
{
    /// <summary>The name the build gives the embedded snapshot.</summary>
    public const string ResourceName = "BrowserAI.upstream-snapshots.tools-list.json";

    private const string ToolsMember = "tools";
    private const string NameMember = "name";

    private static readonly byte[] Opening = "{\"tools\":"u8.ToArray();

    private readonly byte[] _result;
    private readonly byte[][] _tools;
    private readonly string?[] _names;

    private UpstreamToolList(string origin, byte[] result, byte[][] tools, string?[] names)
    {
        Origin = origin;
        _result = result;
        _tools = tools;
        _names = names;
    }

    /// <summary>The list this binary was built with.</summary>
    /// <exception cref="InvalidOperationException">The build embedded no snapshot, or one this code cannot read.</exception>
    public static UpstreamToolList Compiled { get; } = FromResource();

    /// <summary>Where this list was read from, for a failure that names it.</summary>
    public string Origin { get; }

    /// <summary>How many tools it holds.</summary>
    public int Count => _tools.Length;

    /// <summary>The bytes a correctly installed browser server writes as its <c>tools/list</c> result.</summary>
    public ReadOnlySpan<byte> ResultBytes => _result;

    /// <summary>Reads a list from a snapshot file or a <c>tools/list</c> result: the root's <c>tools</c> array, without the whitespace outside its strings. Other members are ignored.</summary>
    /// <exception cref="InvalidOperationException">There is no <c>tools</c> array at the root.</exception>
    public static UpstreamToolList Parse(ReadOnlySpan<byte> json, string origin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);

        var (start, end) = ToolsValue(json)
            ?? throw new InvalidOperationException($"'{origin}' carries no 'tools' array at its root, so BrowserAI has no tool list to answer with.");

        var compact = Compact(json[start..end]);
        var tools = Elements(compact);

        var result = new byte[Opening.Length + compact.Length + 1];
        Opening.CopyTo(result, 0);
        compact.CopyTo(result, Opening.Length);
        result[^1] = (byte)'}';

        return new UpstreamToolList(origin, result, [.. tools.Select(range => compact[range.Start..range.End])], [.. tools.Select(range => NameIn(compact.AsSpan(range.Start, range.End - range.Start)))]);
    }

    /// <summary>A fresh copy of the result, for the rewrite to change.</summary>
    public JsonObject Result() => JsonNode.Parse(_result)!.AsObject();

    /// <summary>Where a browser server's own <c>tools/list</c> result differs from this list, naming a tool, or <see langword="null"/> when the bytes are the same.</summary>
    public string? FirstDifference(ReadOnlySpan<byte> childResult)
    {
        if (childResult.SequenceEqual(_result))
        {
            return null;
        }

        if (ToolsValue(childResult) is not { } array)
        {
            return "its answer, which holds no list of tools";
        }

        var theirs = childResult[array.Start..array.End];
        var ranges = Elements(theirs);

        for (var index = 0; index < Math.Max(_tools.Length, ranges.Count); index++)
        {
            if (index >= ranges.Count)
            {
                return $"'{_names[index]}', which this BrowserAI lists and the browser server does not";
            }

            var their = theirs[ranges[index].Start..ranges[index].End];
            var name = NameIn(their);

            if (index >= _tools.Length)
            {
                return $"'{name}', which the browser server lists and this BrowserAI does not";
            }

            if (their.SequenceEqual(_tools[index]))
            {
                continue;
            }

            return string.Equals(name, _names[index], StringComparison.Ordinal)
                ? $"'{name}', whose definition differs"
                : $"'{_names[index]}', where the browser server lists '{name}'";
        }

        return "in the answer outside the tools, which are the same";
    }

    /// <summary>Asks a session's browser server for its tools, and refuses the session when the answer is not this list byte for byte.</summary>
    /// <remarks>Call it right after the handshake. No page exists then, so no tools of a page can be in the answer.</remarks>
    /// <exception cref="InstallIsBrokenException">The server lists different tools.</exception>
    /// <exception cref="InvalidOperationException">The server did not answer with a result.</exception>
    public async Task CheckSessionChildAsync(ChildConnection child, string session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(session);

        var answer = await child.AskAsync("tools/list", new JsonObject(), cancellationToken).ConfigureAwait(false);

        if (answer.Response is null || answer.Payload is not { IsError: false } payload)
        {
            var why = answer.ProtocolFailure?.Message ?? answer.TransportFailure?.Message ?? "it wrote no result BrowserAI could read.";

            throw new InvalidOperationException($"The browser server did not answer tools/list after its handshake: {why}");
        }

        if (FirstDifference(payload.Json) is { } difference)
        {
            throw new InstallIsBrokenException(SessionErrors.InstallIsBroken(session, difference)) { Difference = difference };
        }
    }

    private static UpstreamToolList FromResource()
    {
        // Copied out of the image's memory and not read through a stream; EmbeddedResource says why.
        var bytes = Hosting.EmbeddedResource.BytesOf(typeof(UpstreamToolList).Assembly, ResourceName)
            ?? throw new InvalidOperationException($"This BrowserAI was built without its tool list: the resource '{ResourceName}' is not in the binary.");

        return Parse(bytes, ResourceName);
    }

    /// <summary>Where the root's <c>tools</c> array starts and ends, or <see langword="null"/>.</summary>
    private static (int Start, int End)? ToolsValue(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);

            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                var isTools = reader.ValueTextEquals(ToolsMember);

                _ = reader.Read();

                if (isTools && reader.TokenType is JsonTokenType.StartArray)
                {
                    var start = (int)reader.TokenStartIndex;
                    reader.Skip();

                    return (start, (int)reader.BytesConsumed);
                }

                reader.Skip();
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Each element's range within an array's bytes.</summary>
    private static List<(int Start, int End)> Elements(ReadOnlySpan<byte> array)
    {
        var ranges = new List<(int Start, int End)>();
        var reader = new Utf8JsonReader(array);

        _ = reader.Read();

        while (reader.Read() && reader.TokenType is not JsonTokenType.EndArray)
        {
            var start = (int)reader.TokenStartIndex;
            reader.Skip();
            ranges.Add((start, (int)reader.BytesConsumed));
        }

        return ranges;
    }

    /// <summary>A tool's <c>name</c>, read from its bytes, or <see langword="null"/>.</summary>
    private static string? NameIn(ReadOnlySpan<byte> tool)
    {
        try
        {
            var reader = new Utf8JsonReader(tool);

            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                var isName = reader.ValueTextEquals(NameMember);

                _ = reader.Read();

                if (isName && reader.TokenType is JsonTokenType.String)
                {
                    return reader.GetString();
                }

                reader.Skip();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>The bytes without the whitespace outside strings. Inside a string every byte stays, escapes included.</summary>
    private static byte[] Compact(ReadOnlySpan<byte> json)
    {
        var output = new List<byte>(json.Length);
        var inString = false;
        var escaped = false;

        foreach (var value in json)
        {
            if (inString)
            {
                output.Add(value);

                if (escaped)
                {
                    escaped = false;
                }
                else if (value is (byte)'\\')
                {
                    escaped = true;
                }
                else if (value is (byte)'"')
                {
                    inString = false;
                }
            }
            else if (value is (byte)'"')
            {
                inString = true;
                output.Add(value);
            }
            else if (value is not ((byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r'))
            {
                output.Add(value);
            }
        }

        return [.. output];
    }
}

/// <summary>A session's browser server lists other tools than this binary was built with, so the install is broken. The message is the refusal the caller gets.</summary>
internal sealed class InstallIsBrokenException : Exception
{
    /// <summary>The first difference, as <see cref="UpstreamToolList.FirstDifference"/> words it, or <see langword="null"/> when none was named.</summary>
    public string? Difference { get; init; }

    /// <summary>Creates one carrying the refusal.</summary>
    public InstallIsBrokenException(string message)
        : base(message)
    {
    }

    /// <summary>Creates one with a generic message.</summary>
    public InstallIsBrokenException()
        : base("A session's browser server lists tools that differ from the list this BrowserAI was built with.")
    {
    }

    /// <summary>Creates one carrying the refusal and its cause.</summary>
    public InstallIsBrokenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
