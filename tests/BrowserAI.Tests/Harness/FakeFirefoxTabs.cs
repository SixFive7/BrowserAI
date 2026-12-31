// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Upstream's <c>browser_tabs</c> as the child of a resumed Firefox session answers it: the browser
/// starts on a blank page, and the tabs that Firefox restores are listed once they are up.
/// </summary>
/// <remarks>
/// <para>
/// The rules are upstream's, from <c>coreBundle.js</c> of <c>playwright-core</c>
/// 1.64.0-alpha-1790635538000. Every answer is the tab list as the action left it. A list adds
/// nothing, a select makes a tab current, and closing the current tab makes the tab that is now at
/// its index current, or the last one.
/// </para>
/// <para>
/// Upstream reads its tabs twice for one answer (checked at 1.67.0-alpha-2026-12-17): the tool
/// writes its list under <c>### Result</c>, and building the answer reads every tab again and adds
/// a second list under <c>### Open tabs</c> when one changed in between. A page is a tab from the
/// moment it exists, before it has an address.
/// </para>
/// </remarks>
internal sealed class FakeFirefoxTabs
{
    private readonly Lock _gate = new();
    private readonly List<(string Title, string Url)> _tabs = [(string.Empty, "about:blank")];
    private readonly List<(string Title, string Url)> _reopened;
    private readonly int _listsBeforeTheRestore;
    private readonly int _listsWithoutAnAddress;
    private readonly List<string> _actions = [];
    private int _current;
    private int _lists;
    private bool _restored;

    /// <summary>Makes the double.</summary>
    /// <param name="reopened">The tabs Firefox restores, in the order they come up.</param>
    /// <param name="listsBeforeTheRestore">
    /// How many lists hold the blank page alone before the restored tabs are up.
    /// </param>
    /// <param name="errorPages">
    /// The addresses whose tab shows Firefox's network error page, which only the tab's document
    /// URI tells.
    /// </param>
    /// <param name="listsWithoutAnAddress">
    /// How many lists hold the last restored tab without a title or an address. The first of them
    /// holds two lists: the one from before the tabs and the one with them.
    /// </param>
    /// <param name="blankPageFirst">
    /// Whether the restored tabs are listed after the blank page, as a real Firefox lists them, or
    /// before it.
    /// </param>
    /// <param name="listsBeforeTheLastTab">
    /// How many lists hold the other restored tabs before the last one comes up too.
    /// </param>
    /// <param name="blankPageGoesAtTheSelect">
    /// Whether a person closes the blank page in the browser's window just before the first select arrives.
    /// </param>
    public FakeFirefoxTabs(IReadOnlyList<(string Title, string Url)> reopened, int listsBeforeTheRestore = 1, IReadOnlyCollection<string>? errorPages = null, int listsWithoutAnAddress = 0, bool blankPageFirst = true, int listsBeforeTheLastTab = 0, bool blankPageGoesAtTheSelect = false)
    {
        ArgumentNullException.ThrowIfNull(reopened);

        _reopened = [.. reopened];
        _listsBeforeTheRestore = listsBeforeTheRestore;
        _listsWithoutAnAddress = listsWithoutAnAddress;
        _errorPages = [.. errorPages ?? []];
        _blankPageFirst = blankPageFirst;
        _listsBeforeTheLastTab = listsBeforeTheLastTab;
        _blankPageGoesAtTheSelect = blankPageGoesAtTheSelect;
    }

    private bool _blankPageGoesAtTheSelect;

    private readonly int _listsBeforeTheLastTab;

    private bool _lastIsUp;

    private readonly bool _blankPageFirst;

    private readonly HashSet<string> _errorPages;

    /// <summary>How many times the snippet that reads every tab's document URI was run.</summary>
    public int DocumentReads => Volatile.Read(ref _documentReads);

    private int _documentReads;

    /// <summary>
    /// The behaviour for <c>browser_run_code_unsafe</c>: the document URI of every tab, in the
    /// tabs' order, as upstream returns a snippet's value.
    /// </summary>
    public FakeToolBehaviour DocumentRead() => new() { RawResultFor = _ => ReadDocuments() };

