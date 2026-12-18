namespace Removexa.Quarantine;

/// <summary>One registry value, with its type as Windows numbers it.</summary>
public sealed record RegistryValueBackup(string Name, int Kind, byte[] Data);

/// <summary>A key with everything below it.</summary>
public sealed record RegistryTree
{
    public List<RegistryValueBackup> Values { get; init; } = [];
    public List<RegistrySubtree> Keys { get; init; } = [];
}

public sealed record RegistrySubtree(string Name, RegistryTree Tree);

/// <summary>What the quarantine keeps of a registry location: a whole key, or one value.</summary>
public sealed record RegistryBackup
{
    public RegistryTree? Key { get; init; }
    public RegistryValueBackup? Value { get; init; }
}
