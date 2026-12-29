// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Reflection;

namespace BrowserAI.Hosting;

/// <summary>A resource the build compiled into the binary, as bytes.</summary>
/// <remarks>
/// Copied out of the image's memory instead of read through a stream, because synchronous stream
/// reads are banned in this repository and an embedded resource is memory the process already has.
/// </remarks>
internal static class EmbeddedResource
{
    /// <summary>A resource's bytes, or <see langword="null"/> when the binary carries no such resource.</summary>
    public static unsafe byte[]? BytesOf(Assembly assembly, string name)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        using var stream = assembly.GetManifestResourceStream(name);

        return stream switch
        {
            null => null,
            UnmanagedMemoryStream memory => new ReadOnlySpan<byte>(memory.PositionPointer, checked((int)(memory.Length - memory.Position))).ToArray(),
            _ => throw new InvalidOperationException($"The resource '{name}' is not in this binary's memory."),
        };
    }
}
