using System.Threading.Tasks;

namespace PassMgr.Vault;

public interface IBiometricUnlock
{
    bool IsSupported { get; }
    bool IsEnabled { get; }
    Task WaitUntilReadyAsync();
    Task EnableAsync(string masterPassword);
    Task<string> AuthenticateAsync();
    void Disable();
}
