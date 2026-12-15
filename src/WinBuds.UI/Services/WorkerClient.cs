using System.Diagnostics;
using System.IO.Pipes;
using WinBuds.Core.Ipc;

namespace WinBuds.UI.Services;

public sealed class WorkerClient : IDisposable
{
    public static WorkerClient Instance { get; } = new();

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private Task? _listenTask;
    private bool _workerLaunchAttempted;

    public IpcSnapshot Latest { get; private set; } = new();
    public bool IsWorkerConnected { get; private set; }

    public event Action<IpcSnapshot>? SnapshotReceived;

    private WorkerClient() { }

    public void Start()
    {
        if (_listenTask is not null) return;
        _listenTask = Task.Run(ListenLoopAsync);
    }

    public async Task SendCommandAsync(IpcCommand cmd)
    {
        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_pipe is { IsConnected: true })
            {
                await IpcFrameCodec.WriteFrameAsync(_pipe, cmd, _cts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Pipe loop will reconnect automatically
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ListenLoopAsync()
    {
        string pipeName = IpcFrameCodec.GetPipeName();
        int retryDelayMs = 150;

        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await client.ConnectAsync(800, _cts.Token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    client.Dispose();
                    if (!_workerLaunchAttempted)
                    {
                        _workerLaunchAttempted = true;
                        TryLaunchWorker();
                    }
                    await Task.Delay(retryDelayMs, _cts.Token).ConfigureAwait(false);
                    retryDelayMs = Math.Min(1000, retryDelayMs + 150);
                    continue;
                }

                retryDelayMs = 150;
                _pipe = client;
                IsWorkerConnected = true;

                while (!_cts.IsCancellationRequested && client.IsConnected)
                {
                    IpcSnapshot? snap = await IpcFrameCodec.ReadFrameAsync<IpcSnapshot>(client, _cts.Token).ConfigureAwait(false);
                    if (snap is null) break;
                    Latest = snap;
                    SnapshotReceived?.Invoke(snap);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Reconnect on transient pipe errors
            }
            finally
            {
                IsWorkerConnected = false;
                try { _pipe?.Dispose(); } catch { }
                _pipe = null;
            }

            try
            {
                await Task.Delay(350, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static void TryLaunchWorker()
    {
        string workerExe = Path.Combine(AppContext.BaseDirectory, "WinBuds.Worker.exe");
        if (!File.Exists(workerExe)) return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = workerExe,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore if not co-located in dev mode
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _pipe?.Dispose(); } catch { }
        _sendLock.Dispose();
        _cts.Dispose();
    }
}
