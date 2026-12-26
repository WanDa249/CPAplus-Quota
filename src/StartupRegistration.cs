using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

internal static class StartupRegistration
{
#if QUOTA_FIXTURE
    internal static readonly string RunPath=@"Software\Sub2Plus.QuotaFixture."+Environment.GetEnvironmentVariable("QUOTA_FIXTURE_ID")+@"\Run";
#else
    internal const string RunPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
#endif
    internal const string LegacyValueName="CPAplusQuotaAssistant";
    internal static readonly string ValueName=Brand.Scope+"Assistant.V2";
    private const string BackupName="PreviousStartupCommand";
    internal static string Command {get{return "\""+System.Windows.Forms.Application.ExecutablePath+"\" --background";}}
    internal static bool Enabled
    {
        get {using(var key=Registry.CurrentUser.OpenSubKey(RunPath))return key!=null&&SameCommand(key.GetValue(ValueName),Command);}
    }

    internal static void Redirect(string previous,string next)
    {
        using(var key=Registry.CurrentUser.OpenSubKey(RunPath,true)) {
            if(key!=null && SameCommand(key.GetValue(ValueName),"\""+previous+"\" --background"))
                key.SetValue(ValueName,"\""+next+"\" --background",RegistryValueKind.String);
        }
    }

    internal static void SetEnabled(bool value)
    {
        using(var key=Registry.CurrentUser.CreateSubKey(RunPath)){
            if(value)key.SetValue(ValueName,Command,RegistryValueKind.String);
            else if(SameCommand(key.GetValue(ValueName),Command))key.DeleteValue(ValueName,false);
        }
    }

    // The old Run value was shared. Require both the stored mode and the executable's own product identity.
    internal static bool Migrate()
    {
        using(var legacy=Registry.CurrentUser.OpenSubKey(Brand.LegacySettingsPath))
        using(var run=Registry.CurrentUser.OpenSubKey(RunPath,true)){
            if(legacy==null||run==null)return false;
            string mode=legacy.GetValue("QuotaSource") as string;
            if(Brand.MemberOnly ? mode!="Sub2" : mode!=null&&mode!="CPA")return false;
            string command=run.GetValue(LegacyValueName) as string;
            if(command==null){
                using(var settings=Registry.CurrentUser.OpenSubKey(Brand.SettingsPath))
                    return settings!=null&&settings.GetValue(BackupName) is string&&SameCommand(run.GetValue(ValueName),Command);
            }
            const string suffix="\" --background";
            if(String.IsNullOrEmpty(command)||!command.StartsWith("\"",StringComparison.Ordinal)||
                !command.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))return false;
            string executable=command.Substring(1,command.Length-1-suffix.Length);
            if(executable.Length<4||executable[1]!=':'||!Path.IsPathRooted(executable)||
                executable.IndexOf('"')>=0||!File.Exists(executable))return false;
            var version=FileVersionInfo.GetVersionInfo(executable);
            string product=Brand.MemberOnly?"Switchbox Quota Assistant":"CPAplus-Quota";
            if(!String.Equals(version.ProductName,product,StringComparison.Ordinal))return false;
            using(var settings=Registry.CurrentUser.CreateSubKey(Brand.SettingsPath)){
                var backup=settings.GetValue(BackupName);
                var current=run.GetValue(ValueName);
                if((backup!=null&&!SameCommand(backup,command))||(current!=null&&!SameCommand(current,Command)))return false;
                settings.SetValue(BackupName,command,RegistryValueKind.String);
                run.SetValue(ValueName,Command,RegistryValueKind.String);
                if(SameCommand(run.GetValue(LegacyValueName),command))run.DeleteValue(LegacyValueName,false);
                return true;
            }
        }
    }

    internal static bool RestoreLegacy()
    {
        using(var settings=Registry.CurrentUser.OpenSubKey(Brand.SettingsPath))
        using(var run=Registry.CurrentUser.OpenSubKey(RunPath,true)){
            if(settings==null||run==null)return false;
            var backup=settings.GetValue(BackupName) as string;
            var old=run.GetValue(LegacyValueName);
            if(backup==null||(old!=null&&!SameCommand(old,backup)))return false;
            run.SetValue(LegacyValueName,backup,RegistryValueKind.String);
            if(SameCommand(run.GetValue(ValueName),Command))run.DeleteValue(ValueName,false);
            return true;
        }
    }

    private static bool SameCommand(object value,string command)
    {
        return String.Equals(value as string,command,StringComparison.OrdinalIgnoreCase);
    }
}