    private string ReadDocuments()
    {
        lock (_gate)
        {
            _ = Interlocked.Increment(ref _documentReads);

            var pages = new JsonArray();

            foreach (var (_, url) in _tabs)
            {
                pages.Add(new JsonObject
                {
                    ["url"] = url,
                    ["documentURI"] = _errorPages.Contains(url) ? $"about:neterror?e=connectionFailure&u={Uri.EscapeDataString(url)}" : url,
                });
            }

            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"### Result\n{pages.ToJsonString()}" }),
            }.ToJsonString();
        }
    }

    /// <summary>
    /// Every action the tool was asked for, in order, with its index when it had one.
    /// </summary>
    public IReadOnlyList<string> Actions
    {
        get
        {
            lock (_gate)
            {
                return [.. _actions];
            }
        }
    }

    public (IReadOnlyList<(string Title, string Url)> Tabs, int Current) Now
    {
        get
        {
            lock (_gate)
            {
                return ([.. _tabs], _current);
            }
        }
    }

    /// <summary>
    /// The behaviour for <c>browser_tabs</c>. Every call waits until <paramref name="holdUntil"/>
    /// completes, if one is given.
    /// </summary>
    public FakeToolBehaviour Behaviour(Task? holdUntil = null) => new()
    {
        RawResultFor = Answer,
        HoldUntil = holdUntil,
    };

    /// <summary>
    /// The behaviour for <c>browser_tabs</c> of a browser that needs <paramref name="start"/> on <paramref name="clock"/> to
    /// start, counted from the first call.
    /// </summary>
    /// <remarks>
    /// It waits in steps, because a test moves the clock each time that something begins to wait on it.
    /// </remarks>
    public FakeToolBehaviour SlowToStart(TimeSpan start, TimeProvider clock)
    {
        var started = new Lazy<Task>(async () =>
        {
            var began = clock.GetTimestamp();

            while (clock.GetElapsedTime(began) < start)
            {
                await Task.Delay(SessionTimes.TabRestorePoll, clock);
            }
        });

        return new() { RawResultFor = Answer, HoldFor = () => started.Value };
    }

    public string Answer(JsonNode? arguments)
    {
        lock (_gate)
        {
            var action = arguments?["action"] is JsonValue named ? named.GetValue<string>() : "<none>";
            int? index = arguments?["index"] is JsonValue given ? given.GetValue<int>() : null;

            var before = List();

            _actions.Add(index is { } at ? $"{action} {at.ToString(CultureInfo.InvariantCulture)}" : action);

            if (action is "select" && _blankPageGoesAtTheSelect)
            {
                _blankPageGoesAtTheSelect = false;
                _tabs.RemoveAt(0);
                _current = 0;
            }

            switch (action)
            {
                case "list":
                    _lists++;

                    if (!_restored && _lists > _listsBeforeTheRestore)
                    {
                        var up = _listsBeforeTheLastTab > 0 ? _reopened[..^1] : _reopened;

                        if (_blankPageFirst)
                        {
                            _tabs.AddRange(up);
                        }
                        else
                        {
                            // Before the blank page, which stays the current tab.
                            _tabs.InsertRange(0, up);
                            _current += up.Count;
                        }

                        _restored = true;
                    }
                    else if (_restored && _listsBeforeTheLastTab > 0 && !_lastIsUp && _lists > _listsBeforeTheRestore + _listsBeforeTheLastTab)
                    {
                        if (_blankPageFirst)
                        {
                            _tabs.Add(_reopened[^1]);
                        }
                        else
                        {
                            _tabs.Insert(_reopened.Count - 1, _reopened[^1]);
                            _current += _current >= _reopened.Count - 1 ? 1 : 0;
                        }

                        _lastIsUp = true;
                    }

                    break;

                case "select" when index is { } selected && selected < _tabs.Count:
                    _current = selected;
                    break;

                case "close":
                    var closed = index ?? _current;
                    _tabs.RemoveAt(closed);

                    if (_current == closed)
                    {
                        _current = Math.Min(closed, _tabs.Count - 1);
                    }
                    else if (_current > closed)
                    {
                        _current--;
                    }

                    break;

                default:
                    return Error($"Tab {index?.ToString(CultureInfo.InvariantCulture) ?? "<none>"} not found");
            }

            var text = _listsWithoutAnAddress > 0 && action is "list" && _lists == _listsBeforeTheRestore + 1
                ? $"### Result{before}\n### Open tabs{List()}\n### Page\n- Page URL: about:blank"
                : $"### Result{List()}";

            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            }.ToJsonString();
        }
    }

    private string List()
    {
        var text = new StringBuilder();
        var unnamed = _restored && _lists <= _listsBeforeTheRestore + _listsWithoutAnAddress;

        for (var tab = 0; tab < _tabs.Count; tab++)
        {
            var bare = unnamed && _tabs[tab] == _reopened[^1];

            _ = text.Append("\n- ")
                .Append(tab.ToString(CultureInfo.InvariantCulture))
                .Append(':')
                .Append(tab == _current ? " (current)" : string.Empty)
                .Append(" [")
                .Append(bare ? string.Empty : _tabs[tab].Title)
                .Append(']')
                .Append('(')
                .Append(bare ? string.Empty : _tabs[tab].Url)
                .Append(')');
        }

        return text.ToString();
    }

    /// <summary>An error of an upstream tool: a result with <c>isError</c>.</summary>
    public static string Error(string message) =>
        new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"### Error\n{message}" }),
            ["isError"] = true,
        }.ToJsonString();
}
