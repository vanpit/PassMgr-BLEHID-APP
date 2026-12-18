using System;
using System.Threading;
using System.Threading.Tasks;

namespace PassMgr.Ble;

public sealed class BleWorkerQueue
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task RunAsync(Func<CancellationToken, Task> worker, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            await worker(token);
        }
        finally
        {
            _gate.Release();
        }
    }
}
