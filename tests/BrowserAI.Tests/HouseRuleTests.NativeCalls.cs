// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The rules on calls into native code that no compiler and no analyzer checks, and on the two methods
/// that are safe for one caller only.
/// </summary>
/// <remarks>
/// Breaking one of them fails nothing at that moment. Another library is loaded, the log gives a reason
/// that belongs to something else, or only the published program ends.
/// </remarks>
internal sealed partial class HouseRuleTests
{
    /// <summary>The one file that declares SQLite's functions.</summary>
    private const string SqliteDeclarations = @"src\BrowserAI\Storage\Sqlite.cs";

    /// <summary>The one file with the declarations that other files use, each through <c>using static</c> or by the class's name.</summary>
    private const string SharedDeclarations = @"src\BrowserAI.Core\Interop\Kernel32.cs";

    /// <summary>
    /// The methods that hand the last error on to their caller: each returns right after its own native call,
    /// and <c>NameDoesNotExist</c> is the read itself.
    /// </summary>
    private static readonly string[] HandsTheErrorOn = ["FinalNameOf", "NameDoesNotExist", "TryReadDescriptor", "SpelledSid"];

    /// <summary>The methods that are safe for one caller only, each with that caller and the reason.</summary>
    private static readonly (string Method, string Caller, string Because)[] ForOneCallerOnly =
    [
        (
            "TryTakeWithoutWritingAsync",
            @"src\BrowserAI\Sessions\DestroyTool.cs: TakeToDestroyAsync",
            "it takes a session without writing down who holds it, which only a delete may do"),
        (
            "OpenAsItStandsAsync",
            @"src\BrowserAI\Sessions\SessionLock.cs: TakeAsItStandsAsync",
            "it promises SQLite that nobody writes the file, which is true only for the holder of the session"),
        (
            "SwitchAsync",
            @"src\BrowserAI.App\Page\PageOwnCode.cs: ChangeAsync",
            "it lets an agent's code run as a program of the person, so only the person's click on the page may call it: no start argument, link, message on the pipe or tool"),
    ];

