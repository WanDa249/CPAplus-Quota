using System;
using System.Diagnostics;
using Rectangle=System.Drawing.Rectangle;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

// Optional popup behavior, independent of quota reads and taskbar visibility policy.
internal sealed class PopupEdgeDock : IDisposable
{
    private readonly Window popup;
    private readonly Func<bool> holdOpen,pinned,animationsEnabled;
    private Brush accent;
    private System.Windows.Controls.Border tabPill;
    private readonly DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private Window tab;
    private Rectangle area;
    private Rectangle tabBounds;
    private string device;
    private int side;
    private int motionVersion;
    private double expandedLeft;
    private bool stowed,moving,disposed;
    private long hoverSince=-1,awaySince=-1,nextEnvironmentCheck;
    internal bool Enabled {get;private set;}
    internal bool Docked {get{return side!=0;}}

    internal PopupEdgeDock(Window window,Func<bool> hold,Func<bool> isPinned,Brush color,Func<bool> animate=null)
    {
        popup=window;holdOpen=hold;pinned=isPinned;accent=color;
        animationsEnabled=animate??(()=>SystemParameters.ClientAreaAnimation);
        Enabled=object.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\"+Brand.SettingsPath,"EdgeAutoHide",0),1);
        timer.Tick+=delegate {if(side==0)return;Advance(System.Windows.Forms.Cursor.Position,clock.ElapsedMilliseconds,DesktopMonitor.Fullscreen(area));};
        popup.IsVisibleChanged+=VisibilityChanged;
        SystemEvents.DisplaySettingsChanged+=DisplayChanged;
    }
    internal void UpdateAccent(Brush color)
    {
        accent=color;
        if(tabPill!=null)tabPill.Background=color;
    }
    internal void SetEnabled(bool value)
    {
        using(var key=Registry.CurrentUser.CreateSubKey(Brand.SettingsPath))key.SetValue("EdgeAutoHide",value?1:0,RegistryValueKind.DWord);
        Enabled=value;
        if(!value){bool show=stowed;PrepareShow();BeginMove();if(show)ShowWithoutActivation();}
    }
    // Only a completed user drag arms docking. Enabling the option alone never moves a window.
    internal void BeginMove()
    {
        CancelMotion();timer.Stop();if(tab!=null)tab.Hide();
        side=0;stowed=false;tabBounds=Rectangle.Empty;popup.Topmost=pinned();ResetDelay();
    }
    internal static int ChooseSide(Rectangle panel,Rectangle work,Rectangle monitor,Rectangle[] screens,int threshold)
    {
        int left=Math.Abs(panel.Left-work.Left),right=Math.Abs(panel.Right-work.Right);
        int result=left<=threshold&&left<=right?-1:right<=threshold?1:0;
        if(result==0)return 0;
        // Avoid hiding behind a vertical taskbar attached to the left or right edge.
        if((result<0&&work.Left>monitor.Left)||(result>0&&work.Right<monitor.Right))return 0;
        int x=result<0?monitor.Left-1:monitor.Right;
        // A shared monitor seam is not a hiding place: the panel would slide onto another screen.
        if(screens.Any(s=>s!=monitor&&x>=s.Left&&x<s.Right&&panel.Top<s.Bottom&&panel.Bottom>s.Top))return 0;
        return result;
    }
    internal static Rectangle SnapBounds(Rectangle panel,Rectangle work,Rectangle monitor,Rectangle[] screens,int margin,int threshold)
    {
        var target=Rectangle.Inflate(work,-margin,-margin);
        int horizontal=panel.Width<=target.Width?ChooseSide(panel,target,monitor,screens,threshold):0;
        if(horizontal!=0)panel.X=horizontal<0?target.Left:target.Right-panel.Width;
        int top=Math.Abs(panel.Top-target.Top),bottom=Math.Abs(panel.Bottom-target.Bottom);
        int vertical=top<=threshold&&top<=bottom?-1:bottom<=threshold?1:0;
        int y=vertical<0?monitor.Top-1:monitor.Bottom;
        bool shared=screens.Any(s=>s!=monitor&&y>=s.Top&&y<s.Bottom&&panel.Left<s.Right&&panel.Right>s.Left);
        if(vertical!=0&&!shared&&panel.Height<=target.Height)panel.Y=vertical<0?target.Top:target.Bottom-panel.Height;
        // On release, containment is unconditional, including overshoot beyond the snap radius.
        var horizontalArea=panel.Width<=target.Width?target:work;
        var verticalArea=panel.Height<=target.Height?target:work;
        if(panel.Width<=work.Width&&(panel.Left<work.Left||panel.Right>work.Right))panel.X=Math.Max(horizontalArea.Left,Math.Min(panel.X,horizontalArea.Right-panel.Width));
        if(panel.Height<=work.Height&&(panel.Top<work.Top||panel.Bottom>work.Bottom))panel.Y=Math.Max(verticalArea.Top,Math.Min(panel.Y,verticalArea.Bottom-panel.Height));
        return panel;
    }
    internal void EndMove()
    {
        if(!popup.IsVisible)return;
        var handle=new WindowInteropHelper(popup).Handle;DesktopFacts.Rect bounds;
        if(!DesktopFacts.GetWindowRect(handle,out bounds))return;
        var screen=System.Windows.Forms.Screen.FromHandle(handle);var scale=Scale();
        var screens=System.Windows.Forms.Screen.AllScreens.Select(s=>s.Bounds).ToArray();
        // Never alter WM_MOVING: keep both axes free until the native drag has ended.
        var snapped=SnapBounds(bounds.Rectangle,screen.WorkingArea,screen.Bounds,screens,(int)Math.Ceiling(12/scale.M11),(int)Math.Ceiling(18/scale.M11));
        if(snapped!=bounds.Rectangle){popup.Left=snapped.Left*scale.M11;popup.Top=snapped.Top*scale.M22;}
        if(!Enabled)return;
        side=ChooseSide(snapped,screen.WorkingArea,screen.Bounds,screens,(int)Math.Ceiling(16/scale.M11));
        if(side==0)return;
        area=screen.WorkingArea;device=screen.DeviceName;
        expandedLeft=side<0?area.Left*scale.M11+12:area.Right*scale.M11-popup.Width-12;
        int px=side<0?area.Left+(int)Math.Ceiling(12/scale.M11):area.Right-(int)Math.Round(popup.Width/scale.M11)-(int)Math.Ceiling(12/scale.M11);
        int py=Math.Max(area.Top+(int)Math.Ceiling(12/scale.M22),Math.Min(snapped.Top,area.Bottom-snapped.Height-(int)Math.Ceiling(12/scale.M22)));
        DesktopFacts.SetWindowPos(handle,IntPtr.Zero,px,py,0,0,0x15); // SWP_NOSIZE|SWP_NOZORDER|SWP_NOACTIVATE
        popup.Topmost=true;ResetDelay();nextEnvironmentCheck=0;timer.Start();
    }
    internal void ClearStaleTabBounds()
    {
        if(!stowed)tabBounds=Rectangle.Empty;
    }
    private Matrix Scale()
    {
        var handle=new WindowInteropHelper(popup).Handle;
        double s=DesktopFacts.WindowScale(handle);
        if(s>0&&Math.Abs(s-1.0)>0.001)return new Matrix(s,0,0,s,0,0);
        var source=HwndSource.FromHwnd(handle);
        return source!=null&&source.CompositionTarget!=null?source.CompositionTarget.TransformFromDevice:Matrix.Identity;
    }
    internal int ClampTop(int top,int height)
    {
        int margin=(int)Math.Ceiling(12/Scale().M22);
        return Math.Max(area.Top+margin,Math.Min(top,area.Bottom-height-margin));
    }
    private void ResetDelay(){hoverSince=-1;awaySince=-1;}
    private void CancelMotion()
    {
        motionVersion++;double current=popup.Left;popup.BeginAnimation(Window.LeftProperty,null);popup.Left=current;moving=false;
    }
    internal void PrepareShow()
    {
        CancelMotion();if(side!=0)popup.Left=expandedLeft;
        stowed=false;if(tab!=null)tab.Hide();ResetDelay();
    }
    internal void Shown(){if(Enabled&&side!=0){popup.Topmost=true;timer.Start();}}
    private void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(!popup.IsVisible&&!stowed){PrepareShow();timer.Stop();}
    }
    private void DisplayChanged(object sender,EventArgs e)
    {
        popup.Dispatcher.BeginInvoke(new Action(delegate {if(!disposed&&side!=0){PrepareShow();BeginMove();popup.Hide();}}));
    }
    private void ShowWithoutActivation()
    {
        bool activate=popup.ShowActivated;popup.ShowActivated=false;
        try {popup.Show();}finally {popup.ShowActivated=activate;}
    }
    private void Animate(double target,Action completed)
    {
        if(!animationsEnabled()){popup.Left=target;completed();return;}
        moving=true;int version=++motionVersion;
        var animation=new DoubleAnimation(popup.Left,target,TimeSpan.FromMilliseconds(180)) {EasingFunction=new SineEase {EasingMode=EasingMode.EaseInOut}};
        animation.Completed+=delegate {if(disposed||version!=motionVersion)return;popup.Left=target;popup.BeginAnimation(Window.LeftProperty,null);moving=false;completed();};
        popup.BeginAnimation(Window.LeftProperty,animation);
    }
    private void ShowTab()
    {
        var scale=Scale();
        if(tab==null){
            tabPill=new System.Windows.Controls.Border {Background=accent,Opacity=0.7,CornerRadius=new CornerRadius(4),Margin=new Thickness(2,8,2,8)};
            var hit=new Grid {Background=Brushes.Transparent,ToolTip="额度 · 悬停展开"};hit.Children.Add(tabPill);
            tab=new Window {Title=Brand.QuotaTitle+" · 贴边",Width=10,Height=64,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,Background=Brushes.Transparent,ShowInTaskbar=false,ShowActivated=false,Topmost=true,Content=hit};
            tab.MouseLeftButtonDown+=delegate {Expand(true);};
        }
        // A new handle starts with the primary monitor's DPI. Place it in physical pixels
        // before showing so a different-DPI left monitor cannot put it offscreen.
        var handle=new WindowInteropHelper(tab).EnsureHandle();DesktopFacts.Rect bounds;
        DesktopFacts.GetWindowRect(new WindowInteropHelper(popup).Handle,out bounds);
        int width=(int)Math.Round(10/scale.M11),height=(int)Math.Round(64/scale.M22);
        int left=side<0?area.Left:area.Right-width;
        int top=Math.Max(area.Top,Math.Min(bounds.Top+(int)Math.Ceiling(24/scale.M22),area.Bottom-height));
        DesktopFacts.SetWindowPos(handle,IntPtr.Zero,left,top,width,height,0x14);
        tabBounds=new Rectangle(left,top,width,height);
        tab.Show();
        // Showing on a new DPI can resize the HWND again; settle inside the target edge.
        DesktopFacts.SetWindowPos(handle,IntPtr.Zero,left,top,width,height,0x14);
    }
    private void Stow(bool animate)
    {
        if(animate){
            var scale=Scale();double hidden=side<0?area.Left*scale.M11-popup.Width:area.Right*scale.M11;
            Animate(hidden,delegate {stowed=true;popup.Hide();ShowTab();ResetDelay();});
        }else {CancelMotion();stowed=true;popup.Hide();if(tab!=null)tab.Hide();ResetDelay();}
    }
    private void Expand(bool activate)
    {
        if(disposed||!stowed)return;
        if(tab!=null)tab.Hide();stowed=false;ResetDelay();
        // Retain the offscreen start of a normal slide, but not a fullscreen suppression.
        var scale=Scale();popup.Left=side<0?area.Left*scale.M11-popup.Width:area.Right*scale.M11;
        ShowWithoutActivation();Animate(expandedLeft,delegate {tabBounds=Rectangle.Empty;});
        if(activate)popup.Activate();
    }
    internal void Advance(System.Drawing.Point cursor,long now,bool fullscreen)
    {
        if(disposed||!Enabled||side==0||!timer.IsEnabled)return;
        if(now>=nextEnvironmentCheck){
            nextEnvironmentCheck=now+1000;
            if(!System.Windows.Forms.Screen.AllScreens.Any(s=>s.DeviceName==device&&s.WorkingArea==area)){PrepareShow();BeginMove();popup.Hide();return;}
        }
        if(fullscreen){Stow(false);return;}
        if(moving)return;
        if(stowed){
            if(tab==null||!tab.IsVisible)ShowTab();
            DesktopFacts.Rect bounds;
            bool over=DesktopFacts.GetWindowRect(new WindowInteropHelper(tab).Handle,out bounds)&&bounds.Rectangle.Contains(cursor);
            if(!over)hoverSince=-1;
            else if(hoverSince<0)hoverSince=now;
            else if(now-hoverSince>=300)Expand(false);
            return;
        }
        DesktopFacts.Rect rect;
        bool inside=false;
        if(DesktopFacts.GetWindowRect(new WindowInteropHelper(popup).Handle,out rect)){
            // The tab is hidden during expansion, but the pointer must be able to cross
            // from its old location to the panel without arming another retract.
            var target=tabBounds.IsEmpty?rect.Rectangle:Rectangle.Union(rect.Rectangle,tabBounds);
            inside=target.Contains(cursor);
        }
        if(inside||holdOpen()||Mouse.LeftButton==MouseButtonState.Pressed){awaySince=-1;return;}
        if(awaySince<0)awaySince=now;
        else if(now-awaySince>=600)Stow(true);
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;timer.Stop();CancelMotion();
        popup.IsVisibleChanged-=VisibilityChanged;SystemEvents.DisplaySettingsChanged-=DisplayChanged;
        if(tab!=null)tab.Close();
    }
}
