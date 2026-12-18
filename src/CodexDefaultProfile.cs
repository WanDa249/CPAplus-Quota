using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class CodexDefaultProfile
{
    private static readonly string[] Settings={
        "model_provider","model","model_catalog_json","chatgpt_base_url","openai_base_url","forced_login_method","profile"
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
        var provider=new List<string>{"[model_providers.sub2-team]","name = \"Switchbox Team\"",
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
        string directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CPAplusQuota","Codex");
        return Path.Combine(directory,"SwitchboxCredential-"+typeof(Program).Assembly.GetName().Version+".exe");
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
            foreach(string stale in Directory.GetFiles(directory,"SwitchboxCredential-*.exe")) {
                if(String.Equals(stale,target,StringComparison.OrdinalIgnoreCase))continue;
                try {File.Delete(stale);} catch(IOException){} catch(UnauthorizedAccessException){}
            }
        } catch(IOException){} catch(UnauthorizedAccessException){}
        return target;
    }
}
