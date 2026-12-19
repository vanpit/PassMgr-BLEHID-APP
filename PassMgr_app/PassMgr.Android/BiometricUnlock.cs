using System;
using System.IO;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using Android.Content;
using Android.Hardware.Biometrics;
using Android.OS;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using PassMgr.Vault;

namespace PassMgr.Android;

public sealed class BiometricUnlock : IBiometricUnlock
{
    private const string Alias = "passmgr.biometric.v1";
    private const int IvLength = 12;
    private readonly MainActivity _activity;
    private readonly string _path = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "PassMgr", "biometric.dat");
    private CancellationSignal? _cancellation;
    private TaskCompletionSource<bool> _ready = NewReadySource();
    private bool _isReady;

    public BiometricUnlock(MainActivity activity) => _activity = activity;
    [SupportedOSPlatformGuard("android28.0")]
    public bool IsSupported => OperatingSystem.IsAndroidVersionAtLeast(28);
    public bool IsEnabled => File.Exists(_path);

    public async Task WaitUntilReadyAsync()
    {
        while (!_isReady) await _ready.Task;
    }

    public void SetReady(bool ready)
    {
        _isReady = ready;
        if (ready) _ready.TrySetResult(true);
        else if (_ready.Task.IsCompleted) _ready = NewReadySource();
    }

    private static TaskCompletionSource<bool> NewReadySource() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task EnableAsync(string masterPassword)
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Odblokowanie biometryczne wymaga Androida 9 lub nowszego.");
        if (IsEnabled) throw new InvalidOperationException("Biometria jest już włączona.");
        using var store = OpenStore();
        if (store.ContainsAlias(Alias)) store.DeleteEntry(Alias);
        var saved = false;
        try
        {
            using var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")
                ?? throw new InvalidOperationException("Nie można utworzyć klucza Android Keystore.");
            var builder = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
                .SetBlockModes(KeyProperties.BlockModeGcm)
                .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
                .SetKeySize(256)
                .SetUserAuthenticationRequired(true)
                .SetInvalidatedByBiometricEnrollment(true);
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
                builder.SetUserAuthenticationParameters(0, (int)KeyPropertiesAuthType.BiometricStrong);
            else
                builder.SetUserAuthenticationValidityDurationSeconds(-1);
            generator.Init(builder.Build());
            using var key = generator.GenerateKey()
                ?? throw new InvalidOperationException("Nie można utworzyć klucza Android Keystore.");
            using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")
                ?? throw new InvalidOperationException("Brak szyfrowania AES-GCM.");
            cipher.Init(Javax.Crypto.CipherMode.EncryptMode, key);
            var authenticated = await PromptAsync(cipher, "Włącz odblokowanie biometryczne");
            var plain = Encoding.UTF8.GetBytes(masterPassword);
            try
            {
                var encrypted = authenticated.DoFinal(plain)
                    ?? throw new InvalidOperationException("Nie udało się zabezpieczyć hasła.");
                var iv = authenticated.GetIV();
                if (iv is null || iv.Length != IvLength) throw new InvalidOperationException("Nieprawidłowy parametr szyfrowania.");
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        file.WriteByte(1);
                        file.Write(iv);
                        file.Write(encrypted);
                        file.Flush(true);
                    }
                    File.Move(temporary, _path, false);
                    saved = true;
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        finally
        {
            if (!saved && store.ContainsAlias(Alias)) store.DeleteEntry(Alias);
        }
    }

    public async Task<string> AuthenticateAsync()
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Odblokowanie biometryczne wymaga Androida 9 lub nowszego.");
        if (!IsEnabled) throw new InvalidOperationException("Biometria nie jest włączona.");
        var encrypted = File.ReadAllBytes(_path);
        if (encrypted.Length < 1 + IvLength + 16 || encrypted.Length > 8192 || encrypted[0] != 1)
            throw new InvalidOperationException("Nieprawidłowe dane odblokowania biometrycznego.");
        using var store = OpenStore();
        using var key = store.GetKey(Alias, null)
            ?? throw new InvalidOperationException("Brak klucza biometrycznego.");
        using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")
            ?? throw new InvalidOperationException("Brak szyfrowania AES-GCM.");
        using var parameters = new GCMParameterSpec(128, encrypted.AsSpan(1, IvLength).ToArray());
        cipher.Init(Javax.Crypto.CipherMode.DecryptMode, key, parameters);
        var authenticated = await PromptAsync(cipher, "Odblokuj sejf");
        var plain = authenticated.DoFinal(encrypted.AsSpan(1 + IvLength).ToArray())
            ?? throw new InvalidOperationException("Nie udało się odczytać hasła.");
        try { return new UTF8Encoding(false, true).GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public void Disable()
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Odblokowanie biometryczne wymaga Androida 9 lub nowszego.");
        if (File.Exists(_path)) File.Delete(_path);
        using var store = OpenStore();
        if (store.ContainsAlias(Alias)) store.DeleteEntry(Alias);
    }

    public void Cancel()
    {
        _ready.TrySetCanceled();
        _cancellation?.Cancel();
    }

    [SupportedOSPlatform("android28.0")]
    private async Task<Cipher> PromptAsync(Cipher cipher, string title)
    {
        var executor = _activity.MainExecutor ?? throw new InvalidOperationException("Brak obsługi dialogu biometrycznego.");
        using var cancellation = new CancellationSignal();
        _cancellation = cancellation;
        var completion = new TaskCompletionSource<Cipher>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var callback = new AuthenticationCallback(completion);
        using var negative = new CancelListener(cancellation, completion);
        try
        {
            var builder = new BiometricPrompt.Builder(_activity)
                .SetTitle(title)
                .SetSubtitle("Potwierdź odciskiem palca lub inną silną biometrią")
                .SetNegativeButton("Anuluj", executor, negative);
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
                builder.SetAllowedAuthenticators((int)BiometricManagerAuthenticators.BiometricStrong);
            using var prompt = builder.Build();
            using var crypto = new BiometricPrompt.CryptoObject(cipher);
            prompt.Authenticate(crypto, cancellation, executor, callback);
            return await completion.Task;
        }
        finally { _cancellation = null; }
    }

    private static KeyStore OpenStore()
    {
        var store = KeyStore.GetInstance("AndroidKeyStore")
            ?? throw new InvalidOperationException("Android Keystore jest niedostępny.");
        store.Load(null, null);
        return store;
    }

    [SupportedOSPlatform("android28.0")]
    private sealed class AuthenticationCallback(TaskCompletionSource<Cipher> completion) : BiometricPrompt.AuthenticationCallback
    {
        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult? result)
        {
            var cipher = result?.CryptoObject?.Cipher;
            if (cipher is null) completion.TrySetException(new InvalidOperationException("Brak potwierdzonej operacji szyfrowania."));
            else completion.TrySetResult(cipher);
        }

        public override void OnAuthenticationError(BiometricErrorCode errorCode, Java.Lang.ICharSequence? error)
        {
            var message = error?.ToString() ?? "Uwierzytelnianie biometryczne nie powiodło się.";
            if ((int)errorCode is 10 or 13)
                completion.TrySetException(new System.OperationCanceledException(message));
            else
                completion.TrySetException(new InvalidOperationException(message));
        }
    }

    private sealed class CancelListener(CancellationSignal cancellation, TaskCompletionSource<Cipher> completion)
        : Java.Lang.Object, IDialogInterfaceOnClickListener
    {
        public void OnClick(IDialogInterface? dialog, int which)
        {
            completion.TrySetException(new System.OperationCanceledException("Anulowano uwierzytelnianie biometryczne."));
            cancellation.Cancel();
        }
    }
}
