using System;
using System.Text;

namespace PassMgr.AiShell;

public sealed class EotParser
{
    private const string MarkerPrefix = "__PASSMGR_EOT_";
    private readonly string _marker;
    private readonly StringBuilder _buffer = new();
    private bool _completed;

    public EotParser(string executionId)
    {
        _marker = MarkerPrefix + executionId + "__";
    }

    internal bool IsExpectedFrame(string frame, bool requireMarker)
    {
        // The wrappers put the execution ID at the end of one CDC frame.
        var end = frame.AsSpan().TrimEnd();
        if (end.Length >= _marker.Length)
        {
            var suffix = end[^_marker.Length..];
            if (suffix.SequenceEqual(_marker)) return true;
            if (suffix.StartsWith(MarkerPrefix, StringComparison.Ordinal) && suffix.EndsWith("__", StringComparison.Ordinal))
            {
                var id = suffix[MarkerPrefix.Length..^2];
                var validId = true;
                foreach (var character in id) validId &= Uri.IsHexDigit(character);
                if (validId) return false;
            }
        }
        return !requireMarker;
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
