// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Win32;

namespace BrowserAI.Tests;

/// <summary>
/// The toast activator: its class, its registration, the click it receives and what each click does.
/// </summary>
/// <remarks>
/// The registration is written under a scratch key, <c>HKCU\Software\BrowserAI.Tests\...</c>, in place
/// of <c>HKCU\Software\Classes</c>. Windows never reads that key, so no click can reach it. The click
/// is delivered in process, through the activator's class object, as COM does it. No toast is raised
/// and no class is registered with COM.
/// </remarks>
internal sealed class ToastActivationTests
{
    /// <summary>
    /// The class is derived from the application id and pinned, because another derivation would move the
    /// class of every install.
    /// </summary>
    [Test]
    public async Task TheActivatorsClassIsDerivedFromTheApplicationIdAndPinned()
    {
        var real = ToastActivatorRegistration.ClassFor("velopack.BrowserAI.app");
        var test = ToastActivatorRegistration.ClassFor("velopack.BrowserAI.app.test");

        await Assert.That(real).IsEqualTo(ToastActivatorRegistration.ClassFor("velopack.BrowserAI.app"));
        await Assert.That(test).IsNotEqualTo(real);
        await Assert.That(real).IsNotEqualTo(Guid.Empty);

        // RFC 9562's version 8 and its variant, in the places the RFC puts them.
        var text = real.ToString("D");

        await Assert.That(text[14]).IsEqualTo('8');
        await Assert.That("89ab".Contains(text[19], StringComparison.Ordinal)).IsTrue();
        await Assert.That(real.ToString("B").ToUpperInvariant()).IsEqualTo(Pinned);
    }

