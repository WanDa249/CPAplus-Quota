using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

internal sealed partial class CodexConnection
{
    public sealed class Level { public string effort {get;set;} public string description {get;set;} }
    private static readonly string[] Efforts = {"none","minimal","low","medium","high","xhigh","max","ultra","persistent"};
    private const string CatalogMarker = "# CPA catalog v2 · ";
    internal string Effort {get;private set;}
    internal string CatalogSource {get;private set;}
    internal string Summary {get;private set;}
    internal bool Changed {get;private set;}
    private string selectedModel, originalProfile;

    // Exact IDs observed in the Codex 0.180 catalog. Never infer a higher tier from a version prefix.
    private static string KnownMaximum(string slug)
    {
        switch(slug) {
            case "gpt-6.3-astra": return "persistent";
            case "gpt-6.2-astra": case "gpt-6.2-sol": case "gpt-6.1-terra": case "gpt-6.1-sol":
            case "gpt-6-astra": case "gpt-6-sol": case "gpt-5.6-sol": case "gpt-5.6-terra": return "ultra";
            case "gpt-6-luna": case "gpt-5.6-luna": return "max";
            default: return null;
        }
    }

    private static string MergeCapabilities(OpenAIModel item, Dictionary<string,object> entry,
        Dictionary<string,object> cache, JavaScriptSerializer serializer)
    {
        string slug=item.id.Trim();
        string max=KnownMaximum(slug);
        if (max!=null && (cache==null || !cache.ContainsKey("use_responses_lite")))entry["use_responses_lite"]=true;
        if (cache==null && max!=null) {
            bool modern=slug.StartsWith("gpt-6",StringComparison.Ordinal);
            entry["context_window"]=slug=="gpt-6.2-sol" || slug.StartsWith("gpt-6.1-",StringComparison.Ordinal) ? 500000 : 272000;
            entry["max_context_window"]=872000;
            bool defaultLow=(modern && slug!="gpt-6-sol" && slug!="gpt-6-luna") || slug=="gpt-5.6-sol";
            entry["default_reasoning_level"]=defaultLow?"low":"medium";
            entry["default_reasoning_summary"]="none";
            entry["shell_type"]="unified_exec";
            entry["multi_agent_version"]=slug=="gpt-5.6-luna"?"v1":"v2";
            entry["supports_reasoning_effort_updates"]=modern;
            if(modern && max!="max" && slug!="gpt-6-sol")entry["multi_agent_reasoning_effort"]="xhigh";
        }
        string source;
        Level[] levels = item.supported_reasoning_levels;
        if (levels != null) source = "服务端";
        else if (cache != null && cache.ContainsKey("supported_reasoning_levels")) {
            levels = serializer.ConvertToType<Level[]>(cache["supported_reasoning_levels"]);
            source = "官方缓存";
        } else {
            source = max == null ? "兼容配置" : "内置能力表";
            levels = Efforts.Skip(2).Take(Array.IndexOf(Efforts,max ?? "xhigh")-1)
                .Select(x=>new Level {effort=x,description=x}).ToArray();
        }
        if(levels==null || levels.Length==0 || levels.Any(l=>l==null || !Efforts.Contains(l.effort)))
            throw new CodexSetupException("模型思考等级无效，未更新本地目录。");
        foreach(var l in levels) if(String.IsNullOrWhiteSpace(l.description))l.description=l.effort;
        entry["supported_reasoning_levels"]=levels;
        if(entry.ContainsKey("multi_agent_reasoning_effort") && !levels.Any(l=>l.effort==entry["multi_agent_reasoning_effort"] as string))
            entry.Remove("multi_agent_reasoning_effort");
        string preferred=item.default_reasoning_level ?? entry["default_reasoning_level"] as string;
        entry["default_reasoning_level"]=levels.Any(l=>l.effort==preferred)?preferred:levels[0].effort;
        int? window=item.context_window ?? item.context_length;
        if(window.HasValue) {
            entry["context_window"]=window.Value;
            entry["max_context_window"]=item.max_context_window ?? window.Value;
        } else if(item.max_context_window.HasValue)entry["max_context_window"]=item.max_context_window.Value;
        if(item.use_responses_lite.HasValue)entry["use_responses_lite"]=item.use_responses_lite.Value;
        if(item.supports_reasoning_effort_updates.HasValue)entry["supports_reasoning_effort_updates"]=item.supports_reasoning_effort_updates.Value;
        if(entry.ContainsKey("max_context_window") && Convert.ToInt64(entry["max_context_window"])<Convert.ToInt64(entry["context_window"]))
            throw new CodexSetupException("模型最大上下文窗口无效，未更新本地目录。");
        if(Convert.ToInt64(entry["context_window"])<=0)throw new CodexSetupException("模型上下文窗口无效，未更新本地目录。");
        if(item.supports_parallel_tool_calls.HasValue)entry["supports_parallel_tool_calls"]=item.supports_parallel_tool_calls.Value;
        if(item.supports_reasoning_summaries.HasValue)entry["supports_reasoning_summaries"]=item.supports_reasoning_summaries.Value;
        if(item.support_verbosity.HasValue)entry["support_verbosity"]=item.support_verbosity.Value;
        if(item.service_tiers!=null)entry["service_tiers"]=item.service_tiers;
        if(item.additional_speed_tiers!=null)entry["additional_speed_tiers"]=item.additional_speed_tiers;
        if(item.experimental_supported_tools!=null)entry["experimental_supported_tools"]=item.experimental_supported_tools;
        return source;
    }

