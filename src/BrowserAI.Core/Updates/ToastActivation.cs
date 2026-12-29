// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using BrowserAI.Interop;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>What BrowserAI does when COM starts it for a click on one of its toasts.</summary>
/// <remarks>
/// The process COM starts serves the click, whether or not the background is running, because a
/// window that process opens may come to the front.
/// </remarks>
internal static partial class ToastActivation
{
    /// <summary>The page an update click opens.</summary>
    public const string UpdatePage = "update";

    /// <summary>The page a changelog click opens.</summary>
    public const string ChangelogPage = "changelog";

    /// <summary>The page a click on the broken install's toast opens. It says how to reinstall.</summary>
    public const string StatusPage = "status";

    /// <summary>How long the activator waits for COM to hand it the click. A hang detector: COM does so as soon as the class is registered.</summary>
    public static TimeSpan ActivationBound { get; } = UpdateBudgets.ToastActivationBound;

    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>Whether this start is COM's, for a click.</summary>
    public static bool IsActivation(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Contains(ToastActivatorRegistration.Argument, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Registers the activator's class for this process, waits for the click COM started it for, and
    /// returns it, or <see langword="null"/> when none came within <see cref="ActivationBound"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="ToastInterop.CoIncrementMTAUsage"/> keeps the process's multithreaded apartment alive
    /// for as long as the registration stands, so no thread has to stay in it while the click is
    /// awaited.
    /// </remarks>
    public static async Task<ToastClick?> ReceiveAsync(string appUserModelId, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appUserModelId);
        ArgumentNullException.ThrowIfNull(logger);

        var clicked = new TaskCompletionSource<ToastClick>(TaskCreationOptions.RunContinuationsAsynchronously);
        var activator = ToastActivatorRegistration.ClassFor(appUserModelId);

        var counted = ToastInterop.CoIncrementMTAUsage(out var usage);

        if (counted < 0)
        {
            ToastActivationLog.NotRegistered(logger, counted);
            return null;
        }

        var factory = NewFactory(clicked);

        return await ServeAsync(
            () => InTheApartmentAsync(() =>
            {
                var answer = ToastInterop.CoRegisterClassObject(activator, factory, ToastInterop.LocalServer, ToastInterop.SingleUse, out var cookie);
                return (answer, cookie);
            }),
            cookie => InTheApartmentAsync(() => (ToastInterop.CoRevokeClassObject(cookie), 0u)),
            () =>
            {
                _ = Marshal.Release(factory);
                _ = ToastInterop.CoDecrementMTAUsage(usage);
            },
            clicked.Task,
            TimeProvider.System,
            logger).ConfigureAwait(false);
    }

    /// <summary>
    /// Registers the class, waits for the click, and takes the class back. Apart from <see cref="ReceiveAsync"/>, so
    /// that a test can have it without COM.
    /// </summary>
    /// <param name="register">Registers the class, and answers the result and what takes it back.</param>
    /// <param name="revoke">Takes the class back.</param>
    /// <param name="letGo">Lets go of what <paramref name="register"/> uses. It runs once.</param>
    /// <param name="clicked">The click.</param>
    /// <param name="clock">The clock of both bounds.</param>
    /// <param name="logger">Where it is said how it went.</param>
    internal static async Task<ToastClick?> ServeAsync(
        Func<Task<(int Answer, uint Cookie)>> register,
        Func<uint, Task> revoke,
        Action letGo,
        Task<ToastClick> clicked,
        TimeProvider clock,
        ILogger logger)
    {
        var registering = registerAsync();
        var late = false;

        try
        {
            var (answer, _) = await registering.WaitAsync(ActivationBound, clock).ConfigureAwait(false);

            if (answer < 0)
            {
                ToastActivationLog.NotRegistered(logger, answer);
                return null;
            }

            return await ClickAsync(clicked, clock, logger).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            late = true;
            ToastActivationLog.NotRegistered(logger, ToastInterop.NoInterface);
            return null;
        }
        finally
        {
            var takenBack = TakeBackAsync(registering, revoke, letGo);

            // A late one is not waited for: it may never answer, and the person has to hear that the click is lost.
            if (!late)
            {
                await takenBack.ConfigureAwait(false);
            }
        }

        // Windows can refuse the thread for it, and then the call itself throws. In here that is a registration that
        // failed, so what it would have used is let go like after any other.
        async Task<(int Answer, uint Cookie)> registerAsync() => await register().ConfigureAwait(false);
    }

    /// <summary>
    /// Once the registration has answered, takes back the class it registered, and lets go of what it used.
    /// </summary>
    /// <remarks>
    /// Also for a registration that answers after its bound. This process can live on for as long as a person leaves
    /// a message open, and with the class registered it would get the next click, which nobody in it waits for.
    /// </remarks>
    private static async Task TakeBackAsync(Task<(int Answer, uint Cookie)> registering, Func<uint, Task> revoke, Action letGo)
    {
        try
        {
            var (answer, cookie) = await registering.ConfigureAwait(false);

            if (answer >= 0)
            {
                await revoke(cookie).ConfigureAwait(false);
            }
        }
        finally
        {
            letGo();
        }
    }

    /// <summary>
    /// The click, or <see langword="null"/> when none came within <see cref="ActivationBound"/>. The log
    /// has a line either way. Apart from <see cref="ReceiveAsync"/>, so that a test can have the wait
    /// without a class registered with COM.
    /// </summary>
    internal static async Task<ToastClick?> ClickAsync(Task<ToastClick> clicked, TimeProvider clock, ILogger logger)
    {
        try
        {
            var click = await clicked.WaitAsync(ActivationBound, clock).ConfigureAwait(false);

            ToastActivationLog.Clicked(logger, click.Action, click.Version ?? "none");
            return click;
        }
        catch (TimeoutException)
        {
            ToastActivationLog.NoClick(logger, ActivationBound.TotalSeconds);
            return null;
        }
    }

    /// <summary>Makes one COM call on a thread that joins the multithreaded apartment for it and leaves after it.</summary>
    private static Task<(int Answer, uint Cookie)> InTheApartmentAsync(Func<(int Answer, uint Cookie)> call) =>
        WindowsCallThread.RunAsync(ApartmentState.MTA, "BrowserAI toast activator", call);

    /// <summary>The activator's class object, as the <c>IUnknown</c> COM is handed. The caller owns the pointer.</summary>
    internal static nint NewFactory(TaskCompletionSource<ToastClick> clicked) =>
        Wrappers.GetOrCreateComInterfaceForObject(new ActivatorFactory(clicked), CreateComInterfaceFlags.None);

    /// <summary>Does what a click asks for.</summary>
    /// <param name="click">The click.</param>
    /// <param name="memory">Where a person's wait is kept.</param>
    /// <param name="openPage">A person's start that opens one page, by name; it answers the exit code.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> ActAsync(ToastClick? click, IUpdateToastMemory memory, Func<string, Task<int>> openPage)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(openPage);

        switch (click)
        {
            case { Action: ToastAction.UpdatePage }:
                return await openPage(UpdatePage).ConfigureAwait(false);

            case { Action: ToastAction.Changelog }:
                return await openPage(ChangelogPage).ConfigureAwait(false);

            case { Action: ToastAction.StatusPage }:
                return await openPage(StatusPage).ConfigureAwait(false);

            case { Action: ToastAction.Wait, Version: { Length: > 0 } version }:
                await memory.WaitedAsync(version).ConfigureAwait(false);
                return 0;

            default:
                return 0;
        }
    }

