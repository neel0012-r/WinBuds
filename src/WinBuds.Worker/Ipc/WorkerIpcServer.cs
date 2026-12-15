using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Channels;
using WinBuds.Core.Ipc;

namespace WinBuds.Worker.Ipc;

internal sealed class WorkerIpcServer : IDisposable
{
    private readonly string _pipeName;
    private readonly Func<IpcSnapshot> _snapshotProvider;
    private readonly Action<IpcCommand> _commandHandler;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<ClientSession> _clients = [];
    private readonly object _clientsLock = new();

    private sealed class ClientSession
    {
        public required NamedPipeServerStream Pipe { get; init; }
        public Channel<IpcSnapshot> Outbox { get; } = Channel.CreateBounded<IpcSnapshot>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public WorkerIpcServer(Func<IpcSnapshot> snapshotProvider, Action<IpcCommand> commandHandler, string? pipeName = null)
    {
        _pipeName = pipeName ?? IpcFrameCodec.GetPipeName();
        _snapshotProvider = snapshotProvider;
        _commandHandler = commandHandler;
    }

    public void Start()
    {
        _ = Task.Run(AcceptLoopAsync);
    }

    public void BroadcastSnapshot(IpcSnapshot snapshot)
    {
        ClientSession[] targets;
        lock (_clientsLock)
        {
            targets = [.. _clients];
        }

        foreach (ClientSession client in targets)
        {
            if (!client.Pipe.IsConnected)
            {
                RemoveClient(client);
                continue;
            }
            client.Outbox.Writer.TryWrite(snapshot);
        }
    }

    private async Task WriterLoopAsync(ClientSession session)
    {
        try
        {
            await foreach (IpcSnapshot snapshot in session.Outbox.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                if (!session.Pipe.IsConnected) break;
                using var writeTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                writeTimeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
                await IpcFrameCodec.WriteFrameAsync(session.Pipe, snapshot, writeTimeoutCts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Hung or disconnected UI client: drop cleanly without blocking Bluetooth worker.
        }
        finally
        {
            RemoveClient(session);
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreateSecurePipe();
                await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                var session = new ClientSession { Pipe = pipe };
                lock (_clientsLock)
                {
                    _clients.Add(session);
                }

                session.Outbox.Writer.TryWrite(_snapshotProvider());
                _ = WriterLoopAsync(session);
                _ = HandleClientAsync(session);
                pipe = null;
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch
            {
                pipe?.Dispose();
                try { await Task.Delay(100, _cts.Token).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task HandleClientAsync(ClientSession session)
    {
        try
        {
            while (!_cts.IsCancellationRequested && session.Pipe.IsConnected)
            {
                IpcCommand? cmd = await IpcFrameCodec.ReadFrameAsync<IpcCommand>(session.Pipe, _cts.Token).ConfigureAwait(false);
                if (cmd is null) break;
                _commandHandler(cmd);
            }
        }
        catch
        {
            // Client disconnected
        }
        finally
        {
            RemoveClient(session);
        }
    }

    private void RemoveClient(ClientSession session)
    {
        lock (_clientsLock)
        {
            _clients.Remove(session);
        }
        session.Outbox.Writer.TryComplete();
        try { session.Pipe.Dispose(); } catch { }
    }

    private NamedPipeServerStream CreateSecurePipe()
    {
        var security = new PipeSecurity();
        SecurityIdentifier? userSid = WindowsIdentity.GetCurrent().User;
        if (userSid is not null)
        {
            security.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            8,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            0,
            security);
    }

    public void Dispose()
    {
        _cts.Cancel();
        ClientSession[] all;
        lock (_clientsLock)
        {
            all = [.. _clients];
            _clients.Clear();
        }
        foreach (ClientSession s in all)
        {
            s.Outbox.Writer.TryComplete();
            try { s.Pipe.Dispose(); } catch { }
        }
        _cts.Dispose();
    }
}