    /// <summary>
    /// Registering writes exactly two values for each id, and unregistering takes one id's out and leaves
    /// the other's, and leaves anything it did not write.
    /// </summary>
    [Test]
    public async Task RegistrationWritesBothValuesAndUnregistrationTakesBackOnlyItsOwn()
    {
        var path = $@"Software\BrowserAI.Tests\ToastClasses-{Guid.NewGuid():N}";

        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(path, writable: true);

            const string Real = "velopack.BrowserAI.app";
            const string Test = "velopack.BrowserAI.app.test";
            const string Executable = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe";

            ToastActivatorRegistration.Register(classes, Real, Executable);
            ToastActivatorRegistration.Register(classes, Test, @"C:\elsewhere\current\BrowserAI.exe");

            var realClass = ToastActivatorRegistration.ClassFor(Real).ToString("B").ToUpperInvariant();
            var testClass = ToastActivatorRegistration.ClassFor(Test).ToString("B").ToUpperInvariant();

            await Assert.That(Value(classes, $@"CLSID\{realClass}\LocalServer32", string.Empty)).IsEqualTo($"\"{Executable}\" -ToastActivated");
            await Assert.That(Value(classes, $@"AppUserModelId\{Real}", "CustomActivator")).IsEqualTo(realClass);
            await Assert.That(Value(classes, $@"CLSID\{testClass}\LocalServer32", string.Empty)).IsEqualTo("\"C:\\elsewhere\\current\\BrowserAI.exe\" -ToastActivated");
            await Assert.That(Value(classes, $@"AppUserModelId\{Test}", "CustomActivator")).IsEqualTo(testClass);

            // Something BrowserAI did not write, beside its own value.
            using (var id = classes.OpenSubKey($@"AppUserModelId\{Test}", writable: true)!)
            {
                id.SetValue("DisplayName", "Somebody's own");
            }

            await Assert.That(ToastActivatorRegistration.Unregister(classes, Real, Executable)).IsTrue();
            await Assert.That(ToastActivatorRegistration.Unregister(classes, Test, @"C:\elsewhere\current\BrowserAI.exe")).IsTrue();
            await Assert.That(ToastActivatorRegistration.Unregister(classes, Real, Executable)).IsTrue();

            await Assert.That(Exists(classes, $@"CLSID\{realClass}")).IsFalse();
            await Assert.That(Exists(classes, $@"AppUserModelId\{Real}")).IsFalse();
            await Assert.That(Exists(classes, $@"CLSID\{testClass}")).IsFalse();
            await Assert.That(Value(classes, $@"AppUserModelId\{Test}", "CustomActivator")).IsNull();
            await Assert.That(Value(classes, $@"AppUserModelId\{Test}", "DisplayName")).IsEqualTo("Somebody's own");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// Windows starts the class that the application id names. When another program has put its own class there, an
    /// uninstall leaves that name where it is.
    /// </summary>
    [Test]
    public async Task UnregisteringLeavesTheClassAnotherProgramNamed()
    {
        var path = $@"Software\BrowserAI.Tests\ToastClasses-{Guid.NewGuid():N}";

        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(path, writable: true);

            const string Id = "velopack.BrowserAI.app.test";
            const string Executable = @"C:\elsewhere\current\BrowserAI.exe";
            const string Theirs = "{6F2D1C1E-0F3B-4B52-9A55-2B7C3E0F9D11}";

            ToastActivatorRegistration.Register(classes, Id, Executable);

            using (var id = classes.OpenSubKey($@"AppUserModelId\{Id}", writable: true)!)
            {
                id.SetValue(ToastActivatorRegistration.CustomActivatorValue, Theirs);
            }

            await Assert.That(ToastActivatorRegistration.Unregister(classes, Id, Executable)).IsTrue();

            var ours = ToastActivatorRegistration.ClassFor(Id).ToString("B").ToUpperInvariant();

            await Assert.That(Exists(classes, $@"CLSID\{ours}")).IsFalse();
            await Assert.That(Value(classes, $@"AppUserModelId\{Id}", "CustomActivator")).IsEqualTo(Theirs);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// Two installs of one pack id share one class, which starts the program of the install that
    /// registered last. Uninstalling the other leaves it whole, and uninstalling the one it starts takes
    /// it out.
    /// </summary>
    /// <remarks>
    /// The class belongs to the application id, which an install root does not change. An uninstall that
    /// always took it out would leave the other install's toasts starting nothing.
    /// </remarks>
    [Test]
    public async Task UninstallingOneOfTwoInstallsOfOnePackLeavesTheClassToTheOther()
    {
        var path = $@"Software\BrowserAI.Tests\ToastClasses-{Guid.NewGuid():N}";

        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(path, writable: true);

            const string Id = "velopack.BrowserAI.app.test";
            const string First = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch\first\current\BrowserAI.exe";
            const string Second = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch\second\current\BrowserAI.exe";

            var activator = ToastActivatorRegistration.ClassFor(Id).ToString("B").ToUpperInvariant();

            ToastActivatorRegistration.Register(classes, Id, First);
            ToastActivatorRegistration.Register(classes, Id, Second);

            await Assert.That(Value(classes, $@"CLSID\{activator}\LocalServer32", string.Empty)).IsEqualTo($"\"{Second}\" -ToastActivated");

            // The first install goes. The class starts the second's program, so it stays.
            await Assert.That(ToastActivatorRegistration.Unregister(classes, Id, First)).IsFalse();
            await Assert.That(Value(classes, $@"CLSID\{activator}\LocalServer32", string.Empty)).IsEqualTo($"\"{Second}\" -ToastActivated");
            await Assert.That(Value(classes, $@"AppUserModelId\{Id}", "CustomActivator")).IsEqualTo(activator);

            // The second's path in another case is still the second's.
            await Assert.That(ToastActivatorRegistration.Unregister(classes, Id, Second.ToUpperInvariant())).IsTrue();
            await Assert.That(Exists(classes, $@"CLSID\{activator}")).IsFalse();
            await Assert.That(Exists(classes, $@"AppUserModelId\{Id}")).IsFalse();

            // A class that names no program belongs to nobody and goes with any install.
            ToastActivatorRegistration.Register(classes, Id, First);

            using (var server = classes.OpenSubKey($@"CLSID\{activator}\LocalServer32", writable: true)!)
            {
                server.DeleteValue(string.Empty);
            }

            await Assert.That(ToastActivatorRegistration.Unregister(classes, Id, Second)).IsTrue();
            await Assert.That(Exists(classes, $@"CLSID\{activator}")).IsFalse();
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// <i>Install now</i> and a click on the ready toast open the update page, <i>Changelog</i> opens the
    /// changelog page, <i>Wait for inactivity</i> records its version and opens nothing, and
    /// <i>Dismiss</i> and anything unknown do nothing.
    /// </summary>
    [Test]
    public async Task AClickOpensItsPageOrRemembersTheWaitAndNothingElse()
    {
        var opened = new List<string>();
        var memory = new Remembered();

        Task<int> open(string page)
        {
            opened.Add(page);
            return Task.FromResult(7);
        }

        await Assert.That(await ToastActivation.ActAsync(new ToastClick(ToastAction.UpdatePage, "1.2.0"), memory, open)).IsEqualTo(7);
        await Assert.That(await ToastActivation.ActAsync(new ToastClick(ToastAction.Changelog, "1.2.0"), memory, open)).IsEqualTo(7);
        await Assert.That(string.Join(",", opened)).IsEqualTo("update,changelog");
        await Assert.That(memory.Version).IsNull();

        await Assert.That(await ToastActivation.ActAsync(new ToastClick(ToastAction.Wait, "1.2.0"), memory, open)).IsEqualTo(0);
        await Assert.That(memory.Version).IsEqualTo("1.2.0");

        await Assert.That(await ToastActivation.ActAsync(new ToastClick(ToastAction.Dismiss, null), memory, open)).IsEqualTo(0);
        await Assert.That(await ToastActivation.ActAsync(new ToastClick(ToastAction.None, null), memory, open)).IsEqualTo(0);
        await Assert.That(await ToastActivation.ActAsync(null, memory, open)).IsEqualTo(0);
        await Assert.That(string.Join(",", opened)).IsEqualTo("update,changelog");
    }

    /// <summary>
    /// A click handed to the activator's class object, as COM does it, arrives as the click its arguments
    /// name.
    /// </summary>
    [Test]
    public async Task TheActivatorTakesAClickThroughItsOwnClassObject()
    {
        var clicked = new TaskCompletionSource<ToastClick>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wrappers = new StrategyBasedComWrappers();
        var factory = ToastActivation.NewFactory(clicked);

        try
        {
            var classObject = (IClassFactory)wrappers.GetOrCreateObjectForComInstance(factory, CreateObjectFlags.None);
            var callbackId = typeof(INotificationActivationCallback).GUID;

            classObject.CreateInstance(0, callbackId, out var instance);

            try
            {
                var callback = (INotificationActivationCallback)wrappers.GetOrCreateObjectForComInstance(instance, CreateObjectFlags.None);

                callback.Activate("velopack.BrowserAI.app", "action=wait&version=1.2.0", 0, 0);
            }
            finally
            {
                _ = Marshal.Release(instance);
            }

            // A class object asked to aggregate refuses, as COM requires.
            await Assert.That(() => classObject.CreateInstance(1, callbackId, out _)).ThrowsException();
        }
        finally
        {
            _ = Marshal.Release(factory);
        }

        await Assert.That(clicked.Task.IsCompleted).IsTrue();
        await Assert.That(await clicked.Task).IsEqualTo(new ToastClick(ToastAction.Wait, "1.2.0"));
    }

    /// <summary>
    /// A start for a click that COM never hands over ends once its bound has gone by, and the log says that
    /// no click came. A click that comes is what the wait returns.
    /// </summary>
    [Test]
    public async Task AStartWhoseClickNeverComesEndsAtItsBoundAndSaysSo()
    {
        var clock = new ManualClock();
        var never = new TaskCompletionSource<ToastClick>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var logs = new CapturingLoggerProvider();

        var logger = logs.CreateLogger("the activator");
        var waiting = ToastActivation.ClickAsync(never.Task, clock, logger);

        // The bound is armed on the clock before the call returns its task.
        clock.Advance(ToastActivation.ActivationBound - TimeSpan.FromTicks(ManualClock.OneTick));

        await Assert.That(waiting.IsCompleted).IsFalse();

        clock.Advance(TimeSpan.FromTicks(ManualClock.OneTick));

        await Assert.That(await waiting.WaitAsync(TestDefaults.InProcessHang)).IsNull();
        await Assert.That(logs.Logged("Started for a toast click, and no click arrived within")).IsTrue();

        var click = new ToastClick(ToastAction.UpdatePage, "1.2.0");

        await Assert.That(await ToastActivation.ClickAsync(Task.FromResult(click), clock, logger)).IsEqualTo(click);
        await Assert.That(logs.Logged($"A toast click asked for {ToastAction.UpdatePage} (version 1.2.0).")).IsTrue();
    }

    /// <summary>
    /// A class that Windows registers after the bound is taken back: this process would get the next click, and
    /// nobody in it waits for one. What the call uses is let go once, and only when the call has answered.
    /// </summary>
    /// <param name="answer">What the late call answers: S_OK, or a failure, which registered nothing.</param>
    /// <param name="expected">What has to be done about it, in that order.</param>
    [Test]
    [Arguments(0, "revoked 7, let go")]
    [Arguments(ToastInterop.NoInterface, "let go")]
    public async Task ARegistrationThatComesTooLateIsTakenBack(int answer, string expected)
    {
        var clock = new ManualClock();
        var registering = new TaskCompletionSource<(int Answer, uint Cookie)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource<ToastClick>(TaskCreationOptions.RunContinuationsAsynchronously);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new System.Collections.Concurrent.ConcurrentQueue<string>();

        using var logs = new CapturingLoggerProvider();

        var serving = ToastActivation.ServeAsync(
            () => registering.Task,
            cookie =>
            {
                done.Enqueue($"revoked {cookie}");
                return Task.CompletedTask;
            },
            () =>
            {
                done.Enqueue("let go");
                _ = letGo.TrySetResult();
            },
            never.Task,
            clock,
            logs.CreateLogger("the activator"));

        clock.Advance(ToastActivation.ActivationBound);

        await Assert.That(await serving.WaitAsync(TestDefaults.InProcessHang)).IsNull();
        await Assert.That(logs.Logged("The toast activator's class was not registered")).IsTrue();
        await Assert.That(done).IsEmpty().Because("the call to Windows still runs and uses them");

        registering.SetResult((answer, 7));
        await letGo.Task.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(string.Join(", ", done)).IsEqualTo(expected);
    }

    /// <summary>
    /// With a registration that answers in time, the click comes back, the class is taken back and what the call
    /// used is let go. A registration that Windows refuses has nothing to take back.
    /// </summary>
    [Test]
    public async Task ARegistrationThatAnswersInTimeIsTakenBackAfterTheClick()
    {
        var click = new ToastClick(ToastAction.UpdatePage, "1.2.0");
        var done = new List<string>();

        using var logs = new CapturingLoggerProvider();

        var logger = logs.CreateLogger("the activator");

        Task<ToastClick?> serveAsync(int answer) => ToastActivation.ServeAsync(
            () => Task.FromResult((answer, 7u)),
            cookie =>
            {
                done.Add($"revoked {cookie}");
                return Task.CompletedTask;
            },
            () => done.Add("let go"),
            Task.FromResult(click),
            TimeProvider.System,
            logger);

        await Assert.That(await serveAsync(0)).IsEqualTo(click);
        await Assert.That(string.Join(", ", done)).IsEqualTo("revoked 7, let go");

        done.Clear();

        await Assert.That(await serveAsync(ToastInterop.NoInterface)).IsNull();
        await Assert.That(string.Join(", ", done)).IsEqualTo("let go");
    }

    /// <summary>
    /// When Windows starts no thread for the registration, what it would have used is let go once, and the caller hears
    /// of the failure.
    /// </summary>
    [Test]
    public async Task ARegistrationThatCannotBeStartedLetsGoOfWhatItWouldHaveUsed()
    {
        var done = new List<string>();

        using var logs = new CapturingLoggerProvider();

        var thrown = await Assert.That(() => ToastActivation.ServeAsync(
            static () => throw new InvalidOperationException("no thread"),
            cookie =>
            {
                done.Add($"revoked {cookie}");
                return Task.CompletedTask;
            },
            () => done.Add("let go"),
            Task.FromResult(new ToastClick(ToastAction.UpdatePage, "1.2.0")),
            TimeProvider.System,
            logs.CreateLogger("the activator"))).Throws<InvalidOperationException>();

        await Assert.That(thrown!.Message).IsEqualTo("no thread");
        await Assert.That(string.Join(", ", done)).IsEqualTo("let go");
    }

    /// <summary>Only a start with the activator's argument, in any case, is COM's start for a click.</summary>
    [Test]
    public async Task OnlyComsStartForAClickIsTheActivators()
    {
        await Assert.That(ToastActivation.IsActivation(["-ToastActivated", "-Embedding"])).IsTrue();
        await Assert.That(ToastActivation.IsActivation(["-toastactivated"])).IsTrue();
        await Assert.That(ToastActivation.IsActivation(["--sessions"])).IsFalse();
        await Assert.That(ToastActivation.IsActivation(["-Embedding"])).IsFalse();
        await Assert.That(ToastActivation.IsActivation([])).IsFalse();
    }

    /// <summary>
    /// The class that <c>velopack.BrowserAI.app</c> gives, computed with a second implementation of the
    /// same derivation (Python's <c>hashlib</c> and <c>uuid</c>) and not with the code under test.
    /// </summary>
    private const string Pinned = "{61F9DAEF-5FD9-8AF7-BE69-E671E722E32A}";

    private static string? Value(RegistryKey root, string path, string name)
    {
        using var key = root.OpenSubKey(path);

        return key?.GetValue(name) as string;
    }

    private static bool Exists(RegistryKey root, string path)
    {
        using var key = root.OpenSubKey(path);

        return key is not null;
    }

    /// <summary>The user's choice to wait, kept in this process.</summary>
    private sealed class Remembered : IUpdateToastMemory
    {
        public string? Version { get; private set; }

        public Task<string?> WaitedForAsync() => Task.FromResult(Version);

        public Task WaitedAsync(string version)
        {
            Version = version;
            return Task.CompletedTask;
        }

        public Task EndedAsync(string version, IReadOnlyList<RelayReconnect> needs) => Task.CompletedTask;

        public Task<IReadOnlyList<RelayReconnect>?> EndedForAsync(string version) => Task.FromResult<IReadOnlyList<RelayReconnect>?>(null);

        public Task ForgetAsync()
        {
            Version = null;
            return Task.CompletedTask;
        }
    }
}
