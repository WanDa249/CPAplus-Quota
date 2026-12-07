using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal sealed class CodexSetupException : Exception
{
    internal CodexSetupException(string message) : base(message) {}
}

internal sealed class CodexConnection
{
    private const string Profile = "sub2-team";
    private const string Owner = "# Managed by Sub2 Windows assistant";
    internal static string Credential(string origin) { return "Sub2/Codex/" + ServiceEndpoint.Normalize(origin); }
    private readonly string config;
    private readonly string catalog;
    private readonly string home;
    private readonly string origin;

    internal CodexConnection(string directory, string origin)
    {
        home = Path.GetFullPath(directory);
        this.origin = ServiceEndpoint.Normalize(origin);
        config = Path.Combine(home, Profile + ".config.toml");
        catalog = Path.Combine(home, Profile + ".models.json");
    }

    internal static int ParseRequest(string value)
    {
        var match = Regex.Match(value ?? "", @"\Asub2-codex://configure/([1-9][0-9]{0,9})\z", RegexOptions.CultureInvariant);
        int id;
        return match.Success && Int32.TryParse(match.Groups[1].Value, out id) ? id : 0;
    }

    private static readonly Regex BoundLink = new Regex(
        @"\Asub2-codex://connect/([1-9][0-9]{0,9})/([1-9][0-9]{0,15})\?site=([^&#]{1,1024})\z",
        RegexOptions.CultureInvariant);

    internal static bool IsBoundLink(string value)
    {
        var match=BoundLink.Match(value??"");
        if(!match.Success)return false;
        string origin=Uri.UnescapeDataString(match.Groups[3].Value);
        try {return String.Equals(ServiceEndpoint.Normalize(origin),origin,StringComparison.Ordinal);}
        catch(ArgumentException){return false;}
    }

    internal static bool ParseBoundRequest(string value,string expectedOrigin,out int id,out long member)
    {
        id=0; member=0;
        var match=BoundLink.Match(value??"");
        return match.Success && Int32.TryParse(match.Groups[1].Value,out id) && Int64.TryParse(match.Groups[2].Value,out member)
            && String.Equals(Uri.UnescapeDataString(match.Groups[3].Value),expectedOrigin,StringComparison.Ordinal);
    }

