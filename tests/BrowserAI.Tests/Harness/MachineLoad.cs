// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>What the machine was carrying when something failed on it.</summary>
/// <remarks>
/// <para>
/// For failure messages only: the numbers depend on what else is running, so no test may assert on
/// them. They are totals for the whole system, and no process is looked up by name.
/// </para>
/// <para>
/// The desktop heap is not in them, because Windows does not report how much of it is used. A
/// browser that cannot start can have hit that limit while everything here looks healthy.
/// <see cref="DesktopHeapProbe"/> tries an allocation there instead, at the moment of a failure.
/// </para>
/// </remarks>
internal static partial class MachineLoad
{
    /// <summary>The figures, one on each line, or why they could not be read.</summary>
    public static string Describe()
    {
        var information = default(PerformanceInformation);
        information.Size = (uint)Marshal.SizeOf<PerformanceInformation>();

        if (!GetPerformanceInfo(ref information, information.Size))
        {
            return $"<GetPerformanceInfo failed: {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)}>";
        }

        var page = (double)information.PageSize;

        return string.Join(
            Environment.NewLine,
            $"  processes:        {information.ProcessCount.ToString(CultureInfo.InvariantCulture)}",
            $"  threads:          {information.ThreadCount.ToString(CultureInfo.InvariantCulture)}",
            $"  kernel handles:   {information.HandleCount.ToString(CultureInfo.InvariantCulture)}",
            $"  physical total:   {Mib(information.PhysicalTotal, page)} MiB",
            $"  physical free:    {Mib(information.PhysicalAvailable, page)} MiB",
            $"  commit total:     {Mib(information.CommitTotal, page)} MiB",
            $"  commit limit:     {Mib(information.CommitLimit, page)} MiB",
            $"  commit peak:      {Mib(information.CommitPeak, page)} MiB",
            $"  processors:       {Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture)}",
            "  desktop heap:     <usage not readable without a kernel debugger; a Chromium that cannot create a window object fails this way and none of the figures above would show it. "
                + "The nearest thing to a reading is DesktopHeapProbe, which tries the allocation instead of asking about it, and which the attribution failure prints directly beneath this block>");
    }

    /// <summary>
    /// The machine's commit charge and its limit, in bytes, or <see langword="null"/> when Windows
    /// gave no answer. Windows counts both in pages.
    /// </summary>
    public static (ulong Committed, ulong Limit)? ReadCommitCharge()
    {
        var information = default(PerformanceInformation);
        information.Size = (uint)Marshal.SizeOf<PerformanceInformation>();

        if (!GetPerformanceInfo(ref information, information.Size))
        {
            return null;
        }

        var page = (ulong)information.PageSize;

        return ((ulong)information.CommitTotal * page, (ulong)information.CommitLimit * page);
    }

    private static string Mib(nuint pages, double pageSize) =>
        (pages * pageSize / (1024 * 1024)).ToString("F0", CultureInfo.InvariantCulture);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPerformanceInfo(ref PerformanceInformation information, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }
}