    /// <summary>The class object COM asks for an activator.</summary>
    /// <param name="clicked">Where the click goes.</param>
    [GeneratedComClass]
    private sealed partial class ActivatorFactory(TaskCompletionSource<ToastClick> clicked) : IClassFactory
    {
        /// <inheritdoc />
        public void CreateInstance(nint outer, in Guid interfaceId, out nint instance)
        {
            instance = 0;

            if (outer != 0)
            {
                Marshal.ThrowExceptionForHR(ToastInterop.NoAggregation);
            }

            var unknown = Wrappers.GetOrCreateComInterfaceForObject(new Activator(clicked), CreateComInterfaceFlags.None);

            try
            {
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, interfaceId, out instance));
            }
            finally
            {
                _ = Marshal.Release(unknown);
            }
        }

        /// <inheritdoc />
        public void LockServer(int lockServer)
        {
        }
    }

    /// <summary>The activator: one click, read back from its arguments.</summary>
    /// <param name="clicked">Where the click goes.</param>
    [GeneratedComClass]
    private sealed partial class Activator(TaskCompletionSource<ToastClick> clicked) : INotificationActivationCallback
    {
        /// <inheritdoc />
        public void Activate(string appUserModelId, string invokedArgs, nint data, uint count) =>
            _ = clicked.TrySetResult(UpdateToastContent.Parse(invokedArgs));
    }
}

/// <summary>The activator's records.</summary>
internal static partial class ToastActivationLog
{
    [LoggerMessage(EventId = 7121, Level = LogLevel.Information, Message = "A toast click asked for {Action} (version {Version}).")]
    public static partial void Clicked(ILogger logger, ToastAction action, string version);

    [LoggerMessage(EventId = 7122, Level = LogLevel.Warning, Message = "Started for a toast click, and no click arrived within {Seconds} s.")]
    public static partial void NoClick(ILogger logger, double seconds);

    [LoggerMessage(EventId = 7123, Level = LogLevel.Warning, Message = "The toast activator's class was not registered (HRESULT {Hresult} from CoIncrementMTAUsage or CoRegisterClassObject, or E_NOINTERFACE for a registration that gave no answer in time).")]
    public static partial void NotRegistered(ILogger logger, int hresult);
}
