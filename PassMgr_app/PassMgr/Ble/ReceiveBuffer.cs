using System;
using System.Text;

namespace PassMgr.Ble;

public sealed class ReceiveBuffer
{
    public const int MaximumBufferBytes = 256 * 1024;
    private readonly object _sync = new();
    private StringBuilder _text = new();
    private bool _overflow;

    public string Text { get { lock (_sync) return _text.ToString(); } }
    public int ByteLength { get { lock (_sync) return Encoding.UTF8.GetByteCount(_text.ToString()); } }
    public bool Overflow { get { lock (_sync) return _overflow; } }

    public ReceiveBuffer(string? initial = null)
    {
        if (!string.IsNullOrEmpty(initial))
            _text.Append(initial);
    }

    public bool TryAppend(string message)
    {
        lock (_sync)
        {
            var separator = _text.Length > 0
                && _text[^1] != '\n'
                && !message.StartsWith('\n')
                ? "\n\n"
                : _text.Length > 0 && _text[^1] != '\n' ? "\n" : "";
            var additional = separator + message;
            var nextLength = Encoding.UTF8.GetByteCount(_text.ToString()) + Encoding.UTF8.GetByteCount(additional);
            if (nextLength > MaximumBufferBytes)
            {
                _overflow = true;
                return false;
            }
            _text.Append(additional);
            return true;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _text.Clear();
            _overflow = false;
        }
    }

    public static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xffffffff;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320 : crc >> 1;
        }
        return crc ^ 0xffffffff;
    }
}
