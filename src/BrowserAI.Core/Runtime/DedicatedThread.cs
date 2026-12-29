// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>
/// A thread of its own that runs the work it is handed, one item at a time and in order, for
/// callers that await it.
/// </summary>
/// <remarks>
/// <para>
/// For the calls Windows offers only synchronously: the relay's standard output, walks over many
/// files, each session store's statements. The thread that waits in such a call is this one and
/// never a pool worker.
/// </para>
/// <para>
/// An item handed over from this thread runs at once, inline: queued behind the item that is
/// running, it would wait for itself.
/// </para>
/// </remarks>
internal sealed class DedicatedThread : IDisposable
{
    private readonly Queue<Item> _items = new();
    private readonly object _gate = new();
    private readonly Thread _thread;
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _completed;

    /// <summary>Starts the thread, which waits for its first item. A dump and a debugger show <paramref name="name"/>.</summary>
    public DedicatedThread(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = name,
        };

        _thread.Start();
    }

    /// <summary>Whether the calling code runs on this thread.</summary>
    public bool IsCurrent => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    /// <summary>Completes once the thread has run its last item and ended.</summary>
    public Task Ended => _ended.Task;

    /// <summary>Runs <paramref name="work"/> on this thread, after every item handed over before it.</summary>
    /// <exception cref="ObjectDisposedException">The thread was told to end.</exception>
    public Task<T> RunAsync<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (IsCurrent)
        {
            return Inline(work);
        }

        var item = new Item<T>(work);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_completed, this);
            _items.Enqueue(item);
            Monitor.Pulse(_gate);
        }

        return item.Completion;
    }

    /// <summary>Runs <paramref name="work"/> on this thread, after every item handed over before it.</summary>
    /// <exception cref="ObjectDisposedException">The thread was told to end.</exception>
    public Task RunAsync(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);

        return RunAsync(() =>
        {
            work();
            return true;
        });
    }

    /// <summary>Takes no more work: the thread runs what it holds and then ends. Calling it again does nothing.</summary>
    public void Complete()
    {
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            _items.Enqueue(Item.End);
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>The same as <see cref="Complete"/>.</summary>
    public void Dispose() => Complete();

    private static Task<T> Inline<T>(Func<T> work)
    {
        try
        {
            return Task.FromResult(work());
        }
#pragma warning disable CA1031 // The item's boundary: the failure goes to its caller, who awaits it.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return Task.FromException<T>(failure);
        }
    }

    /// <summary>The thread: each item in turn, until the end is handed over.</summary>
    private void Run()
    {
        while (true)
        {
            Item item;

            lock (_gate)
            {
                while (_items.Count is 0)
                {
#pragma warning disable RS0030 // A thread of its own waits for its next item, never a pool worker.
                    _ = Monitor.Wait(_gate);
#pragma warning restore RS0030
                }

                item = _items.Dequeue();
            }

            if (ReferenceEquals(item, Item.End))
            {
                break;
            }

            item.Run();
        }

        _ = _ended.TrySetResult();
    }

    /// <summary>One item of work.</summary>
    private abstract class Item
    {
        /// <summary>The item that tells the thread to end.</summary>
        public static readonly Item End = new EndItem();

        public abstract void Run();

        private sealed class EndItem : Item
        {
            public override void Run()
            {
            }
        }
    }

    /// <summary>One item, and the task its caller awaits. Continuations run off this thread.</summary>
    private sealed class Item<T>(Func<T> work) : Item
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Completion => _completion.Task;

        public override void Run()
        {
            try
            {
                _ = _completion.TrySetResult(work());
            }
#pragma warning disable CA1031 // The item's boundary: the failure goes to its caller, who awaits it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = _completion.TrySetException(failure);
            }
        }
    }
}
