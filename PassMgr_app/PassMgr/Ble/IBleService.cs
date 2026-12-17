using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PassMgr.Ble;

public interface IBleService
{
    event Action<string, bool>? StateChanged;
    string Status { get; }
    bool IsConnected { get; }
    Task<string> TypeAsync(string username, string password, bool passwordOnly = false);
    string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps);
    Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps);
    Task CancelTypingAsync();
}
