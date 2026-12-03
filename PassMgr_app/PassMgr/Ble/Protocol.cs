using System;
using System.Linq;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace PassMgr.Ble;

public static class Protocol
{
    public static byte[] TypeCommand(uint id, string username, string password, int mtu, bool passwordOnly = false)
    {
        if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        if (!passwordOnly && (username.Length > 96 || username.Any(c => c < 0x20 || c > 0x7e)))
            throw new ArgumentException("Użytkownik musi zawierać maksymalnie 96 znaków ASCII (spacje i znaki drukowalne).");
        if (password.Length > 256 || password.Any(c => c < 0x20 || c > 0x7e))
            throw new ArgumentException("Hasło musi zawierać maksymalnie 256 znaków ASCII (spacje i znaki drukowalne).");

        var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var bytes = passwordOnly
            ? JsonSerializer.SerializeToUtf8Bytes(new
            {
                v = 1, id, op = "type", password,
                sequence = new object[] { new { field = "password" } }
            }, options)
            : JsonSerializer.SerializeToUtf8Bytes(new
            {
                v = 1, id, op = "type", username, password,
                sequence = new object[] { new { field = "username" }, new { key = "TAB" }, new { field = "password" }, new { key = "ENTER" } }
            }, options);
        if (bytes.Length > 480 || bytes.Length > mtu - 3)
            throw new ArgumentException("Polecenie jest zbyt długie dla połączenia BLE. Skróć dane i spróbuj ponownie.");
        return bytes;
    }
}
