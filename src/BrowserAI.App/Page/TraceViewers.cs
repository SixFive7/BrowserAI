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
/// Playwright's own trace viewer, served read only to the person's browser: each trace folder on a
/// port and a token of its own.
/// </summary>
/// <remarks>
/// <para>
/// The viewer is the payload's own files, <c>lib\vite\traceViewer</c> of <c>playwright-core</c>,
/// unchanged. Playwright's <c>show-trace</c> is not used: it is one more process to end before an
/// update, and it does not stand behind <see cref="PageGate"/>. The viewer needs only two routes of a
/// server, its own files and the trace's.
/// </para>
/// <para>
/// Each folder has a port of its own and never the page's. The viewer replays a page that an agent
/// recorded, in a frame that may run script on the viewer's origin. A port is an origin, so a replayed
/// page can reach its own trace folder and nothing of the page that posts BrowserAI's actions.
/// </para>
/// <para>
/// The first address trades its token for a cookie, so the address bar shows no token. The path keeps a
/// name made for the folder, which is no secret. The viewer registers a service worker, which a browser
/// keeps as long as it likes; registered for a whole port it would answer whatever listens there next,
/// and under this path it does not. The cookie is limited to the path too: a browser sends a cookie set
/// for <c>/</c> to every port of 127.0.0.1, and some hundred of them would take the requests of
/// BrowserAI's own page past <see cref="PageListener.MaximumHeaderBytes"/>.
/// </para>
/// <para>
/// A listener ends <see cref="SessionTimes.TraceViewerLinger"/> after its last request, or with the
/// background, because the viewer says nothing when its tab closes. The link on the page opens a new one.
/// </para>
/// </remarks>
internal sealed partial class TraceViewers(string viewer, TimeProvider clock, ILogger logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Folder> _open = [with(StringComparer.OrdinalIgnoreCase)];
    private volatile bool _ended;

    /// <summary>Whether the viewer's files are there. A damaged install has none, and so has a Playwright that moved them.</summary>
    public bool IsThere => File.Exists(Path.Combine(viewer, "index.html"));

    public int Count => _open.Count;

    /// <summary>
    /// The address that opens one trace in the viewer, with its folder served from now on, or
    /// <see langword="null"/> when the trace or the viewer is not there.
    /// </summary>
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

    private sealed class Folder : IPageRoutes, IAsyncDisposable
    {
        /// <summary>The folders beside a trace that hold what it refers to, by the names <c>playwright-core</c> gives them.</summary>
        private static readonly string[] Beside = ["resources", "screencast", "screenshots", "aria", "attachments", "src"];

        /// <summary>The first part of this folder's addresses, with its slash. It is new each time, and no secret.</summary>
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

        public string Directory { get; }

        public int Port => _listener!.Gate.Port;

        /// <inheritdoc />
        /// <remarks>
        /// The viewer needs more than the page's own policy allows: styles it writes into its markup, pictures
        /// it makes itself, its font, its service worker, its own frames, and the blank <c>data:</c> page it
        /// shows in a frame where an action has no picture. Nothing may come from anywhere else.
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

        /// <summary>Lists the viewer and the folder and starts the listener; <see langword="null"/> when either is not there.</summary>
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

        /// <summary>The viewer's address with one trace in it, or <see langword="null"/> when the file is gone.</summary>
        /// <remarks>
        /// The trace is named <c>.json</c>, because that is how the viewer asks for a list of the files a trace
        /// is made of. It is the only way it opens a trace that is not a ZIP archive, and
        /// <c>browser_start_tracing</c> writes no archive. <c>localServer</c> makes it take no trace from
        /// another window. Nothing reads <c>opened</c>: it makes each address a new one, because the viewer's
        /// service worker keeps what it read under an address, and a trace opened while an agent still recorded
        /// it would keep opening as it was then.
        /// </remarks>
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

        /// <summary>Calls <paramref name="end"/> once <see cref="SessionTimes.TraceViewerLinger"/> has passed. That ends the folder, or looks again later.</summary>
        public void EndsWhenQuiet(Func<Folder, Task> end) =>
            _quiet = _clock.CreateTimer(_ => _ = end(this), null, SessionTimes.TraceViewerLinger, Timeout.InfiniteTimeSpan);

        /// <summary>Whether the folder was used within the linger. If so, the timer is set for the moment that linger ends.</summary>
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

            // A recorded file is data and never a document of this origin, as Playwright's own server answers it.
            context.Response.Headers.ContentSecurityPolicy = "sandbox";

            if (context.Request.Headers["Sec-Fetch-Dest"].ToString() is "iframe" or "frame" or "embed" or "object")
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return true;
            }

            var name = Uri.UnescapeDataString(PageGate.QueryValue(query, "path") ?? string.Empty);

            // Only a name that the listing gave is served. No path is built from what was asked for, so no
            // spelling of a name leads out of the folder.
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
        /// A trace folder's files, each by the name the viewer asks for it with. A link is not followed,
        /// because it names a file somewhere else.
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

    private static partial class TraceViewerLog
    {
        [LoggerMessage(EventId = 7041, Level = LogLevel.Information, Message = "Playwright's trace viewer serves '{Folder}' on 127.0.0.1:{Port}, for a link on the conversations page.")]
        public static partial void Serving(ILogger logger, string folder, int port);

        [LoggerMessage(EventId = 7042, Level = LogLevel.Information, Message = "Playwright's trace viewer no longer serves '{Folder}': nothing asked for it for {Linger}.")]
        public static partial void Ended(ILogger logger, string folder, TimeSpan linger);
    }
}
