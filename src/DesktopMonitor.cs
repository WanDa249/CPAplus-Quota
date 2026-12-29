using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal sealed class DesktopMonitor : IDisposable
{
    private readonly TaskbarStrip strip;
    private readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer {Interval=1000};
    private readonly System.Windows.Forms.Timer eventTimer=new System.Windows.Forms.Timer {Interval=35};
    private readonly System.Windows.Forms.Timer layerTimer=new System.Windows.Forms.Timer {Interval=45};
    private DateTime layerUntil;
    private bool restoreLayerPending;
    private readonly uint ownPid=(uint)Process.GetCurrentProcess().Id;
    private readonly DesktopFacts.WinEvent callback;
    private readonly List<IntPtr> hooks=new List<IntPtr>();
    private IntPtr taskbar;
    private IntPtr locationHook;
    private IntPtr reorderHook;
    private IntPtr frontLocationHook;
    private IntPtr trackedFrontHwnd;
    private uint trackedFrontThread;
    private int transientEmptyProbes;
    private List<DesktopFacts.ButtonRect> buttons;
    private List<Rectangle> lastRightObstacles;
    private Rectangle measuredBar,measuredTray;
    private bool measuring;
    private bool geometryDirty=true;
    private bool sessionLocked;
    private volatile bool disposed;
    private double probeMs;
    private string previousState;
    private DateTime measuredAt;
    private int geometryVersion;
    private long reconcileCount,windowEvents,reorderEvents,probeCount;
    private DateTime recordedAt;
    private List<DesktopFacts.CodexWindow> codexGui;
    private VisibilityMode mode=LoadMode();
    internal VisibilityMode Mode
    {
        get{return mode;}
        set {
            if(!Enum.IsDefined(typeof(VisibilityMode),value))throw new ArgumentOutOfRangeException("value");
            if(mode==value)return;
            using(var key=Registry.CurrentUser.CreateSubKey(Brand.SettingsPath))key.SetValue("DisplayMode",(int)value,RegistryValueKind.DWord);
            mode=value;
        }
    }
    private static VisibilityMode LoadMode()
    {
        using(var key=Registry.CurrentUser.OpenSubKey(Brand.SettingsPath)){
            int value;return key!=null&&int.TryParse(Convert.ToString(key.GetValue("DisplayMode")),out value)&&Enum.IsDefined(typeof(VisibilityMode),value)?(VisibilityMode)value:VisibilityMode.CodexRunning;
        }
    }
    internal static string VisibilityReason(VisibilityMode mode,IList<DesktopFacts.CodexWindow> windows,bool foreground)
    {
        if(mode==VisibilityMode.Hidden)return "user-hidden";
        if(mode==VisibilityMode.Always)return null;
        if(windows.Count==0)return "codex-closed";
        if(mode==VisibilityMode.CodexForeground&&!foreground)return "codex-not-foreground";
        if(mode==VisibilityMode.CodexNotMinimized&&windows.All(window=>window.minimized))return "codex-minimized";
        return null;
    }
    internal bool CodexRunning {get;private set;}
    internal event Action<bool> CodexRunningChanged;
    internal string TaskbarStatus {get;private set;}
    internal event Action<string> TaskbarStatusChanged;
    internal static string EvidenceDirectory;

    private void StartEventTimer()
    {
        if(!disposed&&!eventTimer.Enabled)eventTimer.Start();
    }
    private void SyncForegroundHook()
    {
        IntPtr front=DesktopFacts.GetForegroundWindow();
        uint pid=0;
        uint thread=front==IntPtr.Zero?0:DesktopFacts.GetWindowThreadProcessId(front,out pid);
        if(pid==ownPid){thread=0;front=IntPtr.Zero;}
        if(front==trackedFrontHwnd&&thread==trackedFrontThread)return;
        if(frontLocationHook!=IntPtr.Zero){DesktopFacts.UnhookWinEvent(frontLocationHook);frontLocationHook=IntPtr.Zero;}
        trackedFrontHwnd=front;trackedFrontThread=thread;
        if(thread!=0&&pid!=0)
            frontLocationHook=DesktopFacts.SetWinEventHook(0x800B,0x800B,IntPtr.Zero,callback,pid,thread,2);
    }
    internal DesktopMonitor(TaskbarStrip window)
    {
        strip=window;callback=OnWindowEvent;
        hooks.Add(DesktopFacts.SetWinEventHook(3,3,IntPtr.Zero,callback,0,0,2));
        hooks.Add(DesktopFacts.SetWinEventHook(0x16,0x17,IntPtr.Zero,callback,0,0,2));
        hooks.Add(DesktopFacts.SetWinEventHook(0x8000,0x8003,IntPtr.Zero,callback,0,0,2));
        hooks.Add(DesktopFacts.SetWinEventHook(0x8017,0x8018,IntPtr.Zero,callback,0,0,2));
        SystemEvents.DisplaySettingsChanged+=OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch+=OnSessionSwitch;
        SystemEvents.PowerModeChanged+=OnPowerModeChanged;
        eventTimer.Tick+=delegate {
            eventTimer.Stop();Reconcile();
            if(restoreLayerPending){
                if(strip.Visible&&taskbar!=IntPtr.Zero)strip.EnsureAboveTaskbar(taskbar);
                DateTime next=DateTime.UtcNow.AddMilliseconds(1200);
                if(next>layerUntil)layerUntil=next;
                if(!layerTimer.Enabled)layerTimer.Start();
            }
            restoreLayerPending=false;
        };
        layerTimer.Tick+=delegate {
            if(disposed||DateTime.UtcNow>=layerUntil){layerTimer.Stop();return;}
            if(taskbar==IntPtr.Zero||!DesktopFacts.IsWindowVisible(taskbar)||DesktopFacts.Cloaked(taskbar)){
                layerTimer.Stop();Reconcile();return;
            }
            DesktopFacts.Rect br;
            if(!DesktopFacts.GetWindowRect(taskbar,out br))return;
            IntPtr sh=strip.IsHandleCreated?strip.Handle:IntPtr.Zero;
            if(TaskbarOccluded(taskbar,br.Rectangle,strip.Visible?strip.Bounds:Rectangle.Empty,sh,ownPid)){
                if(strip.Visible){strip.Hide();Reconcile();}
                return;
            }
            if(!strip.Visible){Reconcile();return;}
            strip.EnsureAboveTaskbar(taskbar);
        };
        timer.Tick+=delegate { Reconcile(); };timer.Start();Reconcile();
    }
    private void OnWindowEvent(IntPtr hook,uint type,IntPtr hwnd,int obj,int child,uint thread,uint time)
    {
        if(disposed)return;
        if(hook==frontLocationHook){
            if(obj!=0||child!=0||hwnd!=trackedFrontHwnd)return;
            restoreLayerPending=true;StartEventTimer();return;
        }
        if(hook==reorderHook){
            if(DesktopFacts.GetAncestor(hwnd,2)!=taskbar)return;
            reorderEvents++;InvalidateGeometry(false);StartEventTimer();return;
        }
        if(hook==locationHook){
            // Ignore File Explorer folder window drags/resizes; only react to taskbar & its children.
            if(hwnd!=taskbar&&DesktopFacts.GetAncestor(hwnd,2)!=taskbar)return;
            if(hwnd==taskbar){
                DesktopFacts.Rect r;
                bool barChanged=!measuredBar.IsEmpty&&(!DesktopFacts.GetWindowRect(taskbar,out r)||r.Rectangle!=measuredBar);
                InvalidateGeometry(barChanged);
                restoreLayerPending=true;
            }else{
                InvalidateGeometry(false);
            }
            StartEventTimer();return;
        }
        if(obj!=0||child!=0)return;
        windowEvents++;
        uint pid;DesktopFacts.GetWindowThreadProcessId(hwnd,out pid);
        if(type!=3&&pid==ownPid)return;
        if(type==3||type==0x16||type==0x17||type==0x8017||type==0x8018){
            // Focus and cloak changes also fire for fullscreen, Start Menu, and dropdowns.
            restoreLayerPending=true;
            if(type==0x8017||type==0x8018)InvalidateGeometry(false);
            StartEventTimer();
            return;
        }
        if(hwnd==taskbar){
            InvalidateGeometry(true);restoreLayerPending=true;StartEventTimer();return;
        }
        if(type==0x8002||type==0x8000){
            if(!DesktopFacts.IsWindowVisible(hwnd)||DesktopFacts.GetAncestor(hwnd,2)!=hwnd)return;
            restoreLayerPending=true;
            if(DesktopFacts.AppWindow(hwnd))InvalidateGeometry(false);
        }else{
            restoreLayerPending=true;
            InvalidateGeometry(false);
        }
        // Out-of-context hooks run on the installing message-loop thread.
        StartEventTimer();
    }
    private void OnDisplaySettingsChanged(object sender,EventArgs e)
    {
        if(disposed)return;
        InvalidateGeometry(true);restoreLayerPending=true;
        layerUntil=DateTime.UtcNow.AddMilliseconds(1500);
        StartEventTimer();
    }
    private void OnSessionSwitch(object sender,SessionSwitchEventArgs e)
    {
        if(disposed)return;
        if(e.Reason==SessionSwitchReason.SessionLock){
            sessionLocked=true;layerTimer.Stop();strip.Hide();return;
        }
        if(e.Reason==SessionSwitchReason.SessionUnlock){
            sessionLocked=false;InvalidateGeometry(false);restoreLayerPending=true;
            layerUntil=DateTime.UtcNow.AddMilliseconds(2000);StartEventTimer();
        }
    }
    private void OnPowerModeChanged(object sender,PowerModeChangedEventArgs e)
    {
        if(disposed)return;
        if(e.Mode==PowerModes.Suspend){layerTimer.Stop();strip.Hide();return;}
        if(e.Mode==PowerModes.Resume){
            InvalidateGeometry(false);restoreLayerPending=true;
            layerUntil=DateTime.UtcNow.AddMilliseconds(2000);StartEventTimer();
        }
    }
    internal void OnTaskbarCreated()
    {
        if(disposed)return;
        InvalidateGeometry(true);restoreLayerPending=true;
        layerUntil=DateTime.UtcNow.AddMilliseconds(1500);
        StartEventTimer();
    }
    internal static bool Fullscreen(Rectangle bar)
    {
        IntPtr front=DesktopFacts.GetForegroundWindow();string cls=DesktopFacts.Class(front);
        if(front==IntPtr.Zero||cls=="Progman"||cls=="WorkerW"||cls=="Shell_TrayWnd"||cls=="Shell_SecondaryTrayWnd"||DesktopFacts.IsTransparentShellIslandClass(cls)||DesktopFacts.IsIconic(front)||DesktopFacts.Cloaked(front)||(DesktopFacts.GetWindowLong(front,-20)&0x20)!=0)return false;
        DesktopFacts.Rect r;if(!DesktopFacts.GetWindowRect(front,out r))return false;
        var screen=Screen.FromRectangle(bar);if(Screen.FromHandle(front).DeviceName!=screen.DeviceName)return false;
        return r.Left<=screen.Bounds.Left+2&&r.Top<=screen.Bounds.Top+2&&r.Right>=screen.Bounds.Right-2&&r.Bottom>=screen.Bounds.Bottom-2;
    }
    internal static bool TaskbarOccluded(IntPtr taskbar,Rectangle bar,Rectangle stripBounds,IntPtr ownStripHwnd,uint ownPid)
    {
        var screen=Screen.FromRectangle(bar).Bounds;
        if(DesktopFacts.IsTaskbarCoveredInZOrder(taskbar,screen,bar,stripBounds,ownStripHwnd,ownPid))return true;
        if(!Fullscreen(bar))return false;
        IntPtr front=DesktopFacts.GetForegroundWindow();
        // When Auto-Hide Taskbar is enabled, WorkingArea == Screen.Bounds so normal WS_MAXIMIZE windows
        // cover Screen.Bounds; allow the strip when Shell_TrayWnd has slid up above the maximized window.
        if(front!=IntPtr.Zero&&taskbar!=IntPtr.Zero&&(DesktopFacts.GetWindowLong(front,-16)&0x01000000)!=0&&DesktopFacts.IsAboveWindow(taskbar,front))
            return false;
        return true;
    }

    internal void Reconcile()
    {
        if(disposed)return;
        reconcileCount++;
        if(sessionLocked){layerTimer.Stop();strip.Hide();return;}
        SyncForegroundHook();
        bool codexForeground;var codex=DesktopFacts.CodexWindows(out codexForeground);
        codexGui=codex;
        bool running=codex.Count>0;
        timer.Interval=running||Mode==VisibilityMode.Always?1000:5000;
        if(CodexRunning!=running){CodexRunning=running;if(CodexRunningChanged!=null)CodexRunningChanged(running);}
        string visibilityReason=VisibilityReason(Mode,codex,codexForeground);
        if(visibilityReason!=null){
            layerTimer.Stop();strip.Hide();Record(visibilityReason,codex.Count,codexForeground,Rectangle.Empty,Rectangle.Empty,0);return;
        }
        IntPtr current=DesktopFacts.FindWindow("Shell_TrayWnd",null);
        DesktopFacts.Rect barRect=default(DesktopFacts.Rect),trayRect=default(DesktopFacts.Rect);
        IntPtr tray=DesktopFacts.FindWindowEx(current,IntPtr.Zero,"TrayNotifyWnd",null);
        bool ready=current!=IntPtr.Zero&&DesktopFacts.IsWindowVisible(current)&&!DesktopFacts.Cloaked(current)&&DesktopFacts.GetWindowRect(current,out barRect);
        if(tray!=IntPtr.Zero)DesktopFacts.GetWindowRect(tray,out trayRect);
        if(current!=taskbar){
            if(locationHook!=IntPtr.Zero)DesktopFacts.UnhookWinEvent(locationHook);
            if(reorderHook!=IntPtr.Zero)DesktopFacts.UnhookWinEvent(reorderHook);
            taskbar=current;InvalidateGeometry(true);uint explorer;DesktopFacts.GetWindowThreadProcessId(current,out explorer);
            locationHook=explorer==0?IntPtr.Zero:DesktopFacts.SetWinEventHook(0x800B,0x800B,IntPtr.Zero,callback,explorer,0,2);
            reorderHook=explorer==0?IntPtr.Zero:DesktopFacts.SetWinEventHook(0x8004,0x8004,IntPtr.Zero,callback,explorer,0,2);
        }
        IntPtr ownStripHwnd=strip.IsHandleCreated?strip.Handle:IntPtr.Zero;
        string reason=!ready?"taskbar-unavailable":barRect.Rectangle.Height>barRect.Rectangle.Width?"vertical-taskbar-unsupported":!DesktopFacts.ContainsWithTolerance(Screen.FromRectangle(barRect.Rectangle).Bounds,barRect.Rectangle,2)?"taskbar-hidden":TaskbarOccluded(current,barRect.Rectangle,strip.Visible?strip.Bounds:Rectangle.Empty,ownStripHwnd,ownPid)?"fullscreen":null;
        if(reason!=null){strip.Hide();Record(reason,codex.Count,codexForeground,barRect.Rectangle,trayRect.Rectangle,0);return;}
        var rightObstacles=DesktopFacts.TaskbarRightObstacles(current,barRect.Rectangle,ownStripHwnd);
        if(buttons!=null){
            if(measuredBar!=barRect.Rectangle)InvalidateGeometry(true);
            else if(measuredTray!=trayRect.Rectangle||lastRightObstacles==null||!lastRightObstacles.SequenceEqual(rightObstacles))InvalidateGeometry(false);
        }
        bool autoHideWatch=strip.Visible&&DesktopFacts.IsTaskbarAutoHide(current)&&!barRect.Rectangle.Contains(System.Windows.Forms.Cursor.Position);
        if(!measuring&&(geometryDirty||buttons==null||autoHideWatch||(DateTime.UtcNow-measuredAt).TotalSeconds>=30)){Measure(current,barRect.Rectangle,trayRect.Rectangle,rightObstacles);}
        if(buttons==null){strip.Hide();Record("measuring-space",codex.Count,codexForeground,barRect.Rectangle,trayRect.Rectangle,0);return;}
        int left,trayLeft;
        if(!TryFindTaskbarSpace(barRect.Rectangle,trayRect.Rectangle,buttons,rightObstacles,out left,out trayLeft)){
            InvalidateGeometry(true);
            strip.Hide();Record("space-unknown",codex.Count,codexForeground,barRect.Rectangle,trayRect.Rectangle,0);return;
        }
        bool shown=strip.Present(barRect.Rectangle,left,trayLeft,(int)DesktopFacts.GetDpiForWindow(current));
        if(shown&&strip.Visible)strip.EnsureAboveTaskbar(current);
        Record(shown?"shown":"no-space",codex.Count,codexForeground,barRect.Rectangle,trayRect.Rectangle,left);
    }

    private static bool IsTrayButton(DesktopFacts.ButtonRect button)
    {
        return button.id=="SystemTrayIcon"||button.id=="NotifyItemIcon";
    }

    internal static bool TryFindTaskbarSpace(Rectangle bar,Rectangle tray,IList<DesktopFacts.ButtonRect> buttons,out int occupiedRight,out int trayLeft)
    {
        return TryFindTaskbarSpace(bar,tray,buttons,null,out occupiedRight,out trayLeft);
    }

    internal static bool TryFindTaskbarSpace(Rectangle bar,Rectangle tray,IList<DesktopFacts.ButtonRect> buttons,IList<Rectangle> rightObstacles,out int occupiedRight,out int trayLeft)
    {
        occupiedRight=0;trayLeft=0;
        if(buttons==null||bar.IsEmpty)return false;
        var visible=buttons.Where(b=>b.width>0&&b.height>0&&b.x<bar.Right&&b.x+b.width>bar.Left&&Math.Min(b.y+b.height,bar.Bottom)-Math.Max(b.y,bar.Top)>=Math.Min(8.0,b.height*0.5)).ToArray();
        bool nativeTray=tray.Width>0&&tray.Left>bar.Left&&tray.Left<bar.Right&&tray.Bottom>bar.Top&&tray.Top<bar.Bottom;
        // Some Windows 11 taskbars expose the notification area only through UI Automation.
        int rightLimit=nativeTray?tray.Left:bar.Right;
        trayLeft=(int)Math.Floor(visible.Where(IsTrayButton).Select(b=>b.x).DefaultIfEmpty(rightLimit).Min());
        trayLeft=Math.Min(rightLimit,trayLeft);
        if(rightObstacles!=null) {
            foreach(var obs in rightObstacles) {
                if(obs.Width>0&&obs.Right>bar.Left&&obs.Left<trayLeft&&obs.Top<bar.Bottom&&obs.Bottom>bar.Top)
                    trayLeft=Math.Min(trayLeft,obs.Left);
            }
        }
        if(trayLeft<=bar.Left||trayLeft>=bar.Right)return false;
        int boundary=trayLeft;
        var occupied=visible.Where(b=>!IsTrayButton(b)&&b.x<boundary).ToArray();
        if(occupied.Any(b=>b.x<bar.Left-2||b.x+b.width>=boundary) ||
           visible.Any(b=>b.x>=boundary&&b.id!=null&&b.id.StartsWith("Appid:",StringComparison.Ordinal)))return false;
        if(occupied.Length==0||(!nativeTray&&!occupied.Any(b=>b.id!=null&&b.id.StartsWith("Appid:",StringComparison.Ordinal))))return false;
        occupiedRight=(int)Math.Ceiling(occupied.Max(b=>b.x+b.width));
        return occupiedRight<trayLeft;
    }

    private async void Measure(IntPtr bar,Rectangle br,Rectangle tr,List<Rectangle> obstacles)
    {
        measuring=true;probeCount++;var watch=Stopwatch.StartNew();int version=geometryVersion;
        List<DesktopFacts.ButtonRect> found=null;
        try {found=await Task.Run(()=>DesktopFacts.ButtonFacts(bar));}
        catch(ElementNotAvailableException){}
        catch(System.Runtime.InteropServices.COMException){}
        catch(InvalidOperationException){}
        finally{probeMs=watch.Elapsed.TotalMilliseconds;measuring=false;}
        if(disposed||taskbar!=bar)return;
        if(version!=geometryVersion){if(geometryDirty)Reconcile();return;}
        if(found==null||(found.Count==0&&buttons!=null&&strip.Visible&&br==measuredBar&&transientEmptyProbes<2)){
            transientEmptyProbes++;geometryDirty=true;StartEventTimer();return;
        }
        transientEmptyProbes=0;
        buttons=found;lastRightObstacles=obstacles;
        geometryDirty=false;measuredBar=br;measuredTray=tr;measuredAt=DateTime.UtcNow;
        Reconcile();
    }

    private void Record(string reason,int codex,bool foreground,Rectangle bar,Rectangle tray,int occupiedRight)
    {
        string status;
        switch(reason){
            case "shown": status="额度已显示在任务栏。"; break;
            case "codex-closed": status="在等待 Codex 桌面启动。也可选「始终显示」。"; break;
            case "codex-not-foreground": status="切回 Codex 桌面后显示额度。"; break;
            case "codex-minimized": status="还原 Codex 窗口后显示额度。"; break;
            case "user-hidden": status="已按你的设置隐藏任务栏额度。"; break;
            case "fullscreen": status="退出全屏后恢复显示额度。"; break;
            case "taskbar-hidden": status="任务栏展开时显示额度。"; break;
            case "no-space": status="任务栏空间不足，可从托盘图标查看额度。"; break;
            case "measuring-space": status="正在检查任务栏显示位置…"; break;
            default: status="暂时找不到可用位置，可从托盘图标查看额度。"; break;
        }
        if(TaskbarStatus!=status){
            TaskbarStatus=status;
            if(TaskbarStatusChanged!=null)TaskbarStatusChanged(status);
        }
        if(EvidenceDirectory==null)return;
        string signature=reason+"|"+Mode+"|"+codex+"|"+foreground+"|"+bar+"|"+tray+"|"+strip.Bounds+"|"+strip.CurrentText+"|"+codexGui.Any(w=>w.minimized);
        if(signature==previousState&&(DateTime.UtcNow-recordedAt).TotalSeconds<1)return;
        recordedAt=DateTime.UtcNow;
        var state=new {time=DateTimeOffset.Now.ToString("o"),reason=reason,mode=Mode.ToString(),codexWindows=codex,codexGui=codexGui,codexForeground=foreground,taskbar=bar,tray=tray,occupiedRight=occupiedRight,overlay=strip.Bounds,overlayVisible=strip.Visible,text=strip.CurrentText,alias=strip.SelectedAlias,probeMs=probeMs,foregroundHwnd=DesktopFacts.GetForegroundWindow().ToInt64(),reconcileCount=reconcileCount,windowEvents=windowEvents,reorderEvents=reorderEvents,probeCount=probeCount};
        string json=new JavaScriptSerializer().Serialize(state);
        File.WriteAllText(Path.Combine(EvidenceDirectory,"state.json"),json);
        if(signature!=previousState){File.AppendAllText(Path.Combine(EvidenceDirectory,"transitions.jsonl"),json+Environment.NewLine);previousState=signature;}
    }
    private void InvalidateGeometry(bool boundsChanged=false)
    {
        geometryVersion++;geometryDirty=true;
        if(boundsChanged){buttons=null;transientEmptyProbes=0;strip.Hide();}
    }
    public void Dispose(){if(disposed)return;disposed=true;SystemEvents.DisplaySettingsChanged-=OnDisplaySettingsChanged;SystemEvents.SessionSwitch-=OnSessionSwitch;SystemEvents.PowerModeChanged-=OnPowerModeChanged;timer.Stop();timer.Dispose();eventTimer.Dispose();layerTimer.Dispose();if(frontLocationHook!=IntPtr.Zero)DesktopFacts.UnhookWinEvent(frontLocationHook);if(locationHook!=IntPtr.Zero)DesktopFacts.UnhookWinEvent(locationHook);if(reorderHook!=IntPtr.Zero)DesktopFacts.UnhookWinEvent(reorderHook);foreach(var hook in hooks)if(hook!=IntPtr.Zero)DesktopFacts.UnhookWinEvent(hook);}
}
