using System;
using System.IO;
using System.Reflection;
using System.Windows.Media;

internal static class UiFonts
{
    private static readonly string directory=EnsureBundledFonts();
    internal static readonly FontFamily Popup=new FontFamily(new Uri(directory+Path.DirectorySeparatorChar),"./#Source Han Sans CN");
    internal static readonly FontFamily IconFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
    internal static readonly string AppVersion=ReadAppVersion();

    private static string ReadAppVersion()
    {
        var attr=(AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(typeof(UiFonts).Assembly,typeof(AssemblyInformationalVersionAttribute));
        if(attr!=null&&!string.IsNullOrWhiteSpace(attr.InformationalVersion))return attr.InformationalVersion.Trim();
        var v=typeof(UiFonts).Assembly.GetName().Version;
        return v==null?"0.1.53-beta":v.ToString(3);
    }

    private static string EnsureBundledFonts()
    {
        // WPF loads the bundled OTFs from a private user directory; skip redundant GDI font collections.
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CPAplusQuota","Fonts","source-han-sans-a4f7cf94edfb");
        Directory.CreateDirectory(folder);
        foreach(string file in new[]{"SourceHanSansCN-Regular.otf","SourceHanSansCN-Medium.otf","LICENSE.txt","THIRD_PARTY_NOTICES-v0.1.3-beta.txt"}){
            string destination=Path.Combine(folder,file);
            if(File.Exists(destination))continue;
            string temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var input=typeof(UiFonts).Assembly.GetManifestResourceStream("BundledFonts."+file))
                using(var output=File.Create(temporary))input.CopyTo(output);
                File.Move(temporary,destination);
            } finally {if(File.Exists(temporary))File.Delete(temporary);}
        }
        return folder;
    }
}
