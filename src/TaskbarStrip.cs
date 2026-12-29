using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GdiColor = System.Drawing.Color;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;
using MediaRect = System.Windows.Rect;

internal enum VisibilityMode { CodexRunning, CodexForeground, Always, CodexNotMinimized, Hidden }

internal sealed class TaskbarStrip : Form
{
    internal const TextRenderingHint TextHint=TextRenderingHint.AntiAlias;
    [StructLayout(LayoutKind.Sequential)] private struct WinPoint { public int X,Y; public WinPoint(int x,int y){X=x;Y=y;} }
    [StructLayout(LayoutKind.Sequential)] private struct LayerSize { public int Width,Height; public LayerSize(int w,int h){Width=w;Height=h;} }
    [StructLayout(LayoutKind.Sequential,Pack=1)] private struct Blend { public byte Operation,Flags,Alpha,Format; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfoHeader {
        public uint biSize; public int biWidth,biHeight; public ushort biPlanes,biBitCount;
        public uint biCompression,biSizeImage; public int biXPelsPerMeter,biYPelsPerMeter;
        public uint biClrUsed,biClrImportant;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc,ref BitmapInfoHeader pbmi,uint iUsage,out IntPtr ppvBits,IntPtr hSection,uint dwOffset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc,IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd,IntPtr screen,ref WinPoint destination,ref LayerSize size,IntPtr source,ref WinPoint origin,uint color,ref Blend blend,uint flags);
    private readonly ToolTip tooltip=new ToolTip { AutoPopDelay=25000,InitialDelay=500,ReshowDelay=100 };
    internal event EventHandler DetailsRequested;
    internal event Action<System.Drawing.Point> ContextMenuRequested;
    internal event Action<string> AccountSelected;
    private QuotaResult data;
    private string error="正在查询额度…",selected;
    private Rectangle lastBounds,lastBar;
    private int lastFreeLeft,lastTrayLeft,lastDpi;
    private string lastText;
    private CodexRunMode codexRunMode = CodexRunMode.Stopped;
    private bool hovered,popupOpen,lastLight,lastShowDot,cachedLightTheme;
    private float pillLevel,lastPillLevel=-1f;
    private readonly Timer pillTimer=new Timer {Interval=24};
    private string paintedText,paintedAlias;
    private readonly Timer transition=new Timer {Interval=16};
    private readonly Stopwatch transitionClock=new Stopwatch();
    private byte[] transitionPixels;
    private Rectangle transitionBounds;
    private static readonly Typeface taskbarTypeface=new Typeface(UiFonts.Popup,FontStyles.Normal,FontWeights.Medium,FontStretches.Normal);
    private static readonly SolidColorBrush hitCanvasBrush=CreateFrozenBrush(MediaColor.FromArgb(1,0,0,0));
    internal string CurrentText {get;private set;}
    internal QuotaResult CurrentData {get{return data;}}
    internal string SelectedAlias { get { var a=Account();return a==null?null:a.alias; } }

    private static SolidColorBrush CreateFrozenBrush(MediaColor c){var b=new SolidColorBrush(c);b.Freeze();return b;}
    private static bool ReadSystemLightTheme()
    {
        return object.Equals(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","SystemUsesLightTheme",1),1);
    }

    internal TaskbarStrip()
    {
        cachedLightTheme=ReadSystemLightTheme();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged+=OnThemeChanged;
        Text=Brand.Name+" 任务栏额度";FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;
        AutoScaleMode=AutoScaleMode.None;
        MouseUp+=delegate(object sender,MouseEventArgs e){
            if(!ClientRectangle.Contains(e.Location))return;
            if(e.Button==MouseButtons.Left&&DetailsRequested!=null)DetailsRequested(this,EventArgs.Empty);
            else if(e.Button==MouseButtons.Right&&ContextMenuRequested!=null)ContextMenuRequested(System.Windows.Forms.Cursor.Position);
        };
        MouseEnter+=delegate {if(!hovered){hovered=true;StartPillAnimation();}};
        MouseLeave+=delegate {if(hovered){hovered=false;StartPillAnimation();}};
        pillTimer.Tick+=delegate {
            float target=popupOpen?1f:hovered?0.72f:0f;
            if(!Visible||!System.Windows.SystemParameters.ClientAreaAnimation){pillLevel=target;pillTimer.Stop();RepaintSurface();return;}
            // Smooth exponential ease-out velocity curve (like macOS/WinUI Composition)
            pillLevel+=(target-pillLevel)*0.36f;
            if(Math.Abs(target-pillLevel)<0.015f){pillLevel=target;pillTimer.Stop();}
            RepaintSurface();
        };
        transition.Tick+=delegate {
            if(!Visible||transitionPixels==null){StopTransition();lastText=null;return;}
            byte alpha=TransitionAlpha(transitionClock.Elapsed.TotalMilliseconds);
            PaintPremultipliedLayer(transitionPixels,transitionBounds,alpha);
            if(alpha==255)StopTransition();
        };
        var handle=Handle;
    }
    private void OnThemeChanged(object sender,Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        cachedLightTheme=ReadSystemLightTheme();
        if(!IsDisposed&&IsHandleCreated)BeginInvoke(new Action(delegate {if(!IsDisposed){lastText=null;RepaintSurface();}}));
    }
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {get{var p=base.CreateParams;p.ExStyle|=0x80000|0x8000000|0x80|0x8;return p;}}
    protected override void WndProc(ref Message m){if(m.Msg==0x21){m.Result=new IntPtr(3);return;}base.WndProc(ref m);}
    internal void SyncHoverState()
    {
        if(hovered&&(!Visible||!Bounds.Contains(System.Windows.Forms.Cursor.Position))){
            hovered=false;tooltip.Hide(this);StartPillAnimation();
        }
    }
    internal void RestoreLayer(){EnsureAboveTaskbar(DesktopFacts.FindWindow("Shell_TrayWnd",null));}
    internal void EnsureAboveTaskbar(IntPtr taskbar)
    {
        SyncHoverState();
        if(!Visible||!IsHandleCreated)return;
        if(taskbar!=IntPtr.Zero){
            bool alreadyAnchored;
            DesktopFacts.FindTaskbarAnchorInsertAfter(Handle,taskbar,out alreadyAnchored);
            if(alreadyAnchored)return;
        }
        PlaceAboveTaskbar(taskbar,Rectangle.Empty,true);
    }
    private void PlaceAboveTaskbar(IntPtr taskbar,Rectangle bounds,bool zOnly)
    {
        uint flags=0x10|0x200|(zOnly?(uint)(0x1|0x2):0x40);
        if((DesktopFacts.GetWindowLong(Handle,-20)&0x8)==0)
            DesktopFacts.SetWindowPos(Handle,new IntPtr(-1),bounds.X,bounds.Y,bounds.Width,bounds.Height,flags);
        if(taskbar!=IntPtr.Zero&&(DesktopFacts.GetWindowLong(taskbar,-20)&0x8)!=0){
            bool alreadyAnchored;
            IntPtr insertAfter=DesktopFacts.FindTaskbarAnchorInsertAfter(Handle,taskbar,out alreadyAnchored);
            if(alreadyAnchored){
                if(!zOnly)DesktopFacts.SetWindowPos(Handle,IntPtr.Zero,bounds.X,bounds.Y,bounds.Width,bounds.Height,flags|0x4);
                return;
            }
            if(DesktopFacts.SetWindowPos(Handle,insertAfter,bounds.X,bounds.Y,bounds.Width,bounds.Height,flags))
                return;
        }
        DesktopFacts.SetWindowPos(Handle,new IntPtr(-1),bounds.X,bounds.Y,bounds.Width,bounds.Height,flags);
    }

    internal void SetCodexRunMode(CodexRunMode mode)
    {
        if(codexRunMode==mode)return;
        codexRunMode=mode;
        UpdateData(data,error);
    }

    internal void UpdateData(QuotaResult next,string failure)
    {
        string previous=selected;
        data=next;error=failure;
        var a=Account();
        string modeLine=codexRunMode==CodexRunMode.Team?("当前模式："+(Brand.CpaOnly?"CPA Codex":"团队 Codex")):(codexRunMode==CodexRunMode.Official?"当前模式：个人 Codex":null);
        if(a==null){tooltip.SetToolTip(this,modeLine==null?(failure??"当前无绑定账号"):((failure??"当前无绑定账号")+"\n"+modeLine));return;}
        selected=a.alias;
        if(previous!=selected&&AccountSelected!=null)AccountSelected(selected);
        var text=new StringBuilder(AccountNames.Label(a)+"\n");
        if(modeLine!=null)text.Append(modeLine+"\n");
        if(!string.IsNullOrEmpty(failure))text.Append(failure+" · 显示上次结果\n");
        text.Append(a.personalQuota?AccountPresentation.State(a):a.frozen?"已冻结":a.disabled?"已停用":a.available?"可用":"当前不可用");
        if(a.stale)text.Append(" · 额度信息已过期");
        if(a.cacheStatus=="error")text.Append(" · 最近查询失败");
        if(a.fiveHour!=null)text.Append("\n五小时重置 "+Theme.Time(a.fiveHour.resetAt));
        if(a.weekly!=null)text.Append("\n"+(a.personalQuota?a.quotaPeriod:"周额度")+"重置 "+Theme.Time(a.weekly.resetAt));
        if(a.personalQuota&&!string.IsNullOrEmpty(a.quotaNote))text.Append("\n"+a.quotaNote);
        text.Append("\n最近成功 "+Theme.Time(a.lastSuccessAt)+(a.personalQuota?"\n点击查看团队额度和账本。":"\n点击查看全部绑定账号；滚轮切换显示账号。"));
        text.Append(Brand.CpaOnly?"\n颜色：高于50%蓝，高于20%至50%黄，20%及以下红；小圆点表示状态需注意。":"\n颜色：高于50%绿，高于20%至50%黄，20%及以下红；小圆点表示状态需注意。");
        tooltip.SetToolTip(this,text.ToString());lastText=null;
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);if(data==null||data.accounts.Count<2)return;
        int index=data.accounts.FindIndex(a=>a.alias==selected);index=(index+(e.Delta<0?1:data.accounts.Count-1))%data.accounts.Count;
        SelectAccount(data.accounts[index].alias);
    }
    internal void SelectAccount(string alias)
    {
        if(data==null||!data.accounts.Any(a=>a.alias==alias))return;
        selected=alias;UpdateData(data,error);if(AccountSelected!=null)AccountSelected(alias);
    }
    internal void RefreshNames(){UpdateData(data,error);}
    internal void SelectDefaultAccount()
    {
        if(data==null)return;
        var next=data.accounts.FirstOrDefault(a=>a.supported&&AccountPresentation.Usable(a))??data.accounts.FirstOrDefault();
        if(next!=null&&next.alias!=selected)SelectAccount(next.alias);
    }
    private QuotaAccount Account()
    {
        if(data==null)return null;
        return data.accounts.FirstOrDefault(a=>a.alias==selected)??data.accounts.FirstOrDefault(a=>a.supported&&a.available&&!a.stale)??data.accounts.FirstOrDefault(a=>a.supported&&a.available)??data.accounts.FirstOrDefault();
    }
    // Fixed prototype defaults; no flashing or animated warning colors.
    internal static GdiColor QuotaColor(double? remaining,bool light)
    {
        if(!remaining.HasValue)return light?GdiColor.FromArgb(94,102,96):GdiColor.FromArgb(182,190,185);
        double displayed=Math.Round(remaining.Value);
        if(displayed<=20)return light?GdiColor.FromArgb(184,50,39):GdiColor.FromArgb(232,113,102);
        if(displayed<=50)return light?GdiColor.FromArgb(168,93,12):GdiColor.FromArgb(229,169,76);
        if(Brand.CpaOnly)return light?GdiColor.FromArgb(43,121,194):GdiColor.FromArgb(124,196,250);
        return light?GdiColor.FromArgb(27,77,62):GdiColor.FromArgb(92,194,158);
    }
    private static MediaColor ToMedia(GdiColor c){return MediaColor.FromArgb(c.A,c.R,c.G,c.B);}

    internal static Rectangle Place(Rectangle bar,int freeLeft,int trayLeft,int required,int dpi)
    {
        int gap=(int)Math.Ceiling(6*dpi/96.0),right=trayLeft-gap;
        if(required<=0||right-required<freeLeft+gap)return Rectangle.Empty;
        return new Rectangle(right-required,bar.Top,required,bar.Height);
    }

    internal void SetPopupOpen(bool open)
    {
        if(popupOpen==open)return;
        popupOpen=open;
        StartPillAnimation();
    }
    private void StartPillAnimation()
    {
        if(!Visible){pillLevel=popupOpen?1f:hovered?0.72f:0f;pillTimer.Stop();return;}
        if(!System.Windows.SystemParameters.ClientAreaAnimation){pillLevel=popupOpen?1f:hovered?0.72f:0f;pillTimer.Stop();RepaintSurface();return;}
        if(!pillTimer.Enabled)pillTimer.Start();
        RepaintSurface();
    }
    private void RepaintSurface()
    {
        if(Visible&&!lastBar.IsEmpty&&lastDpi>0)Present(lastBar,lastFreeLeft,lastTrayLeft,lastDpi);
    }

    private static FormattedText MakeText(string s,double fontPx,MediaBrush brush)
    {
        var ft=new FormattedText(s,CultureInfo.CurrentUICulture,System.Windows.FlowDirection.LeftToRight,taskbarTypeface,fontPx,brush,null,TextFormattingMode.Ideal);
        ft.SetFontWeight(FontWeights.Medium);
        return ft;
    }

    internal static RenderTargetBitmap RenderStripBitmap(string[] parts,GdiColor[] gdiColors,bool showDot,bool light,float scale,int widthPx,int heightPx,float pill)
    {
        double fontPx=Math.Min(12.0*scale,Math.Max(10.0,heightPx*0.275));
        var visual=new DrawingVisual();
        TextOptions.SetTextFormattingMode(visual,TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(visual,TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(visual,TextHintingMode.Fixed);
        RenderOptions.SetEdgeMode(visual,EdgeMode.Unspecified);

        using(var dc=visual.RenderOpen()){
            // 1/255 alpha hit-test canvas so clicks & hover always land smoothly on the strip
            dc.DrawRectangle(hitCanvasBrush,null,new MediaRect(0,0,widthPx,heightPx));

            // Authentic Windows 11 Fluent 2 taskbar glass pill (luminous frosted white on Light, frosted smoke on Dark)
            if(pill>0.01f){
                double insetY=Math.Max(4.0,Math.Round(heightPx*0.125));
                double insetX=Math.Max(1.0,Math.Round(1.5*scale));
                double pw=Math.Max(8.0,widthPx-insetX*2);
                double ph=Math.Max(12.0,heightPx-insetY*2);
                double r=Math.Min(4.5*scale,ph/2.0);
                var pillRect=new MediaRect(insetX,insetY,pw,ph);

                MediaBrush fillBrush;
                MediaBrush borderBrush;
                if(light){
                    byte topA=(byte)Math.Round(Math.Min(255,212*pill));
                    byte botA=(byte)Math.Round(Math.Min(255,176*pill));
                    fillBrush=new LinearGradientBrush(
                        MediaColor.FromArgb(topA,255,255,255),
                        MediaColor.FromArgb(botA,248,249,248),
                        new MediaPoint(0,0),new MediaPoint(0,1));
                    borderBrush=new LinearGradientBrush(
                        MediaColor.FromArgb((byte)Math.Round(220*pill),255,255,255),
                        MediaColor.FromArgb((byte)Math.Round(34*pill),20,23,21),
                        new MediaPoint(0,0),new MediaPoint(0,1));
                }else{
                    byte topA=(byte)Math.Round(Math.Min(255,28*pill));
                    byte botA=(byte)Math.Round(Math.Min(255,18*pill));
                    fillBrush=new LinearGradientBrush(
                        MediaColor.FromArgb(topA,255,255,255),
                        MediaColor.FromArgb(botA,255,255,255),
                        new MediaPoint(0,0),new MediaPoint(0,1));
                    borderBrush=new LinearGradientBrush(
                        MediaColor.FromArgb((byte)Math.Round(42*pill),255,255,255),
                        MediaColor.FromArgb((byte)Math.Round(16*pill),255,255,255),
                        new MediaPoint(0,0),new MediaPoint(0,1));
                }
                var pen=new MediaPen(borderBrush,Math.Max(1.0,0.85*scale));
                dc.DrawRoundedRectangle(fillBrush,pen,pillRect,r,r);
            }

            var runs=new FormattedText[parts.Length];
            double totalW=0,maxH=0;
            for(int i=0;i<parts.Length;i++){
                var brush=new SolidColorBrush(ToMedia(gdiColors[i]));
                brush.Freeze();
                runs[i]=MakeText(parts[i],fontPx,brush);
                totalW+=runs[i].WidthIncludingTrailingWhitespace;
                if(runs[i].Height>maxH)maxH=runs[i].Height;
            }
            double dotW=showDot?6.5*scale:0;
            double x=Math.Round((widthPx-(totalW+dotW))/2.0);
            double y=Math.Round((heightPx-maxH)/2.0);
            for(int i=0;i<runs.Length;i++){
                dc.DrawText(runs[i],new MediaPoint(x,y));
                x+=runs[i].WidthIncludingTrailingWhitespace;
            }
            if(showDot){
                double rad=2.1*scale;
                var dotBrush=new SolidColorBrush(ToMedia(QuotaColor(40,light)));
                dotBrush.Freeze();
                dc.DrawEllipse(dotBrush,null,new MediaPoint(x+4.0*scale,heightPx/2.0),rad,rad);
            }
        }
        var rtb=new RenderTargetBitmap(Math.Max(1,widthPx),Math.Max(1,heightPx),96,96,PixelFormats.Pbgra32);
        rtb.Render(visual);
        return rtb;
    }

    internal static int MeasureStripWidth(string[] parts,bool showDot,float scale,int barHeight)
    {
        double fontPx=Math.Min(12.0*scale,Math.Max(10.0,barHeight*0.275));
        double totalW=0;
        for(int i=0;i<parts.Length;i++)totalW+=MakeText(parts[i],fontPx,System.Windows.Media.Brushes.Black).WidthIncludingTrailingWhitespace;
        double dotW=showDot?6.5*scale:0;
        double pad=Math.Max(16.0,Math.Round(20.0*scale));
        return (int)Math.Ceiling(totalW+dotW+pad);
    }

    internal bool Present(Rectangle bar,int freeLeft,int trayLeft,int dpi)
    {
        bool sameGeom=bar==lastBar&&freeLeft==lastFreeLeft&&trayLeft==lastTrayLeft&&dpi==lastDpi;
        lastBar=bar;lastFreeLeft=freeLeft;lastTrayLeft=trayLeft;lastDpi=dpi;
        bool wasVisible=Visible;
        var a=Account();string text=a==null?(error??"额度不可用"):!a.supported?"额度不支持":string.Join(" · ",AccountPresentation.QuotaParts(a,false));
        float scale=dpi/96f;
        bool light=cachedLightTheme;
        bool showDot=a!=null&&a.supported&&(error!=null||a.stale||a.frozen||a.disabled||a.cacheStatus=="error"||(a.teamBalance!=null&&(a.teamBalance.frozen>0||a.teamBalance.available<=0)));
        if(wasVisible&&sameGeom&&text==lastText&&showDot==lastShowDot&&light==lastLight&&Math.Abs(pillLevel-lastPillLevel)<0.001f)
            return true;

        string[] parts;
        GdiColor[] colors;
        if(a!=null&&a.supported){
            string[] quotas=AccountPresentation.QuotaParts(a,false);
            parts=quotas.Length==2?new[]{quotas[0]," · ",quotas[1]}:quotas;
            int width=MeasureStripWidth(parts,showDot,scale,bar.Height);
            Rectangle bounds=Place(bar,freeLeft,trayLeft,width,dpi);
            if(bounds.IsEmpty){
                quotas=AccountPresentation.QuotaParts(a,true);
                text=string.Join(" ",quotas);
                parts=quotas.Length==2?new[]{quotas[0]," ",quotas[1]}:quotas;
                width=MeasureStripWidth(parts,showDot,scale,bar.Height);
                bounds=Place(bar,freeLeft,trayLeft,width,dpi);
            }
            if(bounds.IsEmpty){Hide();return false;}
            bool current=AccountPresentation.ColorQuota(a);
            var first=a.fiveHour??a.weekly;
            colors=quotas.Length==2
                ?new[]{QuotaColor(current&&first!=null?first.remainingPercent:null,light),QuotaColor(null,light),QuotaColor(current&&a.weekly!=null?a.weekly.remainingPercent:null,light)}
                :new[]{QuotaColor(current&&first!=null?first.remainingPercent:null,light)};
            return CommitStrip(bounds,text,parts,colors,showDot,light,scale,a,wasVisible);
        }else{
            parts=new[]{text};
            colors=new[]{QuotaColor(null,light)};
            int width=MeasureStripWidth(parts,false,scale,bar.Height);
            Rectangle bounds=Place(bar,freeLeft,trayLeft,width,dpi);
            if(bounds.IsEmpty){Hide();return false;}
            return CommitStrip(bounds,text,parts,colors,false,light,scale,a,wasVisible);
        }
    }

    private bool CommitStrip(Rectangle bounds,string text,string[] parts,GdiColor[] colors,bool showDot,bool light,float scale,QuotaAccount a,bool wasVisible)
    {
        CurrentText=text;
        bool unchanged=wasVisible&&bounds==lastBounds&&text==lastText&&showDot==lastShowDot&&Math.Abs(pillLevel-lastPillLevel)<0.001f&&light==lastLight;
        if(unchanged)return true;
        // Raise only our own independent window, without activation or ownership changes.
        if(!Visible)Show();
        PlaceAboveTaskbar(DesktopFacts.FindWindow("Shell_TrayWnd",null),bounds,false);

        var rtb=RenderStripBitmap(parts,colors,showDot,light,scale,bounds.Width,bounds.Height,pillLevel);
        int stride=bounds.Width*4;
        byte[] pixels=new byte[stride*bounds.Height];
        rtb.CopyPixels(pixels,stride,0);

        bool animate=AnimateChange(paintedText,text,paintedAlias,a==null?null:a.alias,wasVisible,a!=null&&AccountPresentation.ColorQuota(a),System.Windows.SystemParameters.ClientAreaAnimation);
        StopTransition();
        if(animate){transitionPixels=pixels;transitionBounds=bounds;transitionClock.Restart();transition.Start();}
        PaintPremultipliedLayer(pixels,bounds,animate?TransitionAlpha(0):((byte)255));

        paintedText=text;paintedAlias=a==null?null:a.alias;
        lastBounds=bounds;lastText=text;lastShowDot=showDot;lastPillLevel=pillLevel;lastLight=light;return true;
    }

    internal static bool AnimateChange(string previousText,string nextText,string previousAlias,string nextAlias,bool visible,bool usable,bool motion)
    {
        return visible&&usable&&motion&&previousText!=null&&previousText!=nextText&&previousAlias!=null&&previousAlias==nextAlias;
    }
    internal static byte TransitionAlpha(double milliseconds)
    {
        double progress=Math.Max(0,Math.Min(1,milliseconds/200));return (byte)Math.Round(208+47*(1-Math.Pow(1-progress,3)));
    }
    private void StopTransition(){transition.Stop();transitionClock.Stop();transitionPixels=null;}
    protected override void OnVisibleChanged(EventArgs e)
    {
        if(!Visible){
            StopTransition();pillTimer.Stop();
            hovered=false;if(!popupOpen)pillLevel=0f;lastPillLevel=-1f;
            tooltip.Hide(this);lastText=null;
        }
        base.OnVisibleChanged(e);
    }
    private void PaintPremultipliedLayer(byte[] pbgraPixels,Rectangle bounds,byte alpha)
    {
        IntPtr screen=GetDC(IntPtr.Zero),memory=CreateCompatibleDC(screen),dib=IntPtr.Zero,previous=IntPtr.Zero;
        try {
            var bmi=new BitmapInfoHeader {
                biSize=(uint)Marshal.SizeOf(typeof(BitmapInfoHeader)),
                biWidth=bounds.Width,
                biHeight=-bounds.Height, // top-down DIB matching WPF Pbgra32 byte order
                biPlanes=1,biBitCount=32,biCompression=0
            };
            IntPtr bits;
            dib=CreateDIBSection(screen,ref bmi,0,out bits,IntPtr.Zero,0);
            if(dib==IntPtr.Zero||bits==IntPtr.Zero)return;
            Marshal.Copy(pbgraPixels,0,bits,pbgraPixels.Length);
            previous=SelectObject(memory,dib);
            var dest=new WinPoint(bounds.X,bounds.Y);
            var size=new LayerSize(bounds.Width,bounds.Height);
            var origin=new WinPoint(0,0);
            var blend=new Blend {Operation=0,Flags=0,Alpha=alpha,Format=1};
            UpdateLayeredWindow(Handle,screen,ref dest,ref size,memory,ref origin,0,ref blend,2);
        }finally{
            if(previous!=IntPtr.Zero)SelectObject(memory,previous);
            if(dib!=IntPtr.Zero)DeleteObject(dib);
            DeleteDC(memory);ReleaseDC(IntPtr.Zero,screen);
        }
    }
    protected override void Dispose(bool disposing){if(disposing){Microsoft.Win32.SystemEvents.UserPreferenceChanged-=OnThemeChanged;StopTransition();pillTimer.Stop();pillTimer.Dispose();transition.Dispose();tooltip.Dispose();}base.Dispose(disposing);}
}