using System.Globalization;
using FilterPhone.Core.Api;
using FilterPhone.Core.Policy;
using FilterPhone.Service.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using CoreRegistryValueKind = FilterPhone.Core.Policy.RegistryValueKind;

namespace FilterPhone.Service.Policy;

/// <summary>
/// Applies the optional Windows blocks the administrator turns on in the dashboard (Copilot, widgets,
/// lock-screen Spotlight, Start-menu web search, removable storage). Each is a standard Group Policy registry
/// value: it is set only while its toggle is on, and the original value is restored the moment it is turned
/// off or the product is removed. Nothing here is forced — every toggle is off by default and reversible.
/// </summary>
internal static class DesktopExtrasEnforcer
{
    /// <summary>
    /// Makes the registry match the dashboard's current choices. Cheap and idempotent; run each tick. Returns true when
    /// something changed.
    /// </summary>
    public static bool Apply(MachineState state, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(log);
        var changed = false;
        foreach (var (name, values) in MachinePolicies.DesktopExtras)
        {
            var wanted = Choices.Extra(name);
            foreach (var v in values)
            {
                changed |= wanted ? Set(state, v) : Restore(state, v);
            }
        }
        if (changed)
        {
            state.Save();
        }
        return changed;
    }

    /// <summary>
    /// Restores every value these toggles touched (uninstall / full cleanup). When the state file was lost there
    /// is no backup to restore from, so any value that still holds exactly what we set is deleted — the uninstall
    /// must leave none of our policies behind even then.
    /// </summary>
    public static void RemoveAll(MachineState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        foreach (var values in MachinePolicies.DesktopExtras.Values)
        {
            foreach (var v in values)
            {
                if (!Restore(state, v))
                {
                    ForceRemove(v);
                }
            }
        }
        state.DesktopExtraBackup.Clear();
    }

    /// <summary>Deletes a value we set when there is no backup, only if it still holds exactly what we wrote.</summary>
    private static void ForceRemove(PolicyValue v)
    {
        using var key = Registry.LocalMachine.OpenSubKey(v.KeyPath, writable: true);
        if (key?.GetValue(v.Name) is { } cur
            && Convert.ToString(cur, CultureInfo.InvariantCulture) == Convert.ToString(v.Value, CultureInfo.InvariantCulture))
        {
            key.DeleteValue(v.Name, throwOnMissingValue: false);
        }
    }

    private static string Id(PolicyValue v) => v.KeyPath + "|" + v.Name;

    private static bool Set(MachineState state, PolicyValue v)
    {
        using var key = Registry.LocalMachine.CreateSubKey(v.KeyPath, writable: true);
        var current = key.GetValue(v.Name);
        if (current is not null && Convert.ToString(current, CultureInfo.InvariantCulture) == Convert.ToString(v.Value, CultureInfo.InvariantCulture)
            && state.DesktopExtraBackup.ContainsKey(Id(v)))
        {
            return false;   // already set by us
        }
        if (!state.DesktopExtraBackup.ContainsKey(Id(v)))
        {
            // Our own value already there is a leftover of an earlier install: the original is "absent".
            var old = current is null ? null : Convert.ToString(current, CultureInfo.InvariantCulture);
            state.DesktopExtraBackup[Id(v)] = old == Convert.ToString(v.Value, CultureInfo.InvariantCulture) ? null : old;
        }
        Write(key, v);
        return true;
    }

    private static bool Restore(MachineState state, PolicyValue v)
    {
        if (!state.DesktopExtraBackup.Remove(Id(v), out var old))
        {
            return false;   // we never set it
        }
        using var key = Registry.LocalMachine.OpenSubKey(v.KeyPath, writable: true);
        if (key is null)
        {
            return true;
        }
        if (old is null || old == Convert.ToString(v.Value, CultureInfo.InvariantCulture))   // never restore our own value
        {
            key.DeleteValue(v.Name, throwOnMissingValue: false);
        }
        else if (v.Kind == CoreRegistryValueKind.DWord && int.TryParse(old, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
        {
            key.SetValue(v.Name, n, Microsoft.Win32.RegistryValueKind.DWord);
        }
        else
        {
            key.SetValue(v.Name, old, Microsoft.Win32.RegistryValueKind.String);
        }
        return true;
    }

    private static void Write(RegistryKey key, PolicyValue v)
    {
        if (v.Kind == CoreRegistryValueKind.DWord)
        {
            key.SetValue(v.Name, Convert.ToInt32(v.Value, CultureInfo.InvariantCulture), Microsoft.Win32.RegistryValueKind.DWord);
        }
        else
        {
            key.SetValue(v.Name, (string)v.Value, Microsoft.Win32.RegistryValueKind.String);
        }
    }
}
