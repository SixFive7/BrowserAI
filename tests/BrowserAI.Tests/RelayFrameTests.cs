// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Relay;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests;

/// <summary>
/// How the relay picks one member out of a client's JSON without decoding the rest. A client may write anything, so
/// each way to ask has its answer for what cannot be read, and none of them throws.
/// </summary>
internal sealed class RelayFrameTests
{
    /// <summary>
    /// What the member <c>a</c> of a value is, asked for as text, as a request id and as bytes. A name that stands
    /// there more than once is where the three differ: the text is the first that is text, and the id and the bytes are
    /// the first of all.
    /// </summary>
    /// <param name="json">The value.</param>
    /// <param name="text">The text, or <see langword="null"/>.</param>
    /// <param name="id">The id as JSON, or <see langword="null"/>.</param>
    /// <param name="bytes">The bytes, which are empty when there is no such member.</param>
    [Test]
    [Arguments("""{"a":"x"}""", "x", "\"x\"", "\"x\"")]
    [Arguments("""{"a":7}""", null, "7", "7")]
    [Arguments("""{ "b" : 1 , "a" : [1, {"a":2}] , "c" : 3 }""", null, null, """[1, {"a":2}]""")]
    [Arguments("""{"a":null}""", null, null, "null")]

    // A name twice.
    [Arguments("""{"a":1,"a":"x","a":"y"}""", "x", "1", "1")]
    [Arguments("""{"a":{"b":1},"a":"x"}""", "x", null, """{"b":1}""")]
    [Arguments("""{"a":"x","a":1}""", "x", "\"x\"", "\"x\"")]

    // Deeper than the top.
    [Arguments("""{"b":{"a":"in"},"a":"out"}""", "out", "\"out\"", "\"out\"")]
    [Arguments("""{"b":{"a":"in"},"c":["a","in"]}""", null, null, "")]

    // A name in escapes, and one that is half of a surrogate pair and so no text.
    [Arguments("""{"\u0061":"x"}""", "x", "\"x\"", "\"x\"")]
    [Arguments("""{"\ud83d":1,"a":"x"}""", "x", "\"x\"", "\"x\"")]

    // Half of a surrogate pair as the value, which no string can hold.
    [Arguments("""{"a":"\ud83d"}""", null, null, """
        "\ud83d"
        """)]
    [Arguments("""{"a":"\ud83d","a":"x"}""", null, null, """
        "\ud83d"
        """)]

    // Numbers that are no id.
    [Arguments("""{"a":9223372036854775807}""", null, "9223372036854775807", "9223372036854775807")]
    [Arguments("""{"a":9223372036854775808}""", null, null, "9223372036854775808")]
    [Arguments("""{"a":1.5}""", null, null, "1.5")]

    // Cut off: what stands whole in front of the cut is still found.
    [Arguments("""{"a":"x" """, "x", "\"x\"", "\"x\"")]
    [Arguments("""{"a":"x""", null, null, "")]
    [Arguments("""{"a":""", null, null, "")]
    [Arguments("""{"a":{"b":1""", null, null, "")]
    [Arguments("""{"b":{"a":1""", null, null, "")]
    [Arguments("""{"b":1,""", null, null, "")]

    // No object.
    [Arguments("", null, null, "")]
    [Arguments("[]", null, null, "")]
    [Arguments("""[{"a":1}]""", null, null, "")]
    [Arguments("""["a","x"]""", null, null, "")]
    [Arguments("\"a\"", null, null, "")]
    [Arguments("a", null, null, "")]
    public async Task OneMemberIsFoundByTheRuleOfTheOneWhoAsks(string json, string? text, string? id, string bytes)
    {
        var value = Encoding.UTF8.GetBytes(json);

        await Assert.That(RelayFrame.StringMember(value, "a"u8)).IsEqualTo(text);
        await Assert.That(Spelled(RelayFrame.IdMember(value, "a"u8))).IsEqualTo(id);
        await Assert.That(Encoding.UTF8.GetString(RelayFrame.ValueOf(value, "a"u8))).IsEqualTo(bytes);
    }

    private static string? Spelled(RequestId? id) => id is not { } held ? null : held.Id is string text ? $"\"{text}\"" : held.ToString();
}
