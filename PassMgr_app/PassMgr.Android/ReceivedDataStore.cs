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
        var encoded = preferences?.GetString("ciphertext", null);
        var ivText = preferences?.GetString("iv", null);
        if (string.IsNullOrEmpty(encoded) || string.IsNullOrEmpty(ivText)) return "";
        try
        {
            var cipher = Cipher.GetInstance("AES/GCM/NoPadding");
            cipher.Init(Javax.Crypto.CipherMode.DecryptMode, GetKey(), new GCMParameterSpec(128, Convert.FromBase64String(ivText)));
            var plain = cipher.DoFinal(Convert.FromBase64String(encoded));
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return "";
        }
    }

    public void Save(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var iv = RandomNumberGenerator.GetBytes(12);
        var cipher = Cipher.GetInstance("AES/GCM/NoPadding");
        cipher.Init(Javax.Crypto.CipherMode.EncryptMode, GetKey(), new GCMParameterSpec(128, iv));
        var ciphertext = cipher.DoFinal(bytes);
        var editor = _context.GetSharedPreferences(PreferencesName, FileCreationMode.Private)?.Edit()
            ?? throw new InvalidOperationException("Nie można otworzyć szyfrowanego magazynu odbiorczego.");
        editor.PutString("iv", Convert.ToBase64String(iv));
        editor.PutString("ciphertext", Convert.ToBase64String(ciphertext));
        if (!editor.Commit()) throw new InvalidOperationException("Nie można atomowo zapisać bufora odbiorczego.");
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
        var keyStore = KeyStore.GetInstance("AndroidKeyStore");
        keyStore.Load(null);
        if (!keyStore.ContainsAlias(KeyName))
        {
            var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore");
            generator.Init(new KeyGenParameterSpec.Builder(KeyName,
                KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
                .SetBlockModes(KeyProperties.BlockModeGcm)
                .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
                .SetKeySize(256)
                .Build());
            generator.GenerateKey();
        }
        var entry = (Java.Security.KeyStore.SecretKeyEntry)keyStore.GetEntry(KeyName, null)!;
        return entry.SecretKey;
    }
}
