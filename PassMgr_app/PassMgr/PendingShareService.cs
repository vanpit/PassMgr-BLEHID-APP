using System;
using System.Collections.Generic;

namespace PassMgr;

public sealed class PendingShareService
{
    private readonly Queue<string> _texts = new();
    public event Action? Changed;
    public bool IsReady { get; private set; }
    public bool HasPending => _texts.Count != 0;
    public string? Current => _texts.TryPeek(out var text) ? text : null;

    public void Enqueue(string text)
    {
        _texts.Enqueue(text);
        Changed?.Invoke();
    }

    public void RemoveCurrent()
    {
        if (_texts.Count == 0) return;
        _texts.Dequeue();
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_texts.Count == 0) return;
        _texts.Clear();
        Changed?.Invoke();
    }

    public void SetReady(bool ready)
    {
        if (IsReady == ready) return;
        IsReady = ready;
        Changed?.Invoke();
    }
}
