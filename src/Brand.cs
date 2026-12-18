using System;
using System.IO;

internal static class Brand
{
#if SWITCHBOX_BRAND
    internal const string Id = "SwitchboxQuota";
    internal const string Name = "Switchbox";
    internal static readonly bool MemberOnly = true;
#else
    internal const string Id = "CPAplusQuota";
    internal const string Name = "CPAplus";
    internal static readonly bool MemberOnly = false;
#endif
#if CPA_BRAND
    internal static readonly bool CpaOnly = true;
#else
    internal static readonly bool CpaOnly = false;
#endif
#if QUOTA_FIXTURE
    internal static readonly string Scope = Id + ".Fixture." + Guid.Parse(Environment.GetEnvironmentVariable("QUOTA_FIXTURE_ID")).ToString("N");
#else
    internal const string Scope = Id;
#endif
    internal static string LegacySettingsPath
    {
        get {
#if QUOTA_FIXTURE
            return @"Software\" + Scope + ".Legacy";
#else
            return @"Software\CPAplusQuota";
#endif
        }
    }
    internal static string Credential(string target)
    {
#if QUOTA_FIXTURE
        return Scope + "/" + target;
#else
        return target;
#endif
    }
    internal const string Title = Name + " 额度助手";
    internal const string QuotaTitle = Name + " 额度";
    internal static string SettingsPath { get { return @"Software\" + Scope + ".Settings"; } }
    internal static string WindowTitle { get { return Scope + ".UIHost.20261019"; } }
    internal static string MutexName { get { return @"Local\" + Scope + ".UI.20261019"; } }
    internal static string Message(string suffix) { return Scope + ".UI." + suffix; }
    internal static string LocalData { get {
#if QUOTA_FIXTURE
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Scope);
#else
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Scope);
#endif
     } }
}
