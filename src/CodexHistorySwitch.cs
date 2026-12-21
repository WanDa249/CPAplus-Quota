using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal static class CodexHistorySwitch
{
    private const string Team = "sub2-team";
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);

    internal static bool IsHistoryBusy(string home)
    {
        string writers=Path.Combine(home,"thread-writer-locks");
        if(!Directory.Exists(writers))return false;
        RequireLocal(writers);
        try {
            using(var coordination=LockWriter(Path.Combine(writers,".coordination.lock")))
                foreach(string path in Directory.GetFiles(writers,"*.lock"))
                    if(Path.GetFileName(path)!=".coordination.lock")
                        using(LockWriter(path)) { }
            return false;
        } catch(CodexSetupException) {return true;}
    }

    internal static void Switch(string home,bool team,bool official=false)
    {
        SwitchProfile(home,team,official,null);
    }

    internal static void RecoverPending(string home)
    {
        SwitchProfileCore(home,false,false,null,true,CancellationToken.None,null);
    }

    internal static void SwitchProfile(string home,bool team,bool official,Func<string,string> configure)
    {
        SwitchProfileCancelable(home,team,official,configure,CancellationToken.None,null);
    }

    internal static void SwitchProfileCancelable(string home,bool team,bool official,Func<string,string> configure,CancellationToken cancellation,Action beginCommit)
    {
        SwitchProfileCore(home,team,official,configure,false,cancellation,beginCommit);
    }

    private static void SwitchProfileCore(string home,bool team,bool official,Func<string,string> configure,bool recoverOnly,CancellationToken cancellation,Action beginCommit)
    {
        cancellation.ThrowIfCancellationRequested();
        home=Path.GetFullPath(home);
        string work=Path.Combine(home,"switchbox-history");
        if(!team&&!official&&!Directory.Exists(work))return;
        string sqliteHome=Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME");
        if(!String.IsNullOrEmpty(sqliteHome)&&!String.Equals(Path.GetFullPath(sqliteHome),home,StringComparison.OrdinalIgnoreCase))
            throw new CodexSetupException("当前 Codex 使用单独的历史数据库目录。请从右上角「聊天记录」选择旧聊天继续。");
        Directory.CreateDirectory(work);
        RequireLocal(home);
        RequireLocal(work);
        string leasePath=Path.Combine(work,"switch.lock");
        if(File.Exists(leasePath))RequireLocal(leasePath);
        using(var lease=new FileStream(leasePath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) {
            string journal=Path.Combine(work,"pending");
            string origins=Path.Combine(work,"providers.json");
            string mode=Path.Combine(work,"team-active");
            var json=new JavaScriptSerializer {MaxJsonLength=Int32.MaxValue};
            if(!team&&!official&&!File.Exists(mode)&&!Directory.Exists(journal))return;
            string writers=Path.Combine(home,"thread-writer-locks");
            Directory.CreateDirectory(writers);
            RequireLocal(writers);
            using(var coordination=LockWriter(Path.Combine(writers,".coordination.lock"))) {
                var locks=new List<FileStream>();
                try {
                    foreach(string path in Directory.GetFiles(writers,"*.lock"))
                        if(Path.GetFileName(path)!=".coordination.lock")locks.Add(LockWriter(path));
                    Recover(home,journal,json);
                    if(recoverOnly)return;
                    Apply(home,work,journal,origins,json,team,official,configure,cancellation,beginCommit);
                    if(team)File.WriteAllText(mode,"",Utf8);
                    else if(File.Exists(mode))File.Delete(mode);
                } finally {foreach(var writer in locks)writer.Dispose();}
            }
        }
    }

    private static FileStream LockWriter(string path)
    {
        if(File.Exists(path))RequireLocal(path);
        var stream=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete);
        try {stream.Lock(0,Int64.MaxValue);return stream;}
        catch(IOException) {
            stream.Dispose();
            throw new CodexSetupException("这个聊天目录仍有 Codex 会话在写入。请结束该会话或关闭对应窗口后重试。");
        }
    }

    private static void Apply(string home,string work,string journal,string origins,JavaScriptSerializer json,bool team,bool official,Func<string,string> configure,CancellationToken cancellation,Action beginCommit)
    {
        if(File.Exists(origins))RequireLocal(origins);
        var original=File.Exists(origins)
            ? json.Deserialize<Dictionary<string,string>>(File.ReadAllText(origins,Utf8))
            : new Dictionary<string,string>();
        var replacements=new List<string>();
        var targets=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        string stage=Path.Combine(work,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try {
            if(configure!=null) {
                string config=Path.Combine(home,"config.toml");
                bool exists=File.Exists(config);
                if(exists)RequireLocal(config);
                string previous=exists?File.ReadAllText(config,Utf8):"";
                string next=configure(previous);
                if(next!=previous) {
                    if(exists)File.Copy(config,Path.Combine(stage,"config.old"));
                    File.WriteAllText(Path.Combine(stage,"config.next"),next,Utf8);
                }
            }
            using(var rollouts=new RolloutReader(stage)) {
                foreach(string root in new[]{"sessions","archived_sessions"}) {
                    foreach(string path in Rollouts(Path.Combine(home,root))) {
                        cancellation.ThrowIfCancellationRequested();
                        try {
                            string plain=rollouts.PlainPath(path);
                            Dictionary<string,object> record;
                            Dictionary<string,object> metadata;
                            string key;
                            string current;
                            string target;
                            string newline;
                            using(var input=File.OpenRead(plain)) {
                                var first=new List<byte>();
                                int value;
                                while((value=input.ReadByte())>=0&&value!=10) {
                                    if(first.Count>=1024*1024)throw new IOException("Oversized Codex rollout header.");
                                    first.Add((byte)value);
                                }
                                if(value<0)throw new IOException("Incomplete Codex rollout header.");
                                record=json.DeserializeObject(Utf8.GetString(first.ToArray()).TrimStart('\uFEFF')) as Dictionary<string,object>;
                                object payload,type;
                                if(record==null||!record.TryGetValue("type",out type)||!Equals(type,"session_meta")||
                                   !record.TryGetValue("payload",out payload))throw new IOException("Unknown Codex rollout header.");
                                metadata=payload as Dictionary<string,object>;
                                if(metadata==null)throw new IOException("Unknown Codex rollout payload.");
                                object idValue,providerValue;
                                if(!metadata.TryGetValue("id",out idValue)&&!metadata.TryGetValue("session_id",out idValue))
                                    throw new IOException("Missing Codex session identifier.");
                                Guid id;
                                if(!Guid.TryParse(Convert.ToString(idValue),out id))
                                    throw new IOException("Invalid Codex session identifier.");
                                key=id.ToString("D");
                                current=metadata.TryGetValue("model_provider",out providerValue)?Convert.ToString(providerValue):"openai";
                                if(String.IsNullOrEmpty(current))current="openai";
                                if(team) {
                                    if(current!=Team)original[key]=current;
                                    target=Team;
                                } else if(official) {
                                    if(current!=Team&&current!="openai")original[key]=current;
                                    target="openai";
                                } else if(current!=Team||!original.TryGetValue(key,out target))target=current==Team?"openai":current;
                                if(targets.ContainsKey(key)&&targets[key]!=target)continue;
                                targets[key]=target;
                                if(current==target)continue;
                                newline=first.LastOrDefault()==13?"\r\n":"\n";
                                metadata["model_provider"]=target;
                                string patch=Path.Combine(stage,replacements.Count+".plain");
                                using(var output=File.Create(patch)) {
                                    byte[] header=Utf8.GetBytes(json.Serialize(record)+newline);
                                    output.Write(header,0,header.Length);
                                    CopyRolloutBodyWithSettings(input,output,json,target);
                                    output.Flush(true);
                                }
                                string staged=Path.Combine(stage,replacements.Count+".next");
                                if(path.EndsWith(".zst",StringComparison.OrdinalIgnoreCase)) {
                                    rollouts.Compress(patch,staged);
                                    File.Delete(patch);
                                } else File.Move(patch,staged);
                                replacements.Add(path);
                            }
                        } catch(OperationCanceledException) {
                            throw;
                        } catch(IOException) {
                            // Leave unreadable or corrupt individual rollouts untouched so switching can proceed.
                        } catch(ArgumentException) {
                        } catch(InvalidOperationException) {
                        } catch(InvalidCastException) {
                        }
                    }
                }
            }
            if(File.Exists(origins))File.Copy(origins,Path.Combine(stage,"providers.old"));
            var databases=new List<string>();
            foreach(string database in Directory.GetFiles(home,"state_*.sqlite")) {
                cancellation.ThrowIfCancellationRequested();
                RequireLocal(database);
                using(var db=new HistoryDatabase(database)) {
                    if(!db.NeedsProviderUpdate(targets))continue;
                    db.Run("VACUUM INTO "+Literal(Path.Combine(stage,"db"+databases.Count+".old")));
                    databases.Add(database);
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if(beginCommit!=null)beginCommit();
            cancellation.ThrowIfCancellationRequested();
            if(replacements.Count==0&&databases.Count==0&&!File.Exists(Path.Combine(stage,"config.next")))return;
            File.WriteAllText(Path.Combine(stage,"manifest.json"),json.Serialize(new[]{replacements.ToArray(),databases.ToArray()}),Utf8);
            File.WriteAllText(Path.Combine(stage,"replace-backups"),"",Utf8);
            Directory.Move(stage,journal);
            try {
                for(int i=0;i<replacements.Count;i++)
                    File.Replace(Path.Combine(journal,i+".next"),replacements[i],Path.Combine(journal,i+".old"));
                foreach(string database in databases) {
                    using(var db=new HistoryDatabase(database)) {
                        db.Run("BEGIN IMMEDIATE");
                        foreach(var group in targets.GroupBy(pair=>pair.Value)) {
                            var ids=group.Select(pair=>Literal(pair.Key)).ToArray();
                            for(int offset=0;offset<ids.Length;offset+=256)
                                db.Run("UPDATE threads SET model_provider="+Literal(group.Key)+" WHERE id IN ("+
                                    String.Join(",",ids,offset,Math.Min(256,ids.Length-offset))+
                                    ") AND COALESCE(model_provider,'')<>"+Literal(group.Key));
                        }
                        db.Run("COMMIT");
                    }
                }
                // Keep the original mapping across repeated switches.
                string next=Path.Combine(journal,"providers.next");
                File.WriteAllText(next,json.Serialize(original),Utf8);
                if(File.Exists(origins))File.Replace(next,origins,null);
                else File.Move(next,origins);
                string configNext=Path.Combine(journal,"config.next");
                if(File.Exists(configNext))Restore(configNext,Path.Combine(home,"config.toml"));
                File.WriteAllText(Path.Combine(journal,"committed"),"",Utf8);
            } catch {
                Recover(home,journal,json);
                throw;
            }
            PreserveBackup(work,journal);
        } finally {
            if(Directory.Exists(stage))Directory.Delete(stage,true);
        }
    }

    private static void Recover(string home,string journal,JavaScriptSerializer json)
    {
        if(!Directory.Exists(journal))return;
        RequireLocal(journal);
        if(!File.Exists(Path.Combine(journal,"committed"))) {
            var manifest=json.Deserialize<string[][]>(File.ReadAllText(Path.Combine(journal,"manifest.json"),Utf8));
            if(File.Exists(Path.Combine(journal,"config.next"))) {
                string config=Path.Combine(home,"config.toml");
                string previousConfig=Path.Combine(journal,"config.old");
                if(File.Exists(previousConfig))Restore(previousConfig,config);
                else if(File.Exists(config)) {RequireLocal(config);File.Delete(config);}
            }
            bool replaceBackups=File.Exists(Path.Combine(journal,"replace-backups"));
            for(int i=0;i<manifest[0].Length;i++) {
                string rolloutBackup=Path.Combine(journal,i+".old");
                string target=Within(home,manifest[0][i]);
                // A pending replacement still has its staged file and no backup.
                if(replaceBackups&&!File.Exists(rolloutBackup)&&File.Exists(target)&&
                    File.Exists(Path.Combine(journal,i+".next")))continue;
                Restore(rolloutBackup,target);
            }
            for(int i=0;i<manifest[1].Length;i++) {
                string path=Within(home,manifest[1][i]);
                using(var db=new HistoryDatabase(path))db.Restore(Path.Combine(journal,"db"+i+".old"));
            }
            string origins=Path.Combine(Path.GetDirectoryName(journal),"providers.json");
            string backup=Path.Combine(journal,"providers.old");
            if(File.Exists(backup))Restore(backup,origins);
            else if(File.Exists(origins)) {RequireLocal(origins);File.Delete(origins);}
        }
        if(File.Exists(Path.Combine(journal,"committed")))
            PreserveBackup(Path.GetDirectoryName(journal),journal);
        else Directory.Delete(journal,true);
    }

    private static void PreserveBackup(string work,string journal)
    {
        Directory.Move(journal,Path.Combine(work,"backup-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")));
        try {
            var backups=Directory.GetDirectories(work,"backup-*")
                .OrderByDescending(p=>p,StringComparer.OrdinalIgnoreCase)
                .Skip(3)
                .ToArray();
            foreach(string old in backups) {
                try {Directory.Delete(old,true);} catch(IOException){} catch(UnauthorizedAccessException){}
            }
        } catch(IOException){} catch(UnauthorizedAccessException){}
    }

    private static void Restore(string source,string target)
    {
        RequireLocal(source);
        if(File.Exists(target))RequireLocal(target);
        string temp=target+"."+Guid.NewGuid().ToString("N")+".switchbox";
        try {
            File.Copy(source,temp);
            if(File.Exists(target))File.Replace(temp,target,null);
            else File.Move(temp,target);
        } finally {
            if(File.Exists(temp)) {
                try {File.Delete(temp);} catch(IOException){} catch(UnauthorizedAccessException){}
            }
        }
    }

    private static IEnumerable<string> Rollouts(string root)
    {
        if(!Directory.Exists(root))yield break;
        RequireLocal(root);
        foreach(string path in Directory.GetFiles(root,"rollout-*")) {
            if(!path.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase)&&
               !path.EndsWith(".jsonl.zst",StringComparison.OrdinalIgnoreCase))continue;
            RequireLocal(path);
            yield return path;
        }
        foreach(string directory in Directory.GetDirectories(root))
            foreach(string path in Rollouts(directory))yield return path;
    }

    private static string Within(string home,string path)
    {
        path=Path.GetFullPath(path);
        if(!path.StartsWith(home.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Invalid history recovery path.");
        for(string folder=Path.GetDirectoryName(path);folder.Length>=home.Length;folder=Path.GetDirectoryName(folder)??"")
            RequireLocal(folder);
        return path;
    }

    private static void RequireLocal(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Codex history path must be local.");
    }

    private static string Literal(string value) {return "'"+value.Replace("'","''")+"'";}

    private static void CopyRolloutBodyWithSettings(Stream input,Stream output,JavaScriptSerializer json,string provider)
    {
        var reader=new StreamReader(input,new UTF8Encoding(false),false,65536,true);
        string line;
        while((line=reader.ReadLine())!=null) {
            string rewritten=line;
            if(line.IndexOf("\"thread_settings_applied\"",StringComparison.Ordinal)>=0) {
                try {
                    var entry=json.DeserializeObject(line) as Dictionary<string,object>;
                    object payloadObj,typeObj,settingsObj;
                    if(entry!=null&&entry.TryGetValue("payload",out payloadObj)) {
                        var ev=payloadObj as Dictionary<string,object>;
                        if(ev!=null&&ev.TryGetValue("type",out typeObj)&&Equals(typeObj,"thread_settings_applied")&&
                           ev.TryGetValue("thread_settings",out settingsObj)) {
                            var settings=settingsObj as Dictionary<string,object>;
                            if(settings!=null) {
                                settings["model_provider_id"]=provider;
                                rewritten=json.Serialize(entry);
                            }
                        }
                    }
                } catch(ArgumentException) { }
                catch(InvalidOperationException) { }
            }
            byte[] bytes=Utf8.GetBytes(rewritten+"\n");
            output.Write(bytes,0,bytes.Length);
        }
    }

    private static string PtrToStringUtf8(IntPtr pointer)
    {
        if(pointer==IntPtr.Zero)return null;
        int length=0;
        while(Marshal.ReadByte(pointer,length)!=0)length++;
        if(length==0)return "";
        var bytes=new byte[length];
        Marshal.Copy(pointer,bytes,0,length);
        return Encoding.UTF8.GetString(bytes);
    }

    private sealed class HistoryDatabase : IDisposable
    {
        private IntPtr handle;
        private delegate int Row(IntPtr context,int count,IntPtr values,IntPtr columns);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] name,out IntPtr db,int flags,IntPtr vfs);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr db,byte[] sql,Row callback,IntPtr context,IntPtr error);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr sqlite3_backup_init(IntPtr target,byte[] targetName,IntPtr source,byte[] sourceName);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_backup_step(IntPtr backup,int pages);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_backup_finish(IntPtr backup);

        internal HistoryDatabase(string path) {
            if(sqlite3_open_v2(Arg(path),out handle,2,IntPtr.Zero)!=0) {Dispose();throw new IOException("Unable to open Codex history database.");}
            try { Exec("PRAGMA busy_timeout=5000;",null); }
            catch(IOException) { }
        }
        private static byte[] Arg(string value) {return Utf8.GetBytes(value+"\0");}
        private void Exec(string sql,Row callback) {
            int result=sqlite3_exec(handle,Arg(sql),callback,IntPtr.Zero,IntPtr.Zero);
            if(result!=0)throw new IOException("Codex history database error ("+result+").");
        }
        internal void Run(string sql) {Exec(sql,null);}
        internal bool NeedsProviderUpdate(Dictionary<string,string> targets) {
            bool found=false;
            Exec("SELECT name FROM pragma_table_info('threads') WHERE name='model_provider'",
                delegate {found=true;return 0;});
            if(!found)return false;
            bool changed=false;
            Exec("SELECT id,COALESCE(model_provider,'') FROM threads",delegate(IntPtr context,int count,IntPtr values,IntPtr columns) {
                string id=PtrToStringUtf8(Marshal.ReadIntPtr(values));
                string provider=PtrToStringUtf8(Marshal.ReadIntPtr(values,IntPtr.Size));
                string target;
                if(id!=null&&targets.TryGetValue(id,out target)&&provider!=target)changed=true;
                return 0;
            });
            return changed;
        }
        internal void Restore(string source) {
            RequireLocal(source);
            using(var original=new HistoryDatabase(source)) {
                IntPtr copy=sqlite3_backup_init(handle,Arg("main"),original.handle,Arg("main"));
                if(copy==IntPtr.Zero)throw new IOException("Unable to initialize history database recovery.");
                int read=sqlite3_backup_step(copy,-1);
                int finish=sqlite3_backup_finish(copy);
                if(read!=101||finish!=0)throw new IOException("Unable to recover history database.");
            }
        }
        public void Dispose() {if(handle!=IntPtr.Zero) {sqlite3_close(handle);handle=IntPtr.Zero;}}
    }
}
