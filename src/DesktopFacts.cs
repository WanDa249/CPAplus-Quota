using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

internal static class DesktopFacts
{
    internal sealed class ButtonRect { public string id; public double x,y,width,height; }
    internal sealed class CodexWindow { public long hwnd;public uint pid;public bool minimized,cloaked;public string windowClass; }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left,Top,Right,Bottom; public Rectangle Rectangle { get { return Rectangle.FromLTRB(Left,Top,Right,Bottom); } } }
    internal delegate bool EnumProc(IntPtr hwnd,IntPtr parameter);
    internal delegate void WinEvent(IntPtr hook,uint type,IntPtr hwnd,int objectId,int childId,uint thread,uint time);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern IntPtr FindWindow(string cls,string title);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string title);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumProc callback,IntPtr parameter);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr hwnd,uint command);
    [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] internal static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(IntPtr hwnd,int command);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern IntPtr MonitorFromPoint(Point pt,uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmonitor,int dpiType,out uint dpiX,out uint dpiY);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern int GetClassName(IntPtr hwnd,StringBuilder text,int size);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int size);
    [StructLayout(LayoutKind.Sequential)] private struct AppBarData { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public Rect rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] private static extern uint SHAppBarMessage(uint dwMessage,ref AppBarData pData);
    [DllImport("user32.dll")] internal static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,WinEvent callback,uint pid,uint thread,uint flags);
    [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);

    internal static double MonitorScale(Point point)
    {
        try {
            IntPtr monitor=MonitorFromPoint(point,2); // MONITOR_DEFAULTTONEAREST
            if(monitor!=IntPtr.Zero) {
                uint dx,dy;
                if(GetDpiForMonitor(monitor,0,out dx,out dy)==0&&dx>=96)return 96.0/dx;
            }
        } catch(DllNotFoundException) { }
        catch(EntryPointNotFoundException) { }
        return 1.0;
    }

    internal static double WindowScale(IntPtr hwnd)
    {
        try {
            if(hwnd!=IntPtr.Zero) {
                uint dpi=GetDpiForWindow(hwnd);
                if(dpi>=96)return 96.0/dpi;
            }
        } catch(DllNotFoundException) { }
        catch(EntryPointNotFoundException) { }
        return 1.0;
    }
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern int GetPackageFamilyName(IntPtr process,ref uint size,StringBuilder name);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder path,ref uint size);
    private const string CodexFamily="OpenAI.Codex_2p2nqsd0c76g0";
    private static readonly string WindowsAppsRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps");

    internal static string Class(IntPtr hwnd) { var s=new StringBuilder(256);GetClassName(hwnd,s,s.Capacity);return s.ToString(); }
    internal static string Title(IntPtr hwnd) { var s=new StringBuilder(256);GetWindowText(hwnd,s,s.Capacity);return s.ToString(); }
    internal static bool Cloaked(IntPtr hwnd) { int value;return DwmGetWindowAttribute(hwnd,14,out value,4)==0 && value!=0; }
    internal static bool IsTaskbarAutoHide(IntPtr taskbar)
    {
        var abd=new AppBarData { cbSize=Marshal.SizeOf(typeof(AppBarData)),hWnd=taskbar };
        return (SHAppBarMessage(4,ref abd)&1)!=0;
    }
    internal static bool ContainsWithTolerance(Rectangle container,Rectangle inner,int tolerance)
    {
        return !container.IsEmpty&&!inner.IsEmpty&&
            inner.Left>=container.Left-tolerance&&
            inner.Top>=container.Top-tolerance&&
            inner.Right<=container.Right+tolerance&&
            inner.Bottom<=container.Bottom+tolerance;
    }
    internal static bool IsTransparentShellIslandClass(string windowClass)
    {
        return windowClass=="Windows.UI.Core.CoreWindow"||
            windowClass=="XamlExplorerHostIslandWindow"||
            windowClass=="Wnd_StartFeed"||
            windowClass=="MultitaskingViewFrame"||
            windowClass=="ForegroundStaging";
    }
    internal static bool IsQuotaStripTitle(string title)
    {
        return !string.IsNullOrEmpty(title)&&title.EndsWith(" 任务栏额度",StringComparison.Ordinal);
    }
    internal static bool CoversRect(Rectangle windowRect,Rectangle targetRect,int tolerance)
    {
        return !targetRect.IsEmpty&&
            windowRect.Left<=targetRect.Left+tolerance&&
            windowRect.Top<=targetRect.Top+tolerance&&
            windowRect.Right>=targetRect.Right-tolerance&&
            windowRect.Bottom>=targetRect.Bottom-tolerance;
    }
    internal static bool IsOccludingWindowAboveTaskbar(Rectangle screenBounds,Rectangle bar,Rectangle stripBounds,bool visible,bool iconic,bool cloaked,int exStyle,string windowClass,Rectangle windowBounds)
    {
        if(!visible||iconic||cloaked||windowBounds.Width<=0||windowBounds.Height<=0)return false;
        if((exStyle&0x20)!=0)return false; // WS_EX_TRANSPARENT click-through overlay
        if(windowClass=="Progman"||windowClass=="WorkerW"||windowClass=="Shell_TrayWnd"||windowClass=="Shell_SecondaryTrayWnd"||windowClass=="SysShadow"||windowClass=="tooltips_class32")return false;
        if(IsTransparentShellIslandClass(windowClass))return false;
        if(CoversRect(windowBounds,screenBounds,2)||CoversRect(windowBounds,bar,2))return true;
        // Non-topmost window sitting above a demoted Shell_TrayWnd indicates fullscreen/game coverage.
        if((exStyle&0x8)==0&&windowBounds.IntersectsWith(stripBounds.IsEmpty?bar:stripBounds))return true;
        return false;
    }
    internal static IntPtr FindTaskbarAnchorInsertAfter(IntPtr stripHwnd,IntPtr taskbar,out bool alreadyAnchored)
    {
        alreadyAnchored=false;
        if(stripHwnd==IntPtr.Zero||taskbar==IntPtr.Zero)return new IntPtr(-1);
        IntPtr lowestVisibleAbove=IntPtr.Zero;
        IntPtr cur=taskbar;
        for(int i=0;i<512&&(cur=GetWindow(cur,3))!=IntPtr.Zero;i++){
            if(cur==stripHwnd){
                if(lowestVisibleAbove==IntPtr.Zero){alreadyAnchored=true;return IntPtr.Zero;}
                return lowestVisibleAbove;
            }
            if(!IsWindowVisible(cur)||IsIconic(cur))continue;
            int ex=GetWindowLong(cur,-20);
            if((ex&0x20)!=0||(ex&0x8)==0)continue;
            Rect raw;
            if(!GetWindowRect(cur,out raw)||raw.Right<=raw.Left||raw.Bottom<=raw.Top)continue;
            if(Cloaked(cur))continue;
            string cls=Class(cur);
            if(cls=="tooltips_class32"||cls=="SysShadow"||cls=="IME"||cls=="MSCTFIME UI")continue;
            if(IsQuotaStripTitle(Title(cur)))continue;
            if(lowestVisibleAbove==IntPtr.Zero)lowestVisibleAbove=cur;
        }
        return lowestVisibleAbove!=IntPtr.Zero?lowestVisibleAbove:new IntPtr(-1);
    }
    internal static bool IsAboveWindow(IntPtr target,IntPtr reference)
    {
        if(target==IntPtr.Zero||reference==IntPtr.Zero||target==reference)return false;
        IntPtr cur=reference;
        for(int i=0;i<512&&(cur=GetWindow(cur,3))!=IntPtr.Zero;i++)
            if(cur==target)return true;
        return false;
    }
    internal static bool IsTaskbarCoveredInZOrder(IntPtr taskbar,Rectangle screenBounds,Rectangle bar,Rectangle stripBounds,IntPtr ownStripHwnd,uint ownPid)
    {
        if(taskbar==IntPtr.Zero||bar.IsEmpty)return false;
        IntPtr cur=taskbar;
        for(int i=0;i<512&&(cur=GetWindow(cur,3))!=IntPtr.Zero;i++){
            if(cur==ownStripHwnd||!IsWindowVisible(cur)||IsIconic(cur))continue;
            if(ownPid!=0){uint pid;GetWindowThreadProcessId(cur,out pid);if(pid==ownPid)continue;}
            int ex=GetWindowLong(cur,-20);
            if((ex&0x20)!=0)continue;
            Rect raw;
            if(!GetWindowRect(cur,out raw))continue;
            if(Cloaked(cur))continue;
            if(IsOccludingWindowAboveTaskbar(screenBounds,bar,stripBounds,true,false,false,ex,Class(cur),raw.Rectangle))return true;
        }
        return false;
    }
    internal static bool AppWindow(IntPtr hwnd)
    {
        int style=GetWindowLong(hwnd,-16),extended=GetWindowLong(hwnd,-20);
        return GetAncestor(hwnd,2)==hwnd&&GetWindow(hwnd,4)==IntPtr.Zero&&(extended&0x80)==0&&((style&0xC40000)!=0||(extended&0x40000)!=0);
    }
    internal static bool CodexProcess(uint pid)
    {
        IntPtr process=OpenProcess(0x1000,false,pid);if(process==IntPtr.Zero)return false;
        try { return HasCodexPackage(process); }
        finally { CloseHandle(process); }
    }

    private static bool HasCodexPackage(IntPtr process)
    {
        uint length=0;
        GetPackageFamilyName(process,ref length,null);
        if(length==0)return false;
        var name=new StringBuilder((int)length);
        return GetPackageFamilyName(process,ref length,name)==0&&String.Equals(name.ToString(),CodexFamily,StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsInstalledCodexImage(string path)
    {
        return IsInstalledCodexImage(path,WindowsAppsRoot);
    }

    internal static bool IsInstalledCodexImage(string path,string windowsApps)
    {
        if(String.IsNullOrEmpty(path)||!Path.IsPathRooted(path))return false;
        string name=Path.GetFileName(path), app=Path.GetDirectoryName(path);
        if(!String.Equals(name,"ChatGPT.exe",StringComparison.OrdinalIgnoreCase)&&!String.Equals(name,"Codex.exe",StringComparison.OrdinalIgnoreCase))return false;
        if(!String.Equals(Path.GetFileName(app),"app",StringComparison.OrdinalIgnoreCase))return false;
        string package=Path.GetDirectoryName(app);
        if(!String.Equals(Path.GetDirectoryName(package),windowsApps,StringComparison.OrdinalIgnoreCase))return false;
        var parts=Path.GetFileName(package).Split('_');
        Version version;
        return parts.Length==5&&String.Equals(parts[0],"OpenAI.Codex",StringComparison.OrdinalIgnoreCase)&&
            Version.TryParse(parts[1],out version)&&parts[3]==""&&String.Equals(parts[4],"2p2nqsd0c76g0",StringComparison.OrdinalIgnoreCase);
    }

    internal static bool CodexDesktopProcess(uint pid)
    {
        IntPtr process=OpenProcess(0x1000,false,pid);
        if(process==IntPtr.Zero)return false;
        try {
            if(HasCodexPackage(process))return true;
            var path=new StringBuilder(1024);
            uint size=(uint)path.Capacity;
            return QueryFullProcessImageName(process,0,path,ref size)&&IsInstalledCodexImage(path.ToString(),WindowsAppsRoot);
        } finally {CloseHandle(process);}
    }

    internal static bool IsCodexWindowCandidate(bool visible,bool minimized,int extended,Rectangle bounds)
    {
        return (visible||minimized)&&(extended&0x08000080)==0&&(minimized||(bounds.Width>=100&&bounds.Height>=80));
    }

    internal static List<CodexWindow> CodexWindows(out bool foreground)
    {
        var windows=new List<CodexWindow>();var pids=new HashSet<uint>();
        var recognized=new Dictionary<uint,bool>();
        EnumWindows(delegate(IntPtr hwnd,IntPtr ignored){
            bool minimized=IsIconic(hwnd),visible=IsWindowVisible(hwnd);
            if(!visible&&!minimized)return true;
            Rect rect;
            if(!GetWindowRect(hwnd,out rect)||!IsCodexWindowCandidate(visible,minimized,GetWindowLong(hwnd,-20),rect.Rectangle))return true;
            uint pid;GetWindowThreadProcessId(hwnd,out pid);
            bool codex;
            if(!recognized.TryGetValue(pid,out codex))recognized[pid]=codex=CodexDesktopProcess(pid);
            if(!codex)return true;
            pids.Add(pid);windows.Add(new CodexWindow { hwnd=hwnd.ToInt64(),pid=pid,minimized=minimized,cloaked=Cloaked(hwnd),windowClass=Class(hwnd) });return true;
        },IntPtr.Zero);
        IntPtr front=GetForegroundWindow();
        uint frontPid;GetWindowThreadProcessId(front,out frontPid);foreground=pids.Contains(frontPid);
        return windows;
    }

    internal static List<ButtonRect> ButtonFacts(IntPtr taskbar)
    {
        var buttons=new List<ButtonRect>();
        var request=new CacheRequest();request.Add(AutomationElement.BoundingRectangleProperty);request.Add(AutomationElement.AutomationIdProperty);request.Add(AutomationElement.IsOffscreenProperty);
        request.AutomationElementMode=AutomationElementMode.None;
        var root=AutomationElement.FromHandle(taskbar);
        using(request.Activate()) {
            var elements=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button));
            foreach(AutomationElement e in elements){var r=e.Cached.BoundingRectangle;if(e.Cached.IsOffscreen||r.IsEmpty||r.Width<1)continue;buttons.Add(new ButtonRect {id=e.Cached.AutomationId,x=r.X,y=r.Y,width=r.Width,height=r.Height});}
        }
        return buttons;
    }

    internal static List<Rectangle> TaskbarRightObstacles(IntPtr taskbar,Rectangle bar,IntPtr ownHwnd)
    {
        var obstacles=new List<Rectangle>();
        if(taskbar==IntPtr.Zero||bar.IsEmpty)return obstacles;
        IntPtr rebar=FindWindowEx(taskbar,IntPtr.Zero,"ReBarWindow32",null);
        IntPtr taskSw=rebar==IntPtr.Zero?IntPtr.Zero:FindWindowEx(rebar,IntPtr.Zero,"MSTaskSwWClass",null);
        Rect taskSwRaw;
        Rectangle taskSwRect=taskSw!=IntPtr.Zero&&IsWindowVisible(taskSw)&&GetWindowRect(taskSw,out taskSwRaw)?taskSwRaw.Rectangle:Rectangle.Empty;
        int minLeft=taskSwRect.Width>0?taskSwRect.Right-4:bar.Left+bar.Width/2;
        int rootMinLeft=Math.Min(minLeft,bar.Left+bar.Width/2);
        int maxWidth=(int)(bar.Width*0.7);
        Action<IntPtr,bool> scanParent=(parent,isTaskbarRoot)=>{
            if(parent==IntPtr.Zero)return;
            int threshold=isTaskbarRoot?rootMinLeft:minLeft;
            IntPtr child=IntPtr.Zero;
            while((child=FindWindowEx(parent,child,null,null))!=IntPtr.Zero) {
                if(child==ownHwnd||child==rebar||child==taskSw||!IsWindowVisible(child))continue;
                if(isTaskbarRoot) {
                    string cls=Class(child);
                    if(cls=="TrayNotifyWnd"||cls=="Start"||cls=="TrayShowDesktopButtonWClass"||
                       cls=="Windows.UI.Composition.DesktopWindowContentBridge"||cls=="Windows.UI.Core.CoreWindow")continue;
                }
                Rect raw;
                if(!GetWindowRect(child,out raw))continue;
                var r=raw.Rectangle;
                if(r.Width<=0||r.Height<=0||r.Width>=maxWidth)continue;
                if(r.Bottom<=bar.Top||r.Top>=bar.Bottom)continue;
                if(r.Left>=threshold&&r.Left<bar.Right)obstacles.Add(r);
            }
        };
        scanParent(rebar,false);
        scanParent(taskbar,true);
        // Detect top-level taskbar-docked widgets (e.g., TrafficMonitor or sibling quota brand).
        uint ownPid=(uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        IntPtr cur=taskbar;
        for(int i=0;i<512&&(cur=GetWindow(cur,3))!=IntPtr.Zero;i++){
            if(cur==ownHwnd||!IsWindowVisible(cur)||IsIconic(cur))continue;
            if(ownHwnd!=IntPtr.Zero){uint pid;GetWindowThreadProcessId(cur,out pid);if(pid==ownPid)continue;}
            if((GetWindowLong(cur,-20)&0x20)!=0)continue;
            Rect raw;
            if(!GetWindowRect(cur,out raw))continue;
            var r=raw.Rectangle;
            if(r.Width<16||r.Width>bar.Width/3||r.Height<=0||r.Height>bar.Height+8||r.Top<bar.Top-4||r.Bottom>bar.Bottom+4||r.Left<rootMinLeft||r.Right>bar.Right+4)continue;
            if(Cloaked(cur))continue;
            string title=Title(cur);
            if(IsQuotaStripTitle(title)){
                // Deterministic side-by-side coexistence: CPAplusQuota keeps tray-adjacent slot; SwitchboxQuota yields left.
                if(!Brand.CpaOnly)obstacles.Add(r);
            }else{
                obstacles.Add(r);
            }
        }
        return obstacles;
    }

    internal static object Diagnose()
    {
        IntPtr bar=FindWindow("Shell_TrayWnd",null),tray=FindWindowEx(bar,IntPtr.Zero,"TrayNotifyWnd",null);
        Rect br,tr;GetWindowRect(bar,out br);GetWindowRect(tray,out tr);bool foreground;
        return new {taskbar=br.Rectangle,tray=tr.Rectangle,rightObstacles=TaskbarRightObstacles(bar,br.Rectangle,IntPtr.Zero),dpi=bar==IntPtr.Zero?0:GetDpiForWindow(bar),codexWindows=CodexWindows(out foreground),codexForeground=foreground,buttons=ButtonFacts(bar)};
    }
}
