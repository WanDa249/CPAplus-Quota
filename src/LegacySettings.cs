using System;
using Microsoft.Win32;
using System.Threading;
using System.Security;

internal static class LegacySettings
{
    internal static void Import()
    {
        using (var migration = new Mutex(false, Brand.MutexName + ".Migration"))
        {
            try { migration.WaitOne(); }
            catch (AbandonedMutexException) { }
            try { ImportSettings(); }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            finally { migration.ReleaseMutex(); }
        }
    }

    private static void ImportSettings()
    {
        using (var legacy = Registry.CurrentUser.OpenSubKey(Brand.LegacySettingsPath))
        {
            if (legacy == null) return;
            var source = legacy.GetValue("QuotaSource") as string;
            var key = Brand.MemberOnly ? "Sub2ServerUrl" : "ServerUrl";
            string origin;
            try { origin = ServiceEndpoint.Normalize(legacy.GetValue(key) as string); }
            catch (ArgumentException) { return; }

            using (var destination = Registry.CurrentUser.CreateSubKey(Brand.SettingsPath))
            {
                if (destination.GetValue("LegacyImported") != null || destination.GetValue(key) != null) return;
                bool ownsPreferences = Brand.MemberOnly ? source == "Sub2" : source == null || source == "CPA";
                if (ownsPreferences)
                {
                    foreach (var name in new[] { "DisplayMode", "EdgeAutoHide", "UseSystemProxy" })
                    {
                        var value = legacy.GetValue(name);
                        if (value is int && destination.GetValue(name) == null)
                            destination.SetValue(name, value, RegistryValueKind.DWord);
                    }
                    if (Brand.MemberOnly)
                    {
                        foreach (var name in new[] { "Sub2CodexIsolated", "DefaultCodexIsTeam", "SkipCodexSwitchConfirm" })
                        {
                            var value = legacy.GetValue(name);
                            if (value is int && destination.GetValue(name) == null)
                                destination.SetValue(name, value, RegistryValueKind.DWord);
                        }
                    }
                }
                destination.SetValue(key, origin, RegistryValueKind.String);
                destination.SetValue("LegacyImported", 1, RegistryValueKind.DWord);
            }
        }
    }
}