    /// <summary>
    /// Every native declaration in the product names the one place its library is in: Windows' own folder,
    /// and for SQLite the folders of the program.
    /// </summary>
    /// <remarks>
    /// With another place, a file of the same name beside the program is loaded instead of Windows' own.
    /// SQLite's declarations have to agree with each other, because the first one that is called loads the
    /// library for all of them. The compiler's own rule, CA5392, asks for the attribute and not for its value.
    /// </remarks>
    [Test]
    public async Task EveryNativeDeclarationLooksForItsLibraryInTheOnePlaceItIsIn()
    {
        var offences = new List<string>();
        var declarations = 0;

        foreach (var (name, text) in await ProductTextsAsync())
        {
            declarations += NativeDeclarationsIn(text).Count;
            offences.AddRange(SearchPathOffences(name, text));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // Not vacuous: the product declares about a hundred and fifty.
        await Assert.That(declarations).IsGreaterThan(100);

        // The controls: a right one, one that looks elsewhere, one that says nothing, and SQLite's looked for in
        // Windows' own folder.
        const string Right = """
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [LibraryImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static partial bool CloseHandle(nint handle);
            """;

        await Assert.That(SearchPathOffences("control", Right)).IsEmpty();
        await Assert.That(SearchPathOffences("control", Right.Replace("System32", "SafeDirectories", StringComparison.Ordinal)).Count).IsEqualTo(1);
        await Assert.That(SearchPathOffences("control", Right.Replace("[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]", string.Empty, StringComparison.Ordinal)).Count).IsEqualTo(1);
        await Assert.That(SearchPathOffences("control", Right.Replace("\"kernel32.dll\"", "Module", StringComparison.Ordinal)).Count).IsEqualTo(1);

        // A declaration in a form this scan cannot read is named too.
        await Assert.That(SearchPathOffences("control", Right.Replace("private static partial bool", "private static bool", StringComparison.Ordinal)).Count).IsEqualTo(1);
    }

    /// <summary>
    /// Windows' last error is read right after the native call it is about, and only for a declaration that
    /// keeps it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A call in between, such as <c>File.Exists</c> or a <c>Dispose</c>, puts its own error in the place of
    /// the first, usually 0, and the log then says that nothing was wrong. Without
    /// <c>SetLastError = true</c> the number is 0 or belongs to an earlier call.
    /// </para>
    /// <para>
    /// What is looked for is the last call that has ended before the read. A property that makes a call of its
    /// own is not seen.
    /// </para>
    /// </remarks>
    [Test]
    public async Task WindowsLastErrorIsReadRightAfterTheNativeCallItIsAbout()
    {
        var offences = new List<string>();
        var askedAbout = new HashSet<string>(StringComparer.Ordinal);
        var reads = 0;

        var texts = await ProductTextsAsync();
        var shared = NativeDeclarationsIn(texts.Single(static file => file.Name is SharedDeclarations).Text);

        foreach (var (name, text) in texts)
        {
            foreach (var (line, after, fault) in ErrorReadsIn(text, shared))
            {
                reads++;
                _ = askedAbout.Add(after);

                if (fault is not null)
                {
                    offences.Add($"{name}:{line}: {fault}");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // Not vacuous: the product reads the error in about fifty places, and through both methods that hand it on.
        await Assert.That(reads).IsGreaterThan(40);
        await Assert.That(string.Join(", ", HandsTheErrorOn.Except(askedAbout, StringComparer.Ordinal))).IsEmpty();

        // The controls.
        const string Right = """
            [LibraryImport("kernel32.dll", SetLastError = true)]
            private static partial bool CloseHandle(nint handle);

            public static void Close(nint handle, string path)
            {
                if (CloseHandle(handle))
                {
                    _ = File.Exists(path);
                    return;
                }

                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"{path} stays open.");
            }
            """;

        // A branch that returns does not stand between the call and the read.
        await Assert.That(string.Join(Environment.NewLine, FaultsIn(Right))).IsEmpty();

        // One that goes on does, and so does a statement beside the read, also when the read is in a text.
        await Assert.That(FaultsIn(Right.Replace("return;", string.Empty, StringComparison.Ordinal)).Count).IsEqualTo(1);
        await Assert.That(FaultsIn(Right.Replace("throw new", "Log(path);\n    throw new", StringComparison.Ordinal)).Count).IsEqualTo(1);
        await Assert.That(FaultsIn(Right.Replace(
            "throw new Win32Exception(Marshal.GetLastPInvokeError(), $\"{path} stays open.\");",
            "Log(path);\n    throw new IOException($\"{path}: {Marshal.GetLastPInvokeError()}\");",
            StringComparison.Ordinal)).Count).IsEqualTo(1);

        // A declaration that does not keep the error has none to read.
        await Assert.That(FaultsIn(Right.Replace(", SetLastError = true", string.Empty, StringComparison.Ordinal)).Count).IsEqualTo(1);

        // A shared declaration counts in a file that uses the shared ones, and in no other.
        const string Elsewhere = """
            using static BrowserAI.Interop.Kernel32;

            public static void Close(nint handle)
            {
                if (!CloseHandle(handle))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }
            """;

        await Assert.That(shared.Any(static one => one.Name is "CloseHandle" && one.KeepsTheError)).IsTrue();
        await Assert.That(ErrorReadsIn(Elsewhere, shared).Single().Fault).IsNull();
        await Assert.That(ErrorReadsIn(Elsewhere, []).Single().Fault).IsNotNull();
        await Assert.That(ErrorReadsIn(Elsewhere.Replace("using static BrowserAI.Interop.Kernel32;", string.Empty, StringComparison.Ordinal), shared).Single().Fault).IsNotNull();
    }

    /// <summary>
    /// SQLite is initialised before anything else of it is called: a database is opened in one place, right
    /// after the call that initialises the library, and every other function takes the handle an open gives.
    /// </summary>
    /// <remarks>
    /// Without it the published program ends with an access violation. No other test sees that, because a
    /// test host loads another build of the library, which initialises itself.
    /// </remarks>
    [Test]
    public async Task SqliteIsInitialisedBeforeAnythingElseOfItIsCalled()
    {
        var texts = await ProductTextsAsync();

        var opens = texts.SelectMany(static file => SqliteOpens(file.Name, file.Text));

        await Assert.That(string.Join(Environment.NewLine, opens)).IsEqualTo(@"src\BrowserAI\Storage\SqliteDatabase.cs: initialised first");

        // Declared in one file, so that this test reads every function the product can call.
        var elsewhere = texts
            .Where(static file => file.Name is not SqliteDeclarations)
            .SelectMany(static file => NativeDeclarationsIn(file.Text).Where(IsSqlites).Select(one => $"{file.Name}:{one.Line}: {one.Name}"));

        await Assert.That(string.Join(Environment.NewLine, elsewhere)).IsEmpty();

        var withoutAHandle = NativeDeclarationsIn(texts.Single(static file => file.Name is SqliteDeclarations).Text)
            .Where(static function => !TakesASqliteHandle().IsMatch(function.Parameters))
            .Select(static function => function.Name);

        await Assert.That(string.Join(", ", withoutAHandle))
            .IsEqualTo("Initialize, LibVersion, ErrorString, OpenV2, CloseV2, FinalizeStatement")
            .Because("a function that takes no handle can be called before the library is initialised. The first three may be, and the last two get what the handles themselves close");

        // The controls: an open with nothing before it, and one that is not the next statement.
        await Assert.That(string.Join(", ", SqliteOpens("control", "Sqlite.EnsureInitialized();\nvar result = Sqlite.OpenV2(path);"))).IsEqualTo("control: initialised first");
        await Assert.That(string.Join(", ", SqliteOpens("control", "var result = Sqlite.OpenV2(path);"))).IsEqualTo("control: not initialised first");
        await Assert.That(string.Join(", ", SqliteOpens("control", "Sqlite.EnsureInitialized();\nLog(path);\nvar result = Sqlite.OpenV2(path);"))).IsEqualTo("control: not initialised first");
    }

    /// <summary>A method that is safe for one caller only has that caller and no other.</summary>
    [Test]
    public async Task AMethodThatIsSafeForOneCallerHasNoOther()
    {
        var texts = await ProductTextsAsync();

        foreach (var (method, caller, because) in ForOneCallerOnly)
        {
            var callers = texts.SelectMany(file => CallersOf(method, file.Name, file.Text)).Distinct(StringComparer.Ordinal);

            await Assert.That(string.Join(Environment.NewLine, callers)).IsEqualTo(caller).Because(because);
        }

        // The control: a call is named with the member it stands in, and a declaration is no call.
        const string Another = """
                public static async Task<SessionStore> OpenAsItStandsAsync(string path)
                {
                }

                private async Task<(string Said, bool Done)> LookAsync(string path)
                {
                    _ = await SessionStore.OpenAsItStandsAsync(path);
                }
            """;

        await Assert.That(string.Join(", ", CallersOf("OpenAsItStandsAsync", "control", Another))).IsEqualTo("control: LookAsync");
    }

    /// <summary>One native declaration, as it stands in the text.</summary>
    /// <param name="Line">The line its attributes start on.</param>
    /// <param name="Library">The library as written: a literal, or the name of a constant.</param>
    /// <param name="KeepsTheError">Whether it says <c>SetLastError = true</c>.</param>
    /// <param name="SearchPath">The places its attribute names, empty without one.</param>
    /// <param name="Name">The method's name.</param>
    /// <param name="Parameters">What stands between its parentheses.</param>
    private sealed record NativeDeclaration(int Line, string Library, bool KeepsTheError, string SearchPath, string Name, string Parameters);

    /// <summary>The text of every file the product ships, by its path from the root.</summary>
    private static async Task<List<(string Name, string Text)>> ProductTextsAsync()
    {
        var texts = await TestFiles.ReadAllTextAsync(RepositoryLayout.ProductSourceFiles);

        return [.. RepositoryLayout.ProductSourceFiles.Select(file => (Relative(file), texts[file.FullName]))];
    }

    private static List<NativeDeclaration> NativeDeclarationsIn(string text)
    {
        var found = new List<NativeDeclaration>();

        if (!NativeAttribute().IsMatch(text))
        {
            return found;
        }

        // Read in the code, and the library's name in the text, because the code has its literals blanked.
        foreach (Match declaration in Declared().Matches(CodeOf(text)))
        {
            var options = declaration.Groups["options"];
            var attributes = declaration.Groups["before"].Value + declaration.Groups["after"].Value;

            found.Add(new NativeDeclaration(
                text.AsSpan(0, declaration.Index).Count('\n') + 1,
                text[options.Index..(options.Index + options.Length)].Split(',')[0].Trim(),
                options.Value.Contains("SetLastError = true", StringComparison.Ordinal),
                string.Join(" and ", SearchPlace().Matches(attributes).Select(static place => place.Groups["place"].Value)),
                declaration.Groups["name"].Value,
                declaration.Groups["parameters"].Value));
        }

        return found;
    }

    private static bool IsSqlites(NativeDeclaration declaration) =>
        declaration.Library is "Module" or "Sqlite.Module" or "\"e_sqlite3\"" or "\"e_sqlite3.dll\"";

    /// <summary>The declarations that look for their library in another place, and those that cannot be read.</summary>
    private static List<string> SearchPathOffences(string name, string text)
    {
        var declarations = NativeDeclarationsIn(text);
        var offences = new List<string>();

        foreach (var declaration in declarations)
        {
            var wanted = IsSqlites(declaration) ? "SafeDirectories" : "System32";

            if (!string.Equals(declaration.SearchPath, wanted, StringComparison.Ordinal))
            {
                offences.Add($"{name}:{declaration.Line}: {declaration.Name} looks for {declaration.Library} in '{declaration.SearchPath}' and not in {wanted}");
            }
        }

        var written = NativeAttribute().IsMatch(text) ? NativeAttribute().Count(CodeOf(text)) : 0;

        if (written != declarations.Count)
        {
            offences.Add($"{name}: {written} native declarations, of which this test can read {declarations.Count}");
        }

        return offences;
    }

    private static List<string> FaultsIn(string text) =>
        [.. ErrorReadsIn(text, []).Where(static read => read.Fault is not null).Select(static read => read.Fault!)];

    /// <summary>Every read of the last error, with the call that ended last before it and what is wrong.</summary>
    /// <param name="text">The text of one file.</param>
    /// <param name="shared">The declarations that a file can use without having them itself.</param>
    private static List<(int Line, string After, string? Fault)> ErrorReadsIn(string text, IReadOnlyList<NativeDeclaration> shared)
    {
        var found = new List<(int Line, string After, string? Fault)>();

        if (!LastErrorRead().IsMatch(text))
        {
            return found;
        }

        var code = CodeOf(text);
        var comments = Commentary.SpansOf(text, ".cs");
        var own = NativeDeclarationsIn(text);

        // A declaration of the file's own hides the shared ones of that name, as it does for the compiler.
        var reachable = text.Contains("Kernel32", StringComparison.Ordinal)
            ? own.Concat(shared.Where(one => !own.Exists(mine => string.Equals(mine.Name, one.Name, StringComparison.Ordinal))))
            : own;

        var keepsTheError = reachable
            .GroupBy(static declaration => declaration.Name, StringComparer.Ordinal)
            .ToDictionary(static overloads => overloads.Key, static overloads => overloads.All(static one => one.KeepsTheError), StringComparer.Ordinal);

        foreach (Match read in LastErrorRead().Matches(text))
        {
            // A read inside an interpolated text is code too, so only the comments are passed over.
            if (comments.Exists(span => read.Index >= span.Start && read.Index < span.End))
            {
                continue;
            }

            var after = CallBefore(code, read.Index);

            var fault = HandsTheErrorOn.Contains(after, StringComparer.Ordinal) ? null
                : !keepsTheError.TryGetValue(after, out var keeps)
                    ? $"the last error is read after '{after}', which can have put its own in the place of the native call's. A method that returns right after its own native call can go into {nameof(HandsTheErrorOn)}"
                : keeps ? null
                : $"the last error is read after '{after}', which is declared without SetLastError = true, so nothing kept it";

            found.Add((text.AsSpan(0, read.Index).Count('\n') + 1, after, fault));
        }

        return found;
    }

    /// <summary>
    /// The name of the last call that has ended before a position, in code with its literals blanked, or
    /// nothing when there is none.
    /// </summary>
    private static string CallBefore(string code, int at)
    {
        for (var index = at - 1; index >= 0; index--)
        {
            if (code[index] is '}')
            {
                var start = OpeningOf(code, index, '{', '}');

                // Nothing comes to the read through a block that leaves, nor through the other half of an else.
                if (LeavesAtItsEnd().IsMatch(code.AsSpan(start + 1, index - start - 1))
                    || code.AsSpan(index + 1).TrimStart().StartsWith("else", StringComparison.Ordinal))
                {
                    index = start;
                }
            }
            else if (code[index] is ')')
            {
                var end = OpeningOf(code, index, '(', ')');

                if (end > 0 && code[end - 1] is '>')
                {
                    end = OpeningOf(code, end - 1, '<', '>');
                }

                var start = end;

                while (start > 0 && (char.IsAsciiLetterOrDigit(code[start - 1]) || code[start - 1] is '_'))
                {
                    start--;
                }

                var name = code[start..end];

                // A name directly before the parenthesis is a call. After `if` and its like there is a space.
                if (name.Length is 0)
                {
                    continue;
                }

                // These two change nothing: an earlier read, and the call that only keeps an object alive.
                if (name is "GetLastPInvokeError" or "KeepAlive")
                {
                    index = start;
                    continue;
                }

                return name;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// The bracket that opens the one at a position, in code with its literals blanked, or the start of the code.
    /// </summary>
    private static int OpeningOf(string code, int close, char opening, char closing)
    {
        var depth = 0;

        for (var index = close; index >= 0; index--)
        {
            if (code[index] == closing)
            {
                depth++;
            }
            else if (code[index] == opening && --depth is 0)
            {
                return index;
            }
        }

        return 0;
    }

    /// <summary>Every open of a database through SQLite itself, and whether the statement before it initialises the library.</summary>
    private static List<string> SqliteOpens(string name, string text) =>
        text.Contains("OpenV2(", StringComparison.Ordinal)
            ? [.. SqliteOpen().Matches(CodeOf(text)).Select(open => $"{name}: {(open.Groups["initialised"].Success ? "initialised first" : "not initialised first")}")]
            : [];

    /// <summary>Every call of a method, as the file and the member it stands in.</summary>
    private static List<string> CallersOf(string method, string name, string text)
    {
        if (!text.Contains(method + "(", StringComparison.Ordinal))
        {
            return [];
        }

        var code = CodeOf(text);

        // Behind its return type the name is the declaration's.
        return
        [
            .. Regex.Matches(code, $@"(?<!\bTask(?:<\w+>)?\s)\b{Regex.Escape(method)}\(", RegexOptions.CultureInvariant)
                .Select(call => $"{name}: {MemberHeader().Matches(code[..call.Index]).LastOrDefault()?.Groups["name"].Value ?? "outside any member"}"),
        ];
    }

    [GeneratedRegex(@"\[(?:LibraryImport|DllImport)\(", RegexOptions.CultureInvariant)]
    private static partial Regex NativeAttribute();

    /// <summary>A native declaration with the attributes on both sides of the one that names its library.</summary>
    [GeneratedRegex(
        @"(?<before>(?:\[[^\]]*\]\s*)*)\[(?:LibraryImport|DllImport)\((?<options>[^\]]*)\)\]\s*(?<after>[^;]*?)\b(?:partial|extern)\s+[\w<>?*.]+\s+(?<name>\w+)\((?<parameters>[^;]*)\);",
        RegexOptions.CultureInvariant)]
    private static partial Regex Declared();

    [GeneratedRegex(@"\bDllImportSearchPath\.(?<place>\w+)", RegexOptions.CultureInvariant)]
    private static partial Regex SearchPlace();

    /// <summary>A read of the last error, also through the exception that reads it itself and through <c>NameDoesNotExist</c>.</summary>
    [GeneratedRegex(@"\bMarshal\.GetLast(?:PInvoke|Win32|System)Error\(|\bnew Win32Exception\(\)|(?<!\bbool\s)\bNameDoesNotExist\(", RegexOptions.CultureInvariant)]
    private static partial Regex LastErrorRead();

    /// <summary>A block whose last statement leaves it.</summary>
    [GeneratedRegex(@"(?:^|[;{}])\s*(?:throw|return|continue|break)\b[^;]*;\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex LeavesAtItsEnd();

    [GeneratedRegex(@"(?<initialised>\bEnsureInitialized\(\);[^;{}]*)?(?<!\bint\s)\bOpenV2\(", RegexOptions.CultureInvariant)]
    private static partial Regex SqliteOpen();

    /// <summary>A handle that a function is given, and not one it gives back.</summary>
    [GeneratedRegex(@"(?<!\bout\s)\bSqlite(?:Database|Statement)Handle\b", RegexOptions.CultureInvariant)]
    private static partial Regex TakesASqliteHandle();

    /// <summary>The first line of a member of a type that stands in no other type.</summary>
    [GeneratedRegex(@"^    (?:public|private|internal|protected)\b[^\n=;]*?\b(?<name>\w+)(?:<[^<>()\n]*>)?\(", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex MemberHeader();
}
