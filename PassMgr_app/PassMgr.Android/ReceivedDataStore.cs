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
    private readonly Context _context;
    private readonly string _keyName;
    private readonly string _preferencesName;
    private readonly bool _strict;

    public ReceivedDataStore(Context context, string keyName = "passmgr_received_data_aes",
        string preferencesName = "passmgr_received_data", bool strict = false)
    {
        _context = context;
        _keyName = keyName;
        _preferencesName = preferencesName;
        _strict = strict;
    }

    public string Load()
    {
        var preferences = _context.GetSharedPreferences(_preferencesName, FileCreationMode.Private);
        if (preferences is null)
        {
            if (_strict) throw new InvalidOperationException("Bezpieczny magazyn jest niedostępny.");
            return "";
        }
        var encoded = preferences.GetString("ciphertext", null);
        var ivText = preferences.GetString("iv", null);
        if (string.IsNullOrEmpty(encoded) && string.IsNullOrEmpty(ivText)) return "";
        if (string.IsNullOrEmpty(encoded) || string.IsNullOrEmpty(ivText))
        {
            if (_strict) throw new CryptographicException("Niekompletne dane bezpiecznego magazynu.");
            return "";
        }
        using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")
            ?? throw new CryptographicException("Brak szyfrowania AES-GCM.");
        cipher.Init(Javax.Crypto.CipherMode.DecryptMode, GetKey(create: !_strict),
            new GCMParameterSpec(128, Convert.FromBase64String(ivText)));
        var plain = cipher.DoFinal(Convert.FromBase64String(encoded))
            ?? throw new CryptographicException("Nie udało się odszyfrować bufora odbiorczego.");
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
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
            var editor = _context.GetSharedPreferences(_preferencesName, FileCreationMode.Private)?.Edit()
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
        var editor = _context.GetSharedPreferences(_preferencesName, FileCreationMode.Private)?.Edit();
        if (_strict && editor is null) throw new InvalidOperationException("Bezpieczny magazyn jest niedostępny.");
        editor?.Remove("iv");
        editor?.Remove("ciphertext");
        var success = editor?.Commit();
        if (_strict && success != true) throw new InvalidOperationException("Nie udało się usunąć zapisanego klucza API.");
    }

    private Java.Security.IKey GetKey(bool create = true)
    {
        var keyStore = KeyStore.GetInstance("AndroidKeyStore")
            ?? throw new CryptographicException("Android Keystore jest niedostępny.");
        keyStore.Load(null);
        if (!keyStore.ContainsAlias(_keyName))
        {
            if (!create) throw new CryptographicException("Brak klucza bezpiecznego magazynu.");
            var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")
                ?? throw new CryptographicException("Nie można utworzyć klucza AES.");
            generator.Init(new KeyGenParameterSpec.Builder(_keyName,
                KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
                .SetBlockModes(KeyProperties.BlockModeGcm)
                .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
                .SetKeySize(256)
                .Build());
            generator.GenerateKey();
        }
        if (keyStore.GetEntry(_keyName, null) is not Java.Security.KeyStore.SecretKeyEntry entry)
            throw new CryptographicException("Nie można odczytać klucza AES z Android Keystore.");
        return entry.SecretKey
            ?? throw new CryptographicException("Klucz AES w Android Keystore jest pusty.");
    }
}
