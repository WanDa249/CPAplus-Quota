using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

internal sealed class RolloutReader : IDisposable
{
    private readonly string directory;
    private readonly Dictionary<string,string> extracted=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    private string decoder;
    private int nextFolder;

    internal RolloutReader(string home)
    {
        directory=Path.Combine(home,"rollout-read-"+Guid.NewGuid().ToString("N"));
    }

    internal string PlainPath(string path)
    {
        if(!path.EndsWith(".jsonl.zst",StringComparison.OrdinalIgnoreCase))return path;
        string output;
        if(extracted.TryGetValue(path,out output))return output;
        if(decoder==null) {
            Directory.CreateDirectory(directory);
            string tool=Path.Combine(directory,"zstd.exe");
            using(var input=typeof(RolloutReader).Assembly.GetManifestResourceStream("BundledTools.zstd.exe"))
            using(var file=File.Create(tool))
                input.CopyTo(file);
            decoder=tool;
        }
        var folder=Path.Combine(directory,(nextFolder++).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        var name=Path.GetFileName(path);
        output=Path.Combine(folder,name.Substring(0,name.Length-4));
        Transcode("-d",path,output);
        extracted.Add(path,output);
        return output;
    }

    internal void Compress(string plain,string output)
    {
        Transcode("",plain,output);
    }

    private void Transcode(string mode,string path,string output)
    {
        var start=new ProcessStartInfo(decoder,mode+" -q -o \""+output+"\" -- \""+path+"\"") {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=directory
        };
        try {
            using(var process=Process.Start(start)) {
                if(!process.WaitForExit(30000)) {
                    process.Kill();
                    process.WaitForExit();
                    throw new IOException("Compressed rollout decoding timed out.");
                }
                if(process.ExitCode!=0 || !File.Exists(output))throw new IOException("Compressed rollout could not be decoded.");
            }
        } catch(System.ComponentModel.Win32Exception error) {
            throw new IOException("Compressed rollout decoder could not start.",error);
        }
    }

    public void Dispose()
    {
        try { if(Directory.Exists(directory))Directory.Delete(directory,true); }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
    }
}