    internal sealed class Selection
    {
        internal string Model, Effort, Maximum;
        internal bool SupportsFast;
        internal readonly Dictionary<string,string> Sources=new Dictionary<string,string>();
        internal string Choose(List<Dictionary<string,object>> items,string first)
        {
            var entry=items.FirstOrDefault(x=>Equals(x["slug"],Model)) ?? items.First(x=>Equals(x["slug"],first));
            Model=(string)entry["slug"];
            SupportsFast=HasPriority(entry);
            var levels=(Level[])entry["supported_reasoning_levels"];
            if(!levels.Any(l=>l.effort==Effort))Effort=(string)entry["default_reasoning_level"];
            Maximum=levels.OrderByDescending(l=>Array.IndexOf(Efforts,l.effort)).First().effort;
            return Model;
        }
    }

    private bool OwnProfile(string toml)
    {
        return CpaRoutes.Owns(origin,CodexDefaultProfile.RootSetting(toml,"openai_base_url")) &&
            String.Equals(CodexDefaultProfile.RootSetting(toml,"model_catalog_json"),catalog,StringComparison.OrdinalIgnoreCase);
    }

    private string SavedProfile()
    {
        if(!File.Exists(config))return "";
        string saved=File.ReadAllText(config);
        return saved.StartsWith(Owner+"\n",StringComparison.Ordinal) && saved.Contains("\nname = \"CPAplus\"\nbase_url = \""+origin+"/v1\"") ? saved : "";
    }

    private void BuildCatalog(string json,out string model,out string result)
    {
        string cache=Path.Combine(home,"models_cache.json");
        string path=Path.Combine(home,"config.toml");
        string current=File.Exists(path)?File.ReadAllText(path):"";
        string saved=SavedProfile();
        string currentModel=CodexDefaultProfile.RootSetting(current,"model");
        string currentEffort=CodexDefaultProfile.RootSetting(current,"model_reasoning_effort");
        bool useCurrent=OwnProfile(current) || saved.Length==0 || !String.IsNullOrEmpty(currentModel);
        var selection=new Selection {
            Model=useCurrent ? (!String.IsNullOrEmpty(currentModel)?currentModel:CodexDefaultProfile.RootSetting(saved,"model")) : CodexDefaultProfile.RootSetting(saved,"model"),
            Effort=useCurrent ? (!String.IsNullOrEmpty(currentEffort)?currentEffort:CodexDefaultProfile.RootSetting(saved,"model_reasoning_effort")) : CodexDefaultProfile.RootSetting(saved,"model_reasoning_effort")
        };
        NormalizeCatalog(json,cache,out model,out result,selection);
        selectedModel=model;
        originalProfile=current;
        Fast=selection.SupportsFast && saved.EndsWith(FastMarker+model+"\n",StringComparison.Ordinal)
            && !FastDisabled(current) && (!OwnProfile(current) || CodexDefaultProfile.RootSetting(current,"service_tier")=="priority");
        Effort=selection.Effort;
        CatalogSource=selection.Sources[model];
        if(CatalogSource!="官方缓存" && saved.Contains(CatalogMarker+"官方缓存") &&
            CatalogSource!="服务端" && File.Exists(cache) && LoadOfficialCatalogIndex(cache).Count==0)
            throw new CodexSetupException("官方缓存读取失败，保留上一次模型目录。");
        Summary=CatalogSource+" · 最高 "+selection.Maximum+"\n"+model+" · 当前配置 "+Effort;
    }

