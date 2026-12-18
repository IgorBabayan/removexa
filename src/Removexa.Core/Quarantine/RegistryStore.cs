// Lossless backup and restoration of registry keys and values.

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Removexa.Core;

namespace Removexa.Quarantine;

public sealed class RegistryException(string message) : Exception(message);

[SupportedOSPlatform("windows")]
public static partial class RegistryStore
{
    /// <summary>Vendor keys are small. Something larger is not a leftover but a database.</summary>
    private const int MaxKeys = 50_000;

    private const int MoreData = 234;

    [LibraryImport("advapi32", EntryPoint = "RegQueryValueExW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int QueryValue(
        SafeRegistryHandle key, string? name, nint reserved, out int type, byte* data, ref int size);

    [LibraryImport("advapi32", EntryPoint = "RegSetValueExW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int SetValue(
        SafeRegistryHandle key, string? name, int reserved, int type, byte* data, int size);

    private static RegistryKey Root(RegistryPath path) => RegistryKey.OpenBaseKey(
        path.Hive == Hive.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
        path.Wow64 ? RegistryView.Registry32 : RegistryView.Registry64);

    /// <summary>The key for reading; <c>null</c> when it does not exist or cannot be read.</summary>
    public static RegistryKey? Open(RegistryPath path)
    {
        try
        {
            using var root = Root(path);
            return root.OpenSubKey(path.Key, writable: false);
        }
        catch (Exception error) when (IsRegistryError(error))
        {
            return null;
        }
    }

    public static bool Exists(RegistryPath path)
    {
        using var key = Open(path);
        return key is not null;
    }

    private static bool IsRegistryError(Exception error) => error is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or ArgumentException or ObjectDisposedException;

    private static T Guard<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception error) when (IsRegistryError(error))
        {
            throw new RegistryException(error.Message);
        }
    }

    private static RegistryKey OpenOrThrow(RegistryPath path, string key, bool writable) => Guard(() =>
    {
        using var root = Root(path);
        return root.OpenSubKey(key, writable) ?? throw new RegistryException($"{path} does not exist");
    });

    private static unsafe RegistryValueBackup ReadValue(RegistryKey key, string name)
    {
        var size = 0;
        var code = QueryValue(key.Handle, name, 0, out var type, null, ref size);
        if (code != 0)
        {
            throw new RegistryException(new Win32Exception(code).Message);
        }
        var data = new byte[size];
        fixed (byte* pointer = data)
        {
            code = QueryValue(key.Handle, name, 0, out type, pointer, ref size);
        }
        return code switch
        {
            0 => new RegistryValueBackup(name, type, data.AsSpan(0, size).ToArray()),
            // It grew in between; the next attempt has the new size.
            MoreData => ReadValue(key, name),
            _ => throw new RegistryException(new Win32Exception(code).Message),
        };
    }

    private static unsafe void WriteValue(RegistryKey key, RegistryValueBackup value)
    {
        int code;
        fixed (byte* pointer = value.Data)
        {
            code = SetValue(key.Handle, value.Name, 0, value.Kind, pointer, value.Data.Length);
        }
        if (code != 0)
        {
            throw new RegistryException(new Win32Exception(code).Message);
        }
    }

    private static RegistryTree ReadTree(RegistryKey key, ref int left)
    {
        if (--left < 0)
        {
            throw new RegistryException("the key is too large to back up");
        }
        var tree = new RegistryTree();
        foreach (var name in key.GetValueNames().Order(StringComparer.Ordinal))
        {
            tree.Values.Add(ReadValue(key, name));
        }
        foreach (var name in key.GetSubKeyNames().Order(StringComparer.Ordinal))
        {
            using var child = key.OpenSubKey(name) ?? throw new RegistryException($"{name} cannot be read");
            tree.Keys.Add(new RegistrySubtree(name, ReadTree(child, ref left)));
        }
        return tree;
    }

    private static void WriteTree(RegistryKey key, RegistryTree tree)
    {
        tree.Values.ForEach(value => WriteValue(key, value));
        foreach (var (name, child) in tree.Keys)
        {
            using var created = key.CreateSubKey(name);
            WriteTree(created, child);
        }
    }

    public static RegistryBackup Export(Location location) => Guard(() =>
    {
        switch (location)
        {
            case Location.RegistryKey key:
                {
                    using var opened = OpenOrThrow(key.Path, key.Path.Key, writable: false);
                    var left = MaxKeys;
                    return new RegistryBackup { Key = ReadTree(opened, ref left) };
                }
            case Location.RegistryValue value:
                {
                    using var opened = OpenOrThrow(value.Path, value.Path.Key, writable: false);
                    return new RegistryBackup { Value = ReadValue(opened, value.Name) };
                }
            default:
                throw new RegistryException("not a registry location");
        }
    });

    public static bool CanExport(Location location)
    {
        try
        {
            Export(location);
            return true;
        }
        catch (RegistryException)
        {
            return false;
        }
    }

    public static void Remove(Location location) => Guard(() =>
    {
        switch (location)
        {
            case Location.RegistryKey key:
                {
                    var split = key.Path.Key.LastIndexOf('\\');
                    if (split < 0)
                    {
                        throw new RegistryException("a root key cannot be removed");
                    }
                    using var parent = OpenOrThrow(key.Path, key.Path.Key[..split], writable: true);
                    parent.DeleteSubKeyTree(key.Path.Key[(split + 1)..], throwOnMissingSubKey: true);
                    return true;
                }
            case Location.RegistryValue value:
                {
                    using var opened = OpenOrThrow(value.Path, value.Path.Key, writable: true);
                    opened.DeleteValue(value.Name, throwOnMissingValue: true);
                    return true;
                }
            default:
                throw new RegistryException("not a registry location");
        }
    });

    public static void Import(Location location, RegistryBackup backup) => Guard(() =>
    {
        RegistryKey Create(RegistryPath path)
        {
            using var root = Root(path);
            return root.CreateSubKey(path.Key, writable: true);
        }

        switch (location, backup)
        {
            case (Location.RegistryKey key, { Key: { } tree }):
                {
                    using var created = Create(key.Path);
                    WriteTree(created, tree);
                    return true;
                }
            case (Location.RegistryValue value, { Value: { } stored }):
                {
                    using var created = Create(value.Path);
                    WriteValue(created, stored with { Name = value.Name });
                    return true;
                }
            default:
                throw new RegistryException("the backup does not fit the location");
        }
    });
}
