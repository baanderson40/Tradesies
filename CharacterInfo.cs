namespace Tradesies;

/// <summary>Subset of AutoRetainer's OfflineCharacterData (deserialized via IPC JSON).</summary>
public sealed class CharacterInfo
{
    public ulong CID = 0;
    public string Name = "Unknown";
    public string World = "";
    public string? WorldOverride = null;

    public string CurrentWorld => WorldOverride ?? World;
}
