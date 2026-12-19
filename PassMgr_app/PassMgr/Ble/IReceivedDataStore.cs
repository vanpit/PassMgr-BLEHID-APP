namespace PassMgr.Ble;

public interface IReceivedDataStore
{
    string Load();
    void Save(string text);
    void Clear();
}
