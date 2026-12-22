using Microsoft.Win32;

namespace FilterPhone.Windows.Tests;

/// <summary>Keeps the values of one machine registry key and puts them back exactly; the key starts out absent.</summary>
internal sealed class RegistryBackup : IDisposable
{
    private readonly string _path;
    private readonly List<(string Name, object Value, RegistryValueKind Kind)>? _values;

    public RegistryBackup(string path)
    {
        _path = path;
        using (var key = Registry.LocalMachine.OpenSubKey(path))
        {
            _values = key?.GetValueNames().Select(n => (n, key.GetValue(n)!, key.GetValueKind(n))).ToList();
        }
        Registry.LocalMachine.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
    }

    public void Dispose()
    {
        Registry.LocalMachine.DeleteSubKeyTree(_path, throwOnMissingSubKey: false);
        if (_values is null)
        {
            return;
        }
        using var key = Registry.LocalMachine.CreateSubKey(_path, writable: true);
        foreach (var (name, value, kind) in _values)
        {
            key.SetValue(name, value, kind);
        }
    }
}
