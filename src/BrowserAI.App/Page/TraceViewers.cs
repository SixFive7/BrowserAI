// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Globalization;
using System.Text.Json;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>
/// Playwright's own trace viewer, served to the person's browser over one session's
/// traces at a time, read only, each trace folder on a port and a token of its own.
/// </summary>
/// <remarks>
/// <para>
/// <b>Q317 c, 2026-10-01</b>: the sessions page links to Playwright's trace viewer, "which
/// is read-only and serves only the trace's own folder". The viewer is the payload's own
/// files, <c>playwright-core</c>'s <c>lib\vite\traceViewer</c>, unchanged.
/// </para>
/// <para>
/// <b>Not upstream's <c>show-trace</c></b>, which is a process of its own to end before an
/// update and does not stand behind <see cref="PageGate"/>. The viewer needs two routes of
/// a server, its own files and the trace's (<c>internals/probes/2026-12-25-trace-viewer</c>),
/// and this answers the two behind that gate.
/// </para>
/// <para>
/// <b>A port for each folder, and never the page's.</b> The viewer replays a page an agent
/// recorded, in a frame that may run script on the viewer's own origin. A port is an
/// origin, so what a replayed page can reach is its own trace folder and nothing of the
/// page that posts BrowserAI's actions.
/// </para>
/// <para>
/// <b>The address bar shows no token</b>, as the page's own shows none (74 a): the viewer's
/// first address trades it for a cookie of its port. What stays in the path is a name made
/// for the folder, which opens nothing by itself and is there for the viewer's service
/// worker: a browser keeps one for as long as it likes, under the path it was registered
/// from, and one registered for a whole port would answer whatever listens there next. The
/// cookie is kept to that path as well: a browser sends one set for <c>/</c> to every port
/// of 127.0.0.1, so some hundred folders opened in one run of it would take the requests of
/// BrowserAI's own page past <see cref="PageListener.MaximumHeaderBytes"/>.
/// </para>
/// <para>
/// <b>It ends an hour after its last request</b> (<see cref="SessionTimes.TraceViewerLinger"/>)
/// or with the background: the viewer reads the folder as the person clicks through it and
/// says nothing when its tab closes. The link opens a new one.
/// </para>
/// <para>
/// <b>Each opening has an address of its own</b>: the viewer's service worker keeps what it
/// read of a trace under the address it was given for it, so a trace opened while an agent
/// was still recording it would open as it was then for as long as that worker ran.
/// </para>
/// </remarks>
/// <param name="viewer">The folder of the viewer's own files, in the payload.</param>
/// <param name="clock">The clock the hour runs on.</param>
/// <param name="logger">Where the listeners report.</param>
internal sealed partial class TraceViewers(string viewer, TimeProvider clock, ILogger logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Folder> _open = [with(StringComparer.OrdinalIgnoreCase)];
    private volatile bool _ended;

    /// <summary>Whether the viewer is there to open a trace in: a damaged install, or an upstream that moved it, has none.</summary>
    public bool IsThere => File.Exists(Path.Combine(viewer, "index.html"));

    /// <summary>How many trace folders are served now.</summary>
    public int Count => _open.Count;

    /// <summary>The address that opens one trace in the viewer, its folder served from now on.</summary>
    /// <param name="trace">The trace, as the page listed it.</param>
    /// <returns>The address, or <see langword="null"/> when the trace or the viewer is not there.</returns>
    public async Task<string?> AddressOfAsync(TraceEntry trace)
    {
        ArgumentNullException.ThrowIfNull(trace);

        var directory = Path.GetDirectoryName(trace.Path)!;

        if (_ended)
        {
            return null;
        }

        await _gate.WaitAsync().ConfigureAwait(false);

        try
        {
            if (!_open.TryGetValue(directory, out var folder))
            {
                folder = await Folder.OpenAsync(viewer, directory, clock, logger).ConfigureAwait(false);

                if (folder is null)
                {
                    return null;
                }

                _open.Add(directory, folder);
                folder.EndsWhenQuiet(EndIfQuietAsync);
                TraceViewerLog.Serving(logger, directory, folder.Port);
            }

            return await folder.AddressOfAsync(trace.Name).ConfigureAwait(false);
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    /// <summary>Ends every folder's listener. The gate is not given back, so nothing opens another.</summary>
    /// <returns>The end.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_ended)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);

        _ended = true;

        foreach (var folder in _open.Values)
        {
            await folder.DisposeAsync().ConfigureAwait(false);
        }

        _open.Clear();
        _gate.Dispose();
    }

    private async Task EndIfQuietAsync(Folder folder)
    {
        if (_ended)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);

        try
        {
            if (folder.LooksAgainIfUsed())
            {
                return;
            }

            _ = _open.Remove(folder.Directory);
            await folder.DisposeAsync().ConfigureAwait(false);
            TraceViewerLog.Ended(logger, folder.Directory, SessionTimes.TraceViewerLinger);
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    /// <summary>One trace folder behind its listener.</summary>
    private sealed class Folder : IPageRoutes, IAsyncDisposable
    {
        /// <summary>The folders beside a trace that hold what it refers to, as <c>playwright-core</c>'s own list of them names them.</summary>
        private static readonly string[] Beside = ["resources", "screencast", "screenshots", "aria", "attachments", "src"];

        /// <summary>The first part of every address of this folder's, with its slash: a new one each time, and no secret.</summary>
        private readonly string _name = Guid.NewGuid().ToString("N") + "/";

        private readonly Dictionary<string, string> _viewer;
        private readonly TimeProvider _clock;
        private PageListener? _listener;
        private ITimer? _quiet;
        private long _lastRequest;
        private int _openings;

        /// <summary>What the folder held when it was last listed: each file's name as the viewer asks for it, and its path.</summary>
        private Dictionary<string, string> _files;

        private Folder(string directory, Dictionary<string, string> viewer, Dictionary<string, string> files, TimeProvider clock)
        {
            Directory = directory;
            _viewer = viewer;
            _files = files;
            _clock = clock;
            _lastRequest = clock.GetTimestamp();
        }

        /// <summary>The trace folder.</summary>
        public string Directory { get; }

        /// <summary>The port it is served on.</summary>
        public int Port => _listener!.Gate.Port;

        /// <inheritdoc />
        /// <remarks>
        /// <b>What the viewer needs beyond the page's own policy</b>: styles it writes into its
        /// markup, pictures it makes itself, its font and its service worker, its own frames, and
        /// the blank page it writes into a <c>data:</c> address and shows in a frame where an
        /// action has no picture of the page. Nothing from anywhere else.
        /// </remarks>
        public IReadOnlyList<KeyValuePair<string, string>> Headers { get; } =
        [
            .. PageListener.SecurityHeaders.Where(static header => header.Key is not ("X-Frame-Options" or "Content-Security-Policy")),
            new("X-Frame-Options", "SAMEORIGIN"),
            new(
                "Content-Security-Policy",
                "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; "
                + "media-src 'self' blob:; connect-src 'self' data: blob:; worker-src 'self'; manifest-src 'self'; frame-src 'self' data:; "
                + "form-action 'none'; frame-ancestors 'self'; base-uri 'none'"),
        ];

        /// <inheritdoc />
        public bool OpensFromAnotherPort => true;

        /// <inheritdoc />
        public string CookiePath => "/" + _name;

        /// <summary>Lists the viewer and the folder and starts the listener.</summary>
        /// <returns>The folder, or <see langword="null"/> when either is not there.</returns>
        public static async Task<Folder?> OpenAsync(string viewer, string directory, TimeProvider clock, ILogger logger)
        {
            var (own, files) = await FileSystemThread.RunAsync(() => (Viewer(viewer), Listed(directory))).ConfigureAwait(false);

            if (!own.ContainsKey("index.html") || files.Count is 0)
            {
                return null;
            }

            var folder = new Folder(directory, own, files, clock);

            folder._listener = await PageListener.StartAsync(folder, logger).ConfigureAwait(false);
            return folder;
        }

        /// <summary>The viewer's address with one trace in it.</summary>
        /// <remarks>
        /// <b>The trace is named <c>.json</c></b>: that is how the viewer asks for a list of the
        /// files a trace is made of, and the only way it opens one that is not a ZIP archive,
        /// which is every trace <c>browser_start_tracing</c> writes. <c>localServer</c> has it
        /// take no trace from another window, and <c>opened</c>, which nothing reads, makes the
        /// address a new one. Upstream's own UI mode adds a timestamp there for the same reason.
        /// </remarks>
        /// <param name="name">The trace's file name.</param>
        /// <returns>The address, or <see langword="null"/> when the file is gone.</returns>
        public async Task<string?> AddressOfAsync(string name)
        {
            _files = await FileSystemThread.RunAsync(() => Listed(Directory)).ConfigureAwait(false);
            _lastRequest = _clock.GetTimestamp();

            if (!_files.ContainsKey(name))
            {
                return null;
            }

            _openings++;

            var list = string.Create(CultureInfo.InvariantCulture, $"{AddressOfFile(Path.GetFileNameWithoutExtension(name) + ".json")}&opened={_openings}");

            return _listener!.Gate.Root + _name + "index.html?localServer=&trace=" + Uri.EscapeDataString(list);
        }

        /// <summary>Ends the folder once nothing has asked for it for the hour.</summary>
        /// <param name="end">What ends it, or looks again.</param>
        public void EndsWhenQuiet(Func<Folder, Task> end) =>
            _quiet = _clock.CreateTimer(_ => _ = end(this), null, SessionTimes.TraceViewerLinger, Timeout.InfiniteTimeSpan);

        /// <summary>Whether it was asked for within the hour, and so is looked at again when that hour is over.</summary>
        /// <returns>Whether it stays.</returns>
        public bool LooksAgainIfUsed()
        {
            var left = SessionTimes.TraceViewerLinger - _clock.GetElapsedTime(Volatile.Read(ref _lastRequest));

            return left > TimeSpan.Zero && _quiet!.Change(left, Timeout.InfiniteTimeSpan);
        }

        /// <inheritdoc />
        public bool IsPage(string route) => string.Equals(route, _name + "index.html", StringComparison.Ordinal);

        /// <inheritdoc />
        public async Task<bool> ServeAsync(HttpContext context, string route, string query)
        {
            Volatile.Write(ref _lastRequest, _clock.GetTimestamp());

            if (!HttpMethods.IsGet(context.Request.Method) || !route.StartsWith(_name, StringComparison.Ordinal))
            {
                return false;
            }

            route = route[_name.Length..];

            if (route is not "file")
            {
                return _viewer.TryGetValue(route, out var own) && await SendAsync(context, own, TypeOf(own)).ConfigureAwait(false);
            }

            // As upstream answers them: a recorded file is data, and never a document of this origin.
            context.Response.Headers.ContentSecurityPolicy = "sandbox";

            if (context.Request.Headers["Sec-Fetch-Dest"].ToString() is "iframe" or "frame" or "embed" or "object")
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return true;
            }

            var name = Uri.UnescapeDataString(PageGate.QueryValue(query, "path") ?? string.Empty);

            // ⚠️ A NAME THE LISTING GAVE, AND NOTHING ELSE. No path is built from what was
            // asked for, so no spelling of one leads out of the folder.
            if (Volatile.Read(ref _files).TryGetValue(name, out var file))
            {
                return await SendAsync(context, file, "application/octet-stream").ConfigureAwait(false);
            }

            if (!name.EndsWith(".json", StringComparison.Ordinal))
            {
                return false;
            }

            var files = await FileSystemThread.RunAsync(() => Listed(Directory)).ConfigureAwait(false);

            Volatile.Write(ref _files, files);

            var trace = name[..^".json".Length];

            if (!files.ContainsKey(trace + ".trace"))
            {
                return false;
            }

            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(Entries(trace, files.Keys), context.RequestAborted).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_quiet is not null)
            {
                await _quiet.DisposeAsync().ConfigureAwait(false);
            }

            if (_listener is not null)
            {
                await _listener.DisposeAsync().ConfigureAwait(false);
            }
        }

        private static string AddressOfFile(string name) => "file?path=" + Uri.EscapeDataString(name);

        /// <summary>The list the viewer reads a trace from: the trace's own files, and everything in the folders beside it.</summary>
        private static ReadOnlyMemory<byte> Entries(string trace, IEnumerable<string> names)
        {
            var buffer = new ArrayBufferWriter<byte>();

            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteStartArray("entries");

                foreach (var name in names.Where(name => name.Contains('/', StringComparison.Ordinal) || IsOf(trace, name)).Order(StringComparer.Ordinal))
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", name);
                    writer.WriteString("path", AddressOfFile(name));
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            return buffer.WrittenMemory;
        }

        /// <summary>Whether a file is the trace's: its name, then a dot, or a dash before a part of it.</summary>
        private static bool IsOf(string trace, string name) =>
            name.Length > trace.Length && name.StartsWith(trace, StringComparison.Ordinal) && name[trace.Length] is '.' or '-';

        /// <summary>The viewer's own files, each by the route it is asked for with.</summary>
        private static Dictionary<string, string> Viewer(string viewer)
        {
            try
            {
                return FileSystemThread.Here.Files(viewer, "*", SearchOption.AllDirectories)
                    .ToDictionary(file => Path.GetRelativePath(viewer, file).Replace('\\', '/'), StringComparer.Ordinal);
            }
            catch (Exception failure) when (IsAbsence(failure))
            {
                return [];
            }
        }

        /// <summary>
        /// A trace folder's files, each by the name the viewer asks for it with. A link is
        /// not followed: it names a file somewhere else.
        /// </summary>
        private static Dictionary<string, string> Listed(string directory)
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);

            if (IsLink(directory) || IsLink(Path.GetDirectoryName(directory)!))
            {
                return files;
            }

            foreach (var (folder, prefix) in Beside.Select(name => (Path.Combine(directory, name), name + "/")).Prepend((directory, string.Empty)))
            {
                try
                {
                    if (IsLink(folder))
                    {
                        continue;
                    }

                    foreach (var file in FileSystemThread.Here.FilesWithSizes(folder, "*").Where(static file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                    {
                        files[prefix + file.Name] = file.FullName;
                    }
                }
                catch (Exception failure) when (IsAbsence(failure))
                {
                    // A trace with no screenshots has no folder for them.
                }
            }

            return files;
        }

        private static bool IsLink(string directory) => new DirectoryInfo(directory) is { Exists: true } found && found.Attributes.HasFlag(FileAttributes.ReparsePoint);

        private static bool IsAbsence(Exception failure) => failure is IOException or UnauthorizedAccessException;

        /// <summary>Sends one file as it is now, shared with a browser that may still write it.</summary>
        private static async Task<bool> SendAsync(HttpContext context, string path, string type)
        {
            try
            {
                var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);

                await using (file.ConfigureAwait(false))
                {
                    context.Response.ContentType = type;
                    await file.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
                }

                return true;
            }
            catch (Exception failure) when (IsAbsence(failure) && !context.Response.HasStarted)
            {
                return false;
            }
        }

        private static string TypeOf(string path) => Path.GetExtension(path) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".ttf" => "font/ttf",
            ".webmanifest" => "application/manifest+json",
            _ => "application/octet-stream",
        };
    }

    /// <summary>The trace viewer's own records.</summary>
    private static partial class TraceViewerLog
    {
        [LoggerMessage(EventId = 7041, Level = LogLevel.Information, Message = "Playwright's trace viewer serves '{Folder}' on 127.0.0.1:{Port}, for a link on the conversations page.")]
        public static partial void Serving(ILogger logger, string folder, int port);

        [LoggerMessage(EventId = 7042, Level = LogLevel.Information, Message = "Playwright's trace viewer no longer serves '{Folder}': nothing asked for it for {Linger}.")]
        public static partial void Ended(ILogger logger, string folder, TimeSpan linger);
    }
}
