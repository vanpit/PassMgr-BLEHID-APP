using Android.Content;
using PassMgr.AiShell;

namespace PassMgr.Android;

internal sealed class LmStudioApiKeyStore : IApiKeyStore
{
    private readonly ReceivedDataStore _store;

    public LmStudioApiKeyStore(Context context) =>
        _store = new ReceivedDataStore(context, "passmgr_lmstudio_api_aes", "passmgr_lmstudio_api", true);

    public string Load() => _store.Load();
    public void Save(string value) => _store.Save(value);
    public void Clear() => _store.Clear();
}
