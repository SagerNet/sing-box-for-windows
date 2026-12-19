using Microsoft.UI.Dispatching;

namespace SFW;

internal static class UiDispatcher
{
    internal static bool TryPost(this DispatcherQueue queue, Action callback, DispatcherQueuePriority priority = DispatcherQueuePriority.Normal) =>
        queue.TryEnqueue(priority, () =>
        {
            try { callback(); }
            catch (Exception error) { App.HandleFatal(error); }
        });

    internal sealed class Context : DispatcherQueueSynchronizationContext
    {
        private readonly DispatcherQueue _queue;

        internal Context(DispatcherQueue queue) : base(queue) => _queue = queue;

        public override SynchronizationContext CreateCopy() => this;

        public override void Post(SendOrPostCallback d, object? state) => _queue.TryPost(() => d(state));
    }
}