    internal bool IsActiveCatalog()
    {
        string path=Path.Combine(home,"config.toml");
        if(!File.Exists(catalog) || !File.Exists(config) || !File.Exists(path) ||
            (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 || !OwnProfile(File.ReadAllText(path)))return false;
        CheckOwnership();
        return SavedProfile().Length>0;
    }

    internal void CommitActive(Action save)
    {
        string path=Path.Combine(home,"config.toml");
        if(!IsActiveCatalog() || File.ReadAllText(path)!=originalProfile)
            throw new CodexSetupException("配置已变更，已停止同步。");
        bool update=CodexDefaultProfile.RootSetting(originalProfile,"model")!=selectedModel ||
            CodexDefaultProfile.RootSetting(originalProfile,"model_reasoning_effort")!=Effort;
        string next=update?CodexDefaultProfile.WithSelection(originalProfile,selectedModel,Effort):originalProfile;
        if(CodexDefaultProfile.RootSetting(next,"service_tier")!=(Fast?"priority":"default"))
            next=CodexDefaultProfile.WithSpeed(next,Fast);
        update=next!=originalProfile;
        if(update)WriteAtomically(path,next);
        try { save(); Changed|=update; }
        catch { if(update)WriteAtomically(path,originalProfile); throw; }
    }

    internal void RememberSelection()
    {
        if(!IsActiveCatalog())return;
        string active=File.ReadAllText(Path.Combine(home,"config.toml"));
        string model=CodexDefaultProfile.RootSetting(active,"model"), effort=CodexDefaultProfile.RootSetting(active,"model_reasoning_effort");
        if(model==null || !Efforts.Contains(effort))return;
        string saved=SavedProfile();
        string next=CodexDefaultProfile.WithSelection(saved.Substring(Owner.Length+1),model,effort);
        WriteAtomically(config,Owner+"\n"+next);
    }

    private static bool IsLegacyTemplate(Model[] models)
    {
        return models!=null && models.Length>0 && models.All(m=>m!=null && m.description=="CPA 代理模型" &&
            m.display_name==m.slug && m.visibility=="list" && m.supported_in_api==true && m.supported_reasoning_levels!=null &&
            m.supported_reasoning_levels.All(x=>x!=null) && m.supported_reasoning_levels.Select(x=>x.effort).SequenceEqual(new[]{"low","medium","high"}));
    }

    // Only the old assistant's synthetic three-level entries may be rebuilt offline.
    internal bool MigrateLegacyCatalog()
    {
        if(!Brand.CpaOnly || !IsActiveCatalog() || SavedProfile().Contains(CatalogMarker))return false;
        var serializer=new JavaScriptSerializer {MaxJsonLength=16*1024*1024};
        string previous=File.ReadAllText(catalog);
        var old=serializer.Deserialize<Manifest>(previous);
        if(old==null || !IsLegacyTemplate(old.models))return false;
        string model,json;
        BuildCatalog(serializer.Serialize(new {data=old.models.Select(m=>new {id=m.slug}).ToArray()}),out model,out json);
        CommitActive(()=>SaveCatalog(json,model,FallbackClientVersion));
        return true;
    }
}