    internal static void Register(string exe)
    {
        using (var registry = Registry.CurrentUser.CreateSubKey(@"Software\Classes\sub2-codex")) {
            string launch="\"" + exe + "\" --sub2-codex \"%1\"";
            using (var command = registry.CreateSubKey(@"shell\open\command"))
            {
                if (object.Equals(command.GetValue(""), launch) && object.Equals(registry.GetValue("URL Protocol"), ""))
                    return;
                command.SetValue("", launch);
                registry.SetValue("", "URL: Switchbox Codex setup");
                registry.SetValue("URL Protocol", "");
            }
        }
        SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero); // SHCNE_ASSOCCHANGED
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId,uint flags,IntPtr item1,IntPtr item2);

    internal static string Home()
    {
        string custom = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (!String.IsNullOrEmpty(custom)) {
            if (!Path.IsPathRooted(custom)) throw new InvalidOperationException("Use an absolute CODEX_HOME.");
            return custom;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    }

    internal static string FindExecutable()
    {
        foreach(string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) {
            string value = folder.Trim().Trim('"');
            if(value.Length==0 || !Path.IsPathRooted(value))continue;
            var exe=Path.Combine(value,"codex.exe");
            if(File.Exists(exe))return exe;
        }
        return null;
    }

    internal static string ReadVersion(string exe)
    {
        var start = new ProcessStartInfo(exe, "--version") {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true
        };
        using(var process=Process.Start(start)){
            if(!process.WaitForExit(5000)) {
                process.Kill();
                throw new InvalidOperationException("Codex version check timed out.");
            }
            var match=Regex.Match(process.StandardOutput.ReadToEnd(),@"\bcodex-cli\s+([0-9]+\.[0-9]+\.[0-9]+)");
            if(process.ExitCode!=0||!match.Success) throw new InvalidOperationException("Failed to identify the Codex executable.");
            return match.Groups[1].Value;
        }
    }

    public sealed class Manifest { public Model[] models {get;set;} }
    public sealed class Model { public string slug {get;set;} public string visibility {get;set;} }
    public sealed class CatalogError { public string code {get;set;} }

    internal static bool SupportsRemoteCatalog(string version)
    {
        Version parsed;
        return Version.TryParse(version,out parsed) && parsed>=new Version(0,173,0);
    }

    internal Task<string> RefreshAsync(string key, string version, CancellationToken cancellation)
    {
        return RefreshAsync(key,version,new HttpClientHandler {AllowAutoRedirect=false,UseProxy=false},cancellation);
    }

    internal async Task<string> RefreshAsync(string key,string version,HttpMessageHandler handler,CancellationToken cancellation)
    {
        if(!QuotaApi.IsValidKey(key)||!Regex.IsMatch(version,@"\A[0-9]+\.[0-9]+\.[0-9]+\z"))
            throw new ArgumentException("Invalid Codex connection values.");
        CheckOwnership();
        string json;
        using(var client=new HttpClient(handler) {Timeout=TimeSpan.FromSeconds(12),MaxResponseContentBufferSize=8*1024*1024})
        using(var request=new HttpRequestMessage(HttpMethod.Get,origin+"/v1/models?client_version="+version)){
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
            using(var reply=await client.SendAsync(request,cancellation)){
                json=await reply.Content.ReadAsStringAsync();
                if(!reply.IsSuccessStatusCode)throw CatalogFailure(reply.StatusCode,json);
            }
        }
        cancellation.ThrowIfCancellationRequested();
        var manifest=new JavaScriptSerializer {MaxJsonLength=8*1024*1024}.Deserialize<Manifest>(json);
        var models=manifest==null?null:manifest.models;
        var model=models==null?null:models.FirstOrDefault(m=>m!=null&&m.slug!=null&&
            Regex.IsMatch(m.slug,@"\A[A-Za-z0-9._:/-]{1,128}\z")&&(m.visibility==null||m.visibility=="list"));
        if(model==null)throw new CodexSetupException("团队 GPT 分组当前没有可用模型。请联系管理员检查上游是否可用。");
        CheckOwnership();
        Directory.CreateDirectory(home);
        var serializer=new JavaScriptSerializer();
        bool remoteCatalog=SupportsRemoteCatalog(version);
        string toml=Owner+"\nmodel_provider = \"sub2-team\"\nmodel = "+serializer.Serialize(model.slug)+
            (remoteCatalog?"":"\nmodel_catalog_json = "+serializer.Serialize(catalog))+
            "\n\n[model_providers.sub2-team]\nname = \"Switchbox Team\"\nbase_url = "+serializer.Serialize(origin+"/v1")+
            (remoteCatalog?"\nmodel_catalog_url = "+serializer.Serialize(origin+"/v1/models"):"")+
            "\nenv_key = \"SUB2_CODEX_API_KEY\"\nwire_api = \"responses\"\nsupports_websockets = false\n";
        bool newProfile=!File.Exists(config);
        string previousCatalog=File.Exists(catalog)?File.ReadAllText(catalog):null;
        if(newProfile)WriteAtomically(config,toml);
        try {
            WriteAtomically(catalog,json);
            if(!newProfile)WriteAtomically(config,toml);
        } catch {
            if(newProfile)File.Delete(config);
            else if(previousCatalog!=null)WriteAtomically(catalog,previousCatalog);
            else if(File.Exists(catalog))File.Delete(catalog);
            throw;
        }
        return model.slug;
    }

    private static CodexSetupException CatalogFailure(HttpStatusCode status,string body)
    {
        string code=null;
        if(body.Length<=8192) {
            try {
                var error=new JavaScriptSerializer().Deserialize<CatalogError>(body);
                if(error!=null)code=error.code;
            }
            catch(ArgumentException) { }
            catch(InvalidOperationException) { }
        }
        switch(code) {
        case "API_KEY_EXPIRED":
        case "API_KEY_DISABLED":
        case "INVALID_API_KEY":
            return new CodexSetupException("团队 Codex 设备密钥已失效。请联系管理员检查设备密钥。");
        case "INSUFFICIENT_BALANCE":
        case "API_KEY_QUOTA_EXHAUSTED":
        case "INTERNAL_BUDGET_EXHAUSTED":
        case "INTERNAL_KEY_BUDGET_EXHAUSTED":
            return new CodexSetupException("团队 Codex 当前可用额度不足。请查看额度明细。");
        case "SUBSCRIPTION_NOT_FOUND":
        case "SUBSCRIPTION_INVALID":
        case "GROUP_NOT_ALLOWED":
        case "INTERNAL_BUDGET_PERMISSION_REVOKED":
            return new CodexSetupException("当前账号没有可用的 GPT 分组权限或订阅。请联系管理员核对。");
        }
        if(status==HttpStatusCode.Unauthorized||status==HttpStatusCode.Forbidden)
            return new CodexSetupException("团队服务拒绝了模型访问。请联系管理员核对设备密钥及 GPT 分组。");
        return new CodexSetupException("暂时无法读取团队模型列表。请稍后在当前页面重试（HTTP "+(int)status+"）。");
    }

    private void CheckOwnership()
    {
        foreach(string file in new[]{config,catalog})
            if(File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidOperationException("Switchbox configuration paths must be ordinary files.");
        if(File.Exists(config)){
            using(var input=File.OpenText(config))
                if(input.ReadLine()!=Owner)throw new InvalidOperationException("The profile name is already in use.");
        } else if(File.Exists(catalog)) throw new InvalidOperationException("An unmanaged Switchbox catalog already exists.");
    }

    internal void Remove()
    {
        CheckOwnership();
        if(!File.Exists(config))return;
        File.Delete(catalog);
        File.Delete(config);
    }

    private static void WriteAtomically(string target,string contents)
    {
        string temporary=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temporary,contents,new UTF8Encoding(false));
            if(File.Exists(target))File.Replace(temporary,target,null);
            else File.Move(temporary,target);
        } finally {if(File.Exists(temporary))File.Delete(temporary);}
    }

    internal void Launch(string exe,string key)
    {
        var start=new ProcessStartInfo(exe,"--profile "+Profile+" -c cli_auth_credentials_store=ephemeral") {
            UseShellExecute=false,WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        start.EnvironmentVariables.Remove("CODEX_ACCESS_TOKEN");
        start.EnvironmentVariables.Remove("OPENAI_API_KEY");
        start.EnvironmentVariables["SUB2_CODEX_API_KEY"]=key;
        Process.Start(start).Dispose();
    }
}
