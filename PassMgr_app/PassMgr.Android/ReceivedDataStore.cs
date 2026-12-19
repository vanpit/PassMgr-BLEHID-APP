using System;
using System.Security.Cryptography;
using System.Text;
using Android.Content;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using PassMgr.Ble;

namespace PassMgr.Android;

internal sealed class ReceivedDataStore : IReceivedDataStore
{
    private const string KeyName = "passmgr_received_data_aes";
    private const string PreferencesName = "passmgr_received_data";
    private readonly Context _context;

    public ReceivedDataStore(Context context) => _context = context;

    public string Load()
    {
        var preferences = _context.GetSharedPreferences(PreferencesName, FileCreationMode.Private);
        if (preferences is null) return "";
        var encoded = preferences.GetString("ciphertext", null);
        var ivText = preferences.GetString("iv", null);
        if (string.IsNullOrEmpty(encoded) || string.IsNullOrEmpty(ivText)) return "";
        var cipher = Cipher.GetInstance("AES/GCM/NoPadding")
            ?? throw new CryptographicException("Brak szyfrowania AES-GCM.");
        cipher.Init(Javax.Crypto.CipherMode.DecryptMode, GetKey(),
            new GCMParameterSpec(128, Convert.FromBase64String(ivText)));
        var plain = cipher.DoFinal(Convert.FromBase64String(encoded))
            ?? throw new CryptographicException("Nie udało się odszyfrować bufora odbiorczego.");
        return Encoding.UTF8.GetString(plain);
    }

    public void Save(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        try
        {
            using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")
                ?? throw new InvalidOperationException("Brak szyfrowania AES-GCM.");
            cipher.Init(Javax.Crypto.CipherMode.EncryptMode, GetKey());
            var iv = cipher.GetIV();
            if (iv is null || iv.Length != 12)
                throw new InvalidOperationException("Nieprawidłowy parametr szyfrowania.");
            var ciphertext = cipher.DoFinal(bytes)
                ?? throw new InvalidOperationException("Nie udało się zabezpieczyć bufora odbiorczego.");
            var editor = _context.GetSharedPreferences(PreferencesName, FileCreationMode.Private)?.Edit()
                ?? throw new InvalidOperationException("Nie można otworzyć szyfrowanego magazynu odbiorczego.");
            editor.PutString("iv", Convert.ToBase64String(iv));
            editor.PutString("ciphertext", Convert.ToBase64String(ciphertext));
            if (!editor.Commit()) throw new InvalidOperationException("Nie można atomowo zapisać bufora odbiorczego.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public void Clear()
    {
        var editor = _context.GetSharedPreferences(PreferencesName, FileCreationMode.Private)?.Edit();
        editor?.Remove("iv");
        editor?.Remove("ciphertext");
        editor?.Commit();
    }

    private Java.Security.IKey GetKey()
    {
        var keyStore = KeyStore.GetInstance("AndroidKeyStore")
            ?? throw new CryptographicException("Android Keystore jest niedostępny.");
        keyStore.Load(null);
        if (!keyStore.ContainsAlias(KeyName))
        {
            var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")
                ?? throw new CryptographicException("Nie można utworzyć klucza AES.");
            generator.Init(new KeyGenParameterSpec.Builder(KeyName,
                KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
                .SetBlockModes(KeyProperties.BlockModeGcm)
                .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
                .SetKeySize(256)
                .Build());
            generator.GenerateKey();
        }
        if (keyStore.GetEntry(KeyName, null) is not Java.Security.KeyStore.SecretKeyEntry entry)
            throw new CryptographicException("Nie można odczytać klucza AES z Android Keystore.");
        return entry.SecretKey
            ?? throw new CryptographicException("Klucz AES w Android Keystore jest pusty.");
    }
}
