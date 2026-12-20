using Microsoft.UI.Dispatching;
using SagerNet;

namespace SFW.Services;

internal sealed class CommandSubscription(RuntimeController runtime, int command) : IDisposable
{
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
    private Handler? _handler;

    public event Action<ConnectionEvents>? ConnectionEvents;
    public event Action<OutboundGroupItem[]>? Outbounds;
    public event Action<string>? Error;

    public async void Restart()
    {
        Dispose();
        if (runtime.Client == null) return;
        var handler = new Handler(this);
        _handler = handler;
        try
        {
            await handler.OpenAsync(runtime.NewCommandClient(handler, [command]));
        }
        catch (Exception error)
        {
            Failed(handler, error.Message);
        }
    }

    private void Failed(Handler handler, string message)
    {
        if (_handler != handler) return;
        Dispose();
        Error?.Invoke(message);
    }

    public void Dispose()
    {
        _handler?.Close();
        _handler = null;
    }

    private sealed class Handler(CommandSubscription owner) : ICommandClientHandler
    {
        private CommandClient? _client;

        public Task OpenAsync(CommandClient client)
        {
            _client = client;
            return Task.Run(client.Connect);
        }

        public void Close()
        {
            _client?.Disconnect();
            _client?.Dispose();
            _client = null;
        }

        public void WriteConnectionEvents(ConnectionEvents? events)
        {
            if (events == null) return;
            if (!owner._queue.TryPost(() =>
            {
                using (events)
                {
                    if (owner._handler == this) owner.ConnectionEvents?.Invoke(events);
                }
            })) events.Dispose();
        }

        public void WriteOutbounds(OutboundGroupItem[] items) => owner._queue.TryPost(() =>
        {
            if (owner._handler == this) owner.Outbounds?.Invoke(items);
        });

        public void Connected() { }
        public void Disconnected(string message) => owner._queue.TryPost(() => owner.Failed(this, message));
        public void SetDefaultLogLevel(int level) { }
        public void ClearLogs() { }
        public void WriteLogs(LogEntry[] messages) { }
        public void WriteStatus(StatusMessage message) { }
        public void WriteGroups(OutboundGroup[] groups) { }
        public void InitializeClashMode(string[] modes, string current) { }
        public void UpdateClashMode(string mode) { }
    }
}
