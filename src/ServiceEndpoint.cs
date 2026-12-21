using System;
using Microsoft.Win32;

internal static class ServiceEndpoint
{
    private static string SettingsPath { get { return Brand.SettingsPath; } }
#if SWITCHBOX_HOSTED
    internal static readonly string HostedOrigin="https://sub2.ecanda.top";
#else
    internal static readonly string HostedOrigin=null;
#endif
    internal static string Current { get { return Brand.MemberOnly ? null : Load(); } }
    internal static string Sub2Server
    {
        get {
            using(var key=Registry.CurrentUser.OpenSubKey(SettingsPath)) {
                if(Brand.CpaOnly)return null;
                try {return key==null?HostedOrigin:Normalize(key.GetValue("Sub2ServerUrl",HostedOrigin) as string);}
                catch(ArgumentException){return null;}
            }
        }
    }
    internal static void SaveSub2(string value)
    {
        value=Normalize(value);
        using(var key=Registry.CurrentUser.CreateSubKey(SettingsPath))
            key.SetValue("Sub2ServerUrl",value,RegistryValueKind.String);
    }
    internal static bool UseSub2
    {
        get {
            if(Brand.CpaOnly||Brand.MemberOnly)return Brand.MemberOnly;
            using (var key = Registry.CurrentUser.OpenSubKey(SettingsPath))
                return key != null && Equals(key.GetValue("QuotaSource"), "Sub2");
        }
        set {
            using (var key = Registry.CurrentUser.CreateSubKey(SettingsPath))
                key.SetValue("QuotaSource", value ? "Sub2" : "CPA", RegistryValueKind.String);
        }
    }
    internal static bool Sub2CodexIsolated
    {
        get {
            using(var key=Registry.CurrentUser.OpenSubKey(SettingsPath))
                return key!=null && Equals(key.GetValue("Sub2CodexIsolated"),1);
        }
        set {
            using(var key=Registry.CurrentUser.CreateSubKey(SettingsPath))
                key.SetValue("Sub2CodexIsolated",value?1:0,RegistryValueKind.DWord);
        }
    }

    internal static bool DefaultCodexIsTeam
    {
        get {
            if(Brand.CpaOnly)return false;
            using(var key=Registry.CurrentUser.OpenSubKey(SettingsPath))
                return key!=null && Equals(key.GetValue("DefaultCodexIsTeam"),1);
        }
        set {
            using(var key=Registry.CurrentUser.CreateSubKey(SettingsPath))
                key.SetValue("DefaultCodexIsTeam",value?1:0,RegistryValueKind.DWord);
        }
    }

    internal static bool SkipCodexSwitchConfirm
    {
        get {
            using(var key=Registry.CurrentUser.OpenSubKey(SettingsPath))
                return key!=null && Equals(key.GetValue("SkipCodexSwitchConfirm"),1);
        }
        set {
            using(var key=Registry.CurrentUser.CreateSubKey(SettingsPath))
                key.SetValue("SkipCodexSwitchConfirm",value?1:0,RegistryValueKind.DWord);
        }
    }

    internal static bool UseSystemProxy
    {
        get {
            using(var key=Registry.CurrentUser.OpenSubKey(SettingsPath)) {
                if(key==null)return true;
                var val=key.GetValue("UseSystemProxy");
                return val==null || Equals(val,1);
            }
        }
        set {
            using(var key=Registry.CurrentUser.CreateSubKey(SettingsPath))
                key.SetValue("UseSystemProxy",value?1:0,RegistryValueKind.DWord);
        }
    }

    internal static System.Net.Http.HttpClientHandler CreateHttpHandler()
    {
        return new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = UseSystemProxy };
    }

    internal static string Normalize(string value)
    {
        Uri uri;
        if(!Uri.TryCreate((value??"").Trim(),UriKind.Absolute,out uri)||uri.Scheme!=Uri.UriSchemeHttps||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||uri.AbsolutePath!="/")
            throw new ArgumentException("HTTPS origin required.");
        return uri.GetLeftPart(UriPartial.Authority);
    }
    private static string Load()
    {
        using(var key=Registry.CurrentUser.OpenSubKey(SettingsPath)){
            try {return key==null?null:Normalize(key.GetValue("ServerUrl") as string);}
            catch(ArgumentException){return null;}
        }
    }
    internal static void Save(string value)
    {
        value=Normalize(value);
        using(var key=Registry.CurrentUser.CreateSubKey(SettingsPath))key.SetValue("ServerUrl",value,RegistryValueKind.String);
    }
}
