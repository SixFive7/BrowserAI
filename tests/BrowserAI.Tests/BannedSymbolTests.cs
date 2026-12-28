// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace BrowserAI.Tests;

/// <summary>Every entry of the banned-symbol lists names something that exists.</summary>
/// <remarks>
/// <para>
/// <b>The analyzer passes over an entry that names nothing, and says nothing.</b> So a member
/// that is renamed takes its ban with it: on 2026-10-11 three bans of the suite named members
/// that had gone, and a test that opened a real browser tab would have built.
/// </para>
/// <para>
/// <b>Read by reflection, and no package for it.</b> The analyzer's own reader is Roslyn's
/// <c>DocumentationCommentId</c>; this writes the same identifiers from the assemblies the test
/// host runs on, so an entry is held to the framework and to the product as they were built.
/// </para>
/// </remarks>
internal sealed class BannedSymbolTests
{
    /// <summary>The name every list has.</summary>
    private const string ListName = "BannedSymbols.txt";

    /// <summary>The namespaces Windows itself describes, which no project here references.</summary>
    private const string WindowsNamespace = "Windows.";

    /// <summary>Everything of a type itself, inherited members left out, as an entry names them.</summary>
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    /// <summary>The simple names of every assembly this host can load, asked for once.</summary>
    private static readonly string[] Loadable =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => Path.GetFileNameWithoutExtension(path)),
    ];

    /// <summary>
    /// Every entry of the three lists resolves, and an entry whose member was renamed, whose
    /// type is gone or whose parameters changed is named.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryBannedEntryNamesASymbolThatExists()
    {
        var lists = RepositoryLayout.SourceFilesUnder(["build", "src", "tests"], [ListName]);

        await Assert.That(lists.Count).IsEqualTo(3);

        var windows = await WindowsTypesAsync();
        var unresolved = new List<string>();

        foreach (var list in lists)
        {
            var entries = EntriesOf(await File.ReadAllTextAsync(list.FullName));

            // A list this reads nothing out of would pass over everything.
            await Assert.That(entries.Count).IsGreaterThan(0).Because(list.FullName);

            unresolved.AddRange(entries.Where(entry => !Exists(entry, windows)).Select(entry => $"{list.FullName}: {entry}"));
        }

        await Assert.That(string.Join(Environment.NewLine, unresolved)).IsEmpty()
            .Because("the analyzer passes over an entry that names nothing, so what it banned is allowed: name the member as it is called now, or take the entry out");

        // The control, one per way an entry goes stale, beside the entry it came from.
        await Assert.That(Exists("M:System.Threading.Thread.Join(System.Int32)", windows)).IsTrue();
        await Assert.That(Exists("M:System.Threading.Thread.JoinAsync(System.Int32)", windows)).IsFalse();
        await Assert.That(Exists("M:System.Threading.Thread.Join(System.Int64)", windows)).IsFalse();
        await Assert.That(Exists("M:System.Threading.Threads.Join(System.Int32)", windows)).IsFalse();
        await Assert.That(Exists("P:System.Threading.Tasks.Task`1.Result", windows)).IsTrue();
        await Assert.That(Exists("P:System.Threading.Tasks.Task.Result", windows)).IsFalse();
        await Assert.That(Exists("T:Windows.UI.Color", windows)).IsTrue();
        await Assert.That(Exists("T:Windows.UI.Colour", windows)).IsFalse();
    }

    /// <summary>The identifiers of one list, without its comments and its messages.</summary>
    /// <param name="text">The list's text.</param>
    /// <returns>One identifier per entry.</returns>
    private static List<string> EntriesOf(string text) =>
    [
        .. text.Split('\n')
            .Select(static line => line.Trim())
            .Where(static line => line.Length > 2 && line[1] is ':')
            .Select(static line => line.Split(';', 2)[0].Trim()),
    ];

    /// <summary>Whether an identifier names a symbol of the framework, of Windows or of the product.</summary>
    /// <param name="entry">The identifier, <c>T:</c>, <c>M:</c>, <c>P:</c>, <c>F:</c> or <c>E:</c>.</param>
    /// <param name="windows">The types Windows describes.</param>
    /// <returns>Whether it exists.</returns>
    private static bool Exists(string entry, HashSet<string> windows)
    {
        var named = entry[2..];

        if (named.StartsWith(WindowsNamespace, StringComparison.Ordinal))
        {
            return entry[0] is 'T' && windows.Contains(named);
        }

        if (entry[0] is 'T')
        {
            return TypeNamed(named) is not null;
        }

        var path = named.Split('(', 2)[0];

        return TypeNamed(path[..path.LastIndexOf('.', StringComparison.Ordinal)]) is { } owner
            && owner.GetMembers(Declared).Any(member => string.Equals(IdentifierOf(member), entry, StringComparison.Ordinal));
    }

    /// <summary>
    /// The type a dotted name means, looked for in the assemblies whose name it begins with
    /// before any other.
    /// </summary>
    /// <param name="dotted">The name as an entry spells it, a nested type behind a dot.</param>
    /// <returns>The type, or <see langword="null"/>.</returns>
    private static Type? TypeNamed(string dotted)
    {
        // Reflection writes a nested type behind a plus, and an entry does not say which of its
        // dots is one, so each is tried from the right.
        var spellings = new List<string> { dotted };

        for (var dot = dotted.LastIndexOf('.', StringComparison.Ordinal); dot > 0; dot = dotted.LastIndexOf('.', dot - 1, StringComparison.Ordinal))
        {
            spellings.Add($"{dotted[..dot]}+{dotted[(dot + 1)..].Replace('.', '+')}");
        }

        foreach (var name in Loadable
            .OrderByDescending(name => name is "System.Private.CoreLib")
            .ThenByDescending(name => dotted.StartsWith(name, StringComparison.Ordinal) ? name.Length : 0))
        {
            if (Loaded(name) is { } assembly && spellings.Select(spelling => assembly.GetType(spelling, throwOnError: false)).FirstOrDefault(static type => type is not null) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>An assembly by its simple name, or <see langword="null"/> for a file that is no assembly.</summary>
    /// <param name="name">The simple name.</param>
    /// <returns>The assembly.</returns>
    private static System.Reflection.Assembly? Loaded(string name)
    {
        try
        {
            return System.Reflection.Assembly.Load(new AssemblyName(name));
        }
        catch (Exception failure) when (failure is BadImageFormatException or FileLoadException or FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>A member's identifier, in the form the lists write.</summary>
    /// <param name="member">The member.</param>
    /// <returns>The identifier, or <see langword="null"/> for a member no entry can name.</returns>
    private static string? IdentifierOf(MemberInfo member)
    {
        var owner = member.DeclaringType!.FullName!.Replace('+', '.');

        return member switch
        {
            ConstructorInfo made => $"M:{owner}.{made.Name.Replace('.', '#')}{Parameters(made.GetParameters())}",
            MethodInfo method => $"M:{owner}.{method.Name}{(method.IsGenericMethod ? $"``{method.GetGenericArguments().Length.ToString(CultureInfo.InvariantCulture)}" : string.Empty)}{Parameters(method.GetParameters())}",
            PropertyInfo property => $"P:{owner}.{property.Name}{Parameters(property.GetIndexParameters())}",
            FieldInfo field => $"F:{owner}.{field.Name}",
            EventInfo raised => $"E:{owner}.{raised.Name}",
            _ => null,
        };
    }

    /// <summary>A parameter list, or nothing for a member that takes none.</summary>
    /// <param name="parameters">The parameters.</param>
    /// <returns>The list, in brackets.</returns>
    private static string Parameters(ParameterInfo[] parameters) =>
        parameters.Length is 0 ? string.Empty : $"({string.Join(',', parameters.Select(static parameter => Spelled(parameter.ParameterType)))})";

    /// <summary>A parameter's type, in the form the lists write.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Its spelling.</returns>
    private static string Spelled(Type type)
    {
        if (type.IsByRef)
        {
            return $"{Spelled(type.GetElementType()!)}@";
        }

        if (type.IsPointer)
        {
            return $"{Spelled(type.GetElementType()!)}*";
        }

        if (type.IsArray)
        {
            return $"{Spelled(type.GetElementType()!)}[{string.Join(',', Enumerable.Repeat("0:", type.GetArrayRank() is 1 ? 0 : type.GetArrayRank()))}]";
        }

        if (type.IsGenericParameter)
        {
            return $"{(type.DeclaringMethod is null ? "`" : "``")}{type.GenericParameterPosition.ToString(CultureInfo.InvariantCulture)}";
        }

        if (!type.IsGenericType)
        {
            return type.FullName!.Replace('+', '.');
        }

        // The arguments stand behind the part of the name that declares them.
        var arguments = type.GetGenericArguments();
        var spelled = new StringBuilder();
        var used = 0;

        foreach (var part in type.GetGenericTypeDefinition().FullName!.Split('+'))
        {
            var pieces = part.Split('`', 2);

            _ = spelled.Append(spelled.Length is 0 ? string.Empty : ".").Append(pieces[0]);

            if (pieces.Length is 2)
            {
                var own = int.Parse(pieces[1], CultureInfo.InvariantCulture);

                _ = spelled.Append('{').AppendJoin(',', arguments.Skip(used).Take(own).Select(Spelled)).Append('}');
                used += own;
            }
        }

        return spelled.ToString();
    }

    /// <summary>
    /// The types Windows describes about itself, read out of the description this machine carries.
    /// </summary>
    /// <remarks>
    /// The suite's bans on a real toast name three of them, and its projects reference no
    /// projection, so reflection cannot see them. Every Windows this runs on has the file.
    /// </remarks>
    /// <returns>Their full names.</returns>
    private static async Task<HashSet<string>> WindowsTypesAsync()
    {
        var described = Path.Combine(Environment.SystemDirectory, "WinMetadata", "Windows.UI.winmd");

        using var image = new PEReader(new MemoryStream(await File.ReadAllBytesAsync(described)));
        var reader = image.GetMetadataReader();

        return
        [
            .. reader.TypeDefinitions
                .Select(reader.GetTypeDefinition)
                .Select(type => $"{reader.GetString(type.Namespace)}.{reader.GetString(type.Name)}"),
        ];
    }
}
