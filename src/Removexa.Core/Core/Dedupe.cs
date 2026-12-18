// Merges records that describe the same installation, using installation metadata only. Equal names never merge two
// records on their own: two versions installed side by side are two installations.

namespace Removexa.Core;

public static class Dedupe
{
    /// <summary>A fact that identifies one installation across package managers.</summary>
    private readonly record struct Identity(char Kind, string Value);

    private static List<Identity> Identities(Application app)
    {
        var keys = new List<Identity>(2);
        if (app.RegistryKey is { } key)
        {
            keys.Add(new Identity('k', key.ToLowerInvariant()));
        }
        switch (app.Method)
        {
            case UninstallMethod.Msi msi:
                keys.Add(new Identity('p', msi.ProductCode.ToLowerInvariant()));
                break;
            case UninstallMethod.Registered registered:
                keys.Add(new Identity('c', registered.Command.ToLowerInvariant()));
                break;
        }
        return keys;
    }

    /// <summary>
    /// Keeps the first record of each installation and fills its gaps from the later ones, so callers list the source
    /// that owns the removal first (a package manager before the uninstall key it created).
    /// </summary>
    public static List<Application> Merge(IReadOnlyList<Application> records)
    {
        var result = new List<Application>(records.Count);
        var byId = new Dictionary<AppId, int>(records.Count);
        var byIdentity = new Dictionary<Identity, int>();
        foreach (var app in records)
        {
            var keys = Identities(app);
            var index = -1;
            if (byId.TryGetValue(app.Id, out var known))
            {
                index = known;
            }
            else
            {
                foreach (var key in keys)
                {
                    if (byIdentity.TryGetValue(key, out known))
                    {
                        index = known;
                        break;
                    }
                }
            }
            if (index >= 0)
            {
                // Records are shared with the caller, so the merged one is a copy.
                result[index] = Absorb(result[index], app);
            }
            else
            {
                index = result.Count;
                byId[app.Id] = index;
                result.Add(app);
            }
            foreach (var key in keys)
            {
                byIdentity.TryAdd(key, index);
            }
        }
        return result;
    }

    private static Application Absorb(Application original, Application other)
    {
        var target = original.Clone();
        if (other.Source != target.Source && !target.AlsoFrom.Contains(other.Source))
        {
            target.AlsoFrom.Add(other.Source);
        }
        target.Version ??= other.Version;
        target.Publisher ??= other.Publisher;
        target.Description ??= other.Description;
        target.Icon ??= other.Icon;
        target.Size ??= other.Size;
        target.InstalledAt ??= other.InstalledAt;
        target.InstallPath ??= other.InstallPath;
        target.RegistryKey ??= other.RegistryKey;
        target.Protected ??= other.Protected;
        if (!target.Method.IsSupported)
        {
            target.Method = other.Method;
            target.NeedsElevation = other.NeedsElevation;
        }
        foreach (var entry in other.DesktopEntries)
        {
            if (!target.DesktopEntries.Contains(entry))
            {
                target.DesktopEntries.Add(entry);
            }
        }
        foreach (var name in other.Executables)
        {
            if (!target.Executables.Contains(name))
            {
                target.Executables.Add(name);
            }
        }
        return target;
    }
}
