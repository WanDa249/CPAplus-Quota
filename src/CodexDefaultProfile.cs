using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal enum CodexRunMode { Stopped, Team, Official }

internal static class CodexDefaultProfile
{
    private static readonly string[] Settings={
        "model_provider","model","model_catalog_json","chatgpt_base_url","openai_base_url","forced_login_method","profile","cli_auth_credentials_store"
    };

    internal static string Official(string config)
    {
        return Edit(config,new[]{"model_provider = \"openai\"","forced_login_method = \"chatgpt\"",
            "chatgpt_base_url = \"https://chatgpt.com/backend-api/\""},null);
    }

    internal static string Team(string config,string model,string baseUrl,bool remoteCatalog,string catalog,string helper)
    {
        var json=new JavaScriptSerializer();
        var top=new List<string>{"model_provider = \"sub2-team\"","model = "+json.Serialize(model)};
        if(!remoteCatalog)top.Add("model_catalog_json = "+json.Serialize(catalog));
        var provider=new List<string>{"[model_providers.sub2-team]","name = "+(Brand.CpaOnly?"\"CPAplus\"":"\"Switchbox Team\""),
            "base_url = "+json.Serialize(baseUrl),"wire_api = \"responses\"","supports_websockets = false",
            "requires_openai_auth = false"};
        if(remoteCatalog)provider.Add("model_catalog_url = "+json.Serialize(baseUrl+"/models"));
        provider.Add("[model_providers.sub2-team.auth]");
        provider.Add("command = "+json.Serialize(helper));
        provider.Add("args = [\"--codex-provider-credential\", "+json.Serialize(new Uri(baseUrl).GetLeftPart(UriPartial.Authority))+"]");
        return Edit(config,top,provider);
    }

    private static string Edit(string config,IEnumerable<string> top,IEnumerable<string> provider)
    {
        string nl=config.Contains("\r\n")?"\r\n":"\n";
        var result=new List<string>(top);
        bool root=true,replaceProvider=false;
        string multiline=null;
        foreach(string line in Regex.Split(config,"\r\n|\n")) {
            string text=line.TrimStart();
            if(multiline!=null) {
                if(!replaceProvider)result.Add(line);
                if(DelimiterCount(line,multiline)%2!=0)multiline=null;
                continue;
            }
            if(text.StartsWith("[")) {
                root=false;
                replaceProvider=Regex.IsMatch(text,@"^\[\s*(?:model_providers|""model_providers""|'model_providers')\s*\.\s*(?:sub2-team|""sub2-team""|'sub2-team')(?:\s*\]|\s*\.)");
            }
            if(!text.StartsWith("#")) {
                foreach(string delimiter in new[]{"\"\"\"","'''"} )
                    if(DelimiterCount(line,delimiter)%2!=0) {multiline=delimiter;break;}
            }
            if(replaceProvider)continue;
            if((root||!text.StartsWith("["))&&!text.StartsWith("#")) {
                var assignment=Regex.Match(text,@"^(?<key>[\w-]+|""[\w-]+""|'[\w-]+')\s*=");
                if(root&&assignment.Success&&Settings.Contains(assignment.Groups["key"].Value.Trim('"','\''))) {
                    if(multiline!=null)throw new CodexSetupException("当前 Codex 路由使用多行配置，无法安全自动切换。");
                    continue;
                }
                if(root&&Regex.IsMatch(text,@"^model_providers\s*="))
                    throw new CodexSetupException("当前 Codex 使用内联供应商配置，无法安全自动切换。");
                if(root&&Regex.IsMatch(text,@"^model_providers\s*\.\s*(?:sub2-team|""sub2-team""|'sub2-team')\s*\."))
                    throw new CodexSetupException("当前 Codex 使用点号定义团队供应商，无法安全自动切换。");
            }
            result.Add(line);
        }
        if(multiline!=null)throw new CodexSetupException("Codex 配置存在未闭合的多行字符串。");
        if(provider!=null)result.AddRange(provider);
        return String.Join(nl,result).TrimEnd('\r','\n')+nl;
    }

    private static int DelimiterCount(string line,string delimiter)
    {
        return Regex.Matches(line,"(?<!\\\\)"+Regex.Escape(delimiter)).Count;
    }

    internal static string CredentialTarget(string origin) {return CodexConnection.Credential(origin)+"/Provider";}

    internal static string CredentialHelperPath()
    {
        string directory=Path.Combine(Brand.LocalData,"Codex");
        string prefix=Brand.CpaOnly?"CPAplusCredential-":"SwitchboxCredential-";
        return Path.Combine(directory,prefix+typeof(Program).Assembly.GetName().Version+".exe");
    }
    internal static string InstallCredentialHelper()
    {
        string target=CredentialHelperPath();
        string directory=Path.GetDirectoryName(target);
        Directory.CreateDirectory(directory);
        if(!File.Exists(target)) {
            string temporary=target+"."+Guid.NewGuid().ToString("N");
            try {File.Copy(Application.ExecutablePath,temporary);File.Move(temporary,target);}
            finally {if(File.Exists(temporary))File.Delete(temporary);}
        }
        try {
            string pattern=Brand.CpaOnly?"CPAplusCredential-*.exe":"SwitchboxCredential-*.exe";
            foreach(string stale in Directory.GetFiles(directory,pattern)) {
                if(String.Equals(stale,target,StringComparison.OrdinalIgnoreCase))continue;
                try {File.Delete(stale);} catch(IOException){} catch(UnauthorizedAccessException){}
            }
        } catch(IOException){} catch(UnauthorizedAccessException){}
        return target;
    }

    internal static CodexRunMode DetectRunMode(bool codexRunning,string configToml)
    {
        if(!codexRunning)return CodexRunMode.Stopped;
        if(String.IsNullOrEmpty(configToml))return CodexRunMode.Official;
        foreach(string rawLine in Regex.Split(configToml,"\r\n|\n")) {
            string line=rawLine.Trim();
            if(line.Length==0||line.StartsWith("#"))continue;
            if(line.StartsWith("["))break;
            var match=Regex.Match(line,@"^(?:model_provider|""model_provider""|'model_provider')\s*=\s*(.+)$");
            if(!match.Success)continue;
            string value=match.Groups[1].Value.Trim();
            if(value.StartsWith("\"")||value.StartsWith("'")) {
                char q=value[0];
                int end=value.IndexOf(q,1);
                if(end>0)value=value.Substring(1,end-1);
            } else {
                int hash=value.IndexOf('#');
                if(hash>=0)value=value.Substring(0,hash);
                value=value.Trim();
            }
            return String.Equals(value,"sub2-team",StringComparison.OrdinalIgnoreCase)
                ?CodexRunMode.Team:CodexRunMode.Official;
        }
        return CodexRunMode.Official;
    }

    internal static CodexRunMode ReadCurrentMode(bool codexRunning,string home)
    {
        if(!codexRunning)return CodexRunMode.Stopped;
        try {
            if(String.IsNullOrEmpty(home))return CodexRunMode.Official;
            string path=Path.Combine(home,"config.toml");
            if(!File.Exists(path))return CodexRunMode.Official;
            return DetectRunMode(true,File.ReadAllText(path));
        } catch(IOException) { return CodexRunMode.Official; }
        catch(UnauthorizedAccessException) { return CodexRunMode.Official; }
        catch(SystemException) { return CodexRunMode.Official; }
    }
}
