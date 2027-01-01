namespace UpdateKit;

public interface IUpdateStateStore
{
    string? Read(string key);

    /// <summary>Writes one key. A null value removes it. The store replaces its file atomically.</summary>
    void Write(string key, string? value);
}
