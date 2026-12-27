using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed partial class CodexConnection
{
    private const string FastMarker="# CPA fast: ";
    internal bool Fast { get; private set; }
    public sealed class SpeedTier
    {
        public string id {get;set;}
        public string name {get;set;}
        public string description {get;set;}
    }

    private static bool HasPriority(Dictionary<string,object> entry)
    {
        object tiers;
        if(!entry.TryGetValue("service_tiers",out tiers) || tiers==null)return false;
        var list=tiers as SpeedTier[] ?? new JavaScriptSerializer().ConvertToType<SpeedTier[]>(tiers);
        return list!=null && list.Any(t=>t!=null && t.id=="priority");
    }

    private static string SectionSetting(string toml,string section,string key)
    {
        var header=Regex.Match(toml,@"(?m)^[ \t]*\[\s*"+section+@"\s*\][ \t]*(?:#.*)?\r?$");
        return header.Success ? CodexDefaultProfile.RootSetting(toml.Substring(header.Index+header.Length),key)
            : CodexDefaultProfile.RootSetting(toml,section+"."+key);
    }
    private static bool FastDisabled(string toml)
    {
        return SectionSetting(toml,"features","fast_mode")=="false";
    }

    internal static string MotionHint(string toml,bool animations)
    {
        string pref=SectionSetting(toml,"desktop","reduced-motion-preference");
        string system=animations?"Windows 动画已开启":"Windows 动画已关闭";
        string codex=pref=="on"?"已开启":pref=="off"?"已关闭":pref=="system"?"跟随系统":"未显式设置";
        return system+" · Codex 减少动态效果："+codex+"。\n若滑块无动效，在 Codex 设置 → 外观中将 Reduce motion 设为关闭。";
    }

    internal sealed class SpeedView
    {
        internal string Model, Profile, Message;
        internal bool Enabled, Supported;
    }

    internal SpeedView ReadSpeed()
    {
        var view=new SpeedView {Message="切换至 CPA Codex 后可设置速度。"};
        if(!Brand.CpaOnly || !IsActiveCatalog())return view;
        view.Profile=File.ReadAllText(Path.Combine(home,"config.toml"));
        view.Model=CodexDefaultProfile.RootSetting(view.Profile,"model");
        view.Enabled=CodexDefaultProfile.RootSetting(view.Profile,"service_tier")=="priority";
        Dictionary<string,object> entry;
        if(FastDisabled(view.Profile))view.Message="Codex 配置已禁用 fast_mode。";
        else if(view.Model==null || !LoadOfficialCatalogIndex(catalog).TryGetValue(view.Model,out entry) ||
            !Equals(entry["slug"],view.Model) || !HasPriority(entry))
            view.Message="当前模型未声明 priority，暂不能开启。";
        else {
            view.Supported=true;
            view.Message=view.Model+" · "+(view.Enabled?"已选择快速档":"标准速度");
        }
        return view;
    }

    internal void SetSpeed(SpeedView previous,bool enable)
    {
        var view=ReadSpeed();
        if(previous==null || view.Profile==null || previous.Profile!=view.Profile || (enable && !view.Supported))
            throw new CodexSetupException("模型或配置已变更，请重新检查后再试。");
        string path=Path.Combine(home,"config.toml"),saved=SavedProfile();
        string next=Regex.Replace(saved,@"(?m)^# CPA fast: [^\r\n]+\r?\n?","");
        if(enable)next+=FastMarker+view.Model+"\n";
        string active=CodexDefaultProfile.WithSpeed(view.Profile,enable);
        if(saved.Length==0 || File.ReadAllText(path)!=view.Profile)
            throw new CodexSetupException("配置已变更，未保存速度。");
        WriteAtomically(path,active);
        try { WriteAtomically(config,next); }
        catch {
            if(File.ReadAllText(path)==active)WriteAtomically(path,view.Profile);
            throw;
        }
    }
}
