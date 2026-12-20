using System;
using System.Text;

namespace PassMgr.AiShell;

public sealed class EotParser
{
    private readonly string _marker;
    private readonly StringBuilder _buffer = new();
    private bool _completed;

    public EotParser(string executionId)
    {
        _marker = "__PASSMGR_EOT_" + executionId + "__";
    }

    public bool TryAppend(string chunk, int maximumBytes, out string result)
    {
        result = "";
        if (_completed) return false;
        var combined = _buffer.ToString() + chunk;
        var markerIndex = combined.IndexOf(_marker, StringComparison.Ordinal);
        if (markerIndex >= 0)
        {
            _completed = true;
            result = combined[..markerIndex];
            _buffer.Clear();
            return true;
        }
        if (Encoding.UTF8.GetByteCount(combined) > maximumBytes)
        {
            var overflow = combined.AsSpan(Math.Max(0, combined.Length - maximumBytes));
            _buffer.Clear();
            _buffer.Append(overflow);
        }
        else
        {
            _buffer.Clear();
            _buffer.Append(combined);
        }
        return false;
    }

    public string CurrentText => _buffer.ToString();
}
