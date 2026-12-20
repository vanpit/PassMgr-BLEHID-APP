namespace PassMgr.AiShell;

public interface IApiKeyStore
{
    string Load();
    void Save(string value);
    void Clear();
}
