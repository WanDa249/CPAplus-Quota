using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

// Native Windows 11 DWM Fluent 2 tray context menu (hardware-antialiased rounded corners,
// Transient Acrylic backdrop, DirectWrite typography, Fluent icons, smooth slide/hover motion).
internal sealed class TrayMenuItem
{
    internal string Text;
    internal string IconGlyph;
    internal bool IsSeparator;
    internal bool IsDanger;
    internal bool Checkable;
    internal bool Checked;
    internal bool Visible=true;
    internal bool Enabled=true;
    internal Action Click;
    internal readonly List<TrayMenuItem> Children=new List<TrayMenuItem>();
    internal bool HasChildren {get{return Children.Count>0;}}

    internal static TrayMenuItem Action(string text,string glyph,Action onClick,bool danger=false)
    {
        return new TrayMenuItem {Text=text,IconGlyph=glyph,Click=onClick,IsDanger=danger};
    }
    internal static TrayMenuItem Toggle(string text,bool isChecked,Action onClick)
    {
        return new TrayMenuItem {Text=text,Checkable=true,Checked=isChecked,Click=onClick};
    }
    internal static TrayMenuItem Submenu(string text,string glyph)
    {
        return new TrayMenuItem {Text=text,IconGlyph=glyph};
    }
    internal static TrayMenuItem Separator()
    {
        return new TrayMenuItem {IsSeparator=true};
    }
}

internal sealed class TrayMenu : IDisposable
{
    internal readonly List<TrayMenuItem> Items=new List<TrayMenuItem>();
    internal event EventHandler Opening;
    private FlyoutPopup activeRoot;
    private bool disposed;

    internal void ShowAt(System.Drawing.Point screenPx)
    {
        if(disposed)return;
        Close();
        if(Opening!=null)Opening(this,EventArgs.Empty);
        bool light=object.Equals(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","SystemUsesLightTheme",1),1);
        activeRoot=new FlyoutPopup(Items,light,null);
        activeRoot.Closed+=delegate {if(activeRoot!=null&&!activeRoot.IsVisible)activeRoot=null;};
        activeRoot.ShowNearPoint(screenPx);
    }

    internal void Close()
    {
        if(activeRoot!=null){activeRoot.CloseTree();activeRoot=null;}
    }

    // For automated visual verification without requiring cursor input
    internal Border RenderPreviewVisual(bool light,out double widthDip,out double heightDip)
    {
        if(Opening!=null)Opening(this,EventArgs.Empty);
        var host=new FlyoutPopup(Items,light,null);
        var visual=host.BuildVisualTree(false);
        visual.Measure(new Size(260,1200));
        widthDip=Math.Ceiling(visual.DesiredSize.Width);
        heightDip=Math.Ceiling(visual.DesiredSize.Height);
        visual.Arrange(new Rect(0,0,widthDip,heightDip));
        visual.UpdateLayout();
        return visual;
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        Close();
    }

    private sealed class FlyoutPopup : Window
    {
        [StructLayout(LayoutKind.Sequential)] private struct Margins { public int left,right,top,bottom; }
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins value);

        private readonly List<TrayMenuItem> items;
        private readonly bool light;
        private readonly FlyoutPopup parentMenu;
        private readonly List<RowEntry> rows=new List<RowEntry>();
        private readonly DispatcherTimer submenuTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(140)};
        private FlyoutPopup childMenu;
        private RowEntry pendingSubmenuRow,openSubmenuRow;
        private int selectedIndex=-1;
        private Border rootBorder;
        private TranslateTransform slideTransform;
        private ScaleTransform scaleTransform;
        private bool acrylicActive,closing;

        private sealed class RowEntry
        {
            internal TrayMenuItem Model;
            internal Border Container,HoverBg;
            internal TextBlock Label,Icon,Chevron;
        }

        internal FlyoutPopup(List<TrayMenuItem> menuItems,bool isLight,FlyoutPopup parent)
        {
            items=menuItems;light=isLight;parentMenu=parent;
            WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
            WindowStartupLocation=WindowStartupLocation.Manual;Topmost=true;
            Background=Brushes.Transparent;SizeToContent=SizeToContent.WidthAndHeight;
            FontFamily=UiFonts.Popup;UseLayoutRounding=true;
            submenuTimer.Tick+=delegate {submenuTimer.Stop();if(pendingSubmenuRow!=null)OpenSubmenu(pendingSubmenuRow);};
            SourceInitialized+=delegate {ApplyDwm();};
            Deactivated+=delegate {
                Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {
                    if(closing)return;
                    if(!IsAnyInTreeActive())RootMenu().CloseTree();
                }));
            };
            PreviewKeyDown+=OnMenuKeyDown;
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        }

        private FlyoutPopup RootMenu(){return parentMenu==null?this:parentMenu.RootMenu();}
        private bool IsAnyInTreeActive(){var r=RootMenu();return r.IsSelfOrChildActive();}
        private bool IsSelfOrChildActive(){return IsActive||(childMenu!=null&&childMenu.IsSelfOrChildActive());}

        private static SolidColorBrush B(string hex){var b=(SolidColorBrush)new BrushConverter().ConvertFromInvariantString(hex);b.Freeze();return b;}

        internal Border BuildVisualTree(bool allowAcrylic)
        {
            rows.Clear();
            var ink=B(light?"#141715":"#EEF2EF");
            var muted=B(light?"#5E6660":"#8F9C95");
            var accent=B(light?"#1B4D3E":"#4EB890");
            var danger=B(light?"#B83227":"#EC7A6E");
            var dangerHover=B(light?"#16B83227":"#28EC7A6E");
            var hover=B(light?"#121B4D3E":"#244EB890");
            var divider=B(light?"#14141715":"#1EFFFFFF");
            Brush surface=B(light?(allowAcrylic?"#E2F8F8F5":"#F8F8F5"):(allowAcrylic?"#DE161B19":"#161B19"));
            Brush border=new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString(light?"#FFFFFF":"#485A53"),
                (Color)ColorConverter.ConvertFromString(light?"#C8CCC4":"#26312C"),
                new Point(0,0),new Point(0,1));

            var stack=new StackPanel {MinWidth=206};
            bool anyLeading=false;
            foreach(var m in items){if(m.Visible&&!m.IsSeparator&&(!string.IsNullOrEmpty(m.IconGlyph)||m.Checkable)){anyLeading=true;break;}}

            bool prevWasSep=true;
            for(int i=0;i<items.Count;i++){
                var m=items[i];
                if(!m.Visible)continue;
                if(m.IsSeparator){
                    if(prevWasSep)continue;
                    stack.Children.Add(new Border {Height=1,Background=divider,Margin=new Thickness(8,4,8,4)});
                    prevWasSep=true;
                    continue;
                }
                prevWasSep=false;
                var rowGrid=new Grid();
                var hoverBg=new Border {
                    CornerRadius=new CornerRadius(5),
                    Background=m.IsDanger?dangerHover:hover,
                    Opacity=0,IsHitTestVisible=false
                };
                var contentGrid=new Grid {Margin=new Thickness(9,0,9,0)};
                if(anyLeading)contentGrid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(22)});
                contentGrid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1,GridUnitType.Star)});
                contentGrid.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});

                TextBlock iconBlock=null;
                if(anyLeading){
                    string glyph=m.Checkable?(m.Checked?"\uE73E":""):(m.IconGlyph??"");
                    iconBlock=new TextBlock {
                        Text=glyph,
                        FontFamily=UiFonts.IconFamily,
                        FontSize=m.Checkable?11:12.5,
                        Foreground=m.Checkable?accent:(m.IsDanger?danger:muted),
                        VerticalAlignment=VerticalAlignment.Center,
                        HorizontalAlignment=HorizontalAlignment.Left,
                        Opacity=m.Enabled?1.0:0.4
                    };
                    Grid.SetColumn(iconBlock,0);
                    contentGrid.Children.Add(iconBlock);
                }

                var label=new TextBlock {
                    Text=m.Text,
                    FontSize=12.5,
                    Foreground=m.IsDanger?danger:(m.Enabled?ink:muted),
                    VerticalAlignment=VerticalAlignment.Center,
                    Margin=new Thickness(0,0,16,0),
                    Opacity=m.Enabled?1.0:0.45
                };
                Grid.SetColumn(label,anyLeading?1:0);
                contentGrid.Children.Add(label);

                TextBlock chev=null;
                if(m.HasChildren){
                    chev=new TextBlock {
                        Text="\uE76C",
                        FontFamily=UiFonts.IconFamily,
                        FontSize=9.5,
                        Foreground=muted,
                        VerticalAlignment=VerticalAlignment.Center
                    };
                    Grid.SetColumn(chev,anyLeading?2:1);
                    contentGrid.Children.Add(chev);
                }

                rowGrid.Children.Add(hoverBg);
                rowGrid.Children.Add(contentGrid);
                var container=new Border {
                    Height=30,
                    Background=Brushes.Transparent,
                    CornerRadius=new CornerRadius(5),
                    Cursor=m.Enabled?Cursors.Hand:Cursors.Arrow,
                    Child=rowGrid
                };
                var entry=new RowEntry {Model=m,Container=container,HoverBg=hoverBg,Label=label,Icon=iconBlock,Chevron=chev};
                int rowIdx=rows.Count;
                rows.Add(entry);

                container.MouseEnter+=delegate {
                    if(!m.Enabled)return;
                    SelectRow(rowIdx);
                    if(m.HasChildren){
                        if(openSubmenuRow!=entry){pendingSubmenuRow=entry;submenuTimer.Stop();submenuTimer.Start();}
                    }else{
                        pendingSubmenuRow=null;submenuTimer.Stop();
                        CloseChild();
                    }
                };
                container.MouseLeave+=delegate {
                    if(openSubmenuRow!=entry&&selectedIndex==rowIdx)SetRowHover(entry,false);
                };
                container.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e){
                    e.Handled=true;
                    if(!m.Enabled)return;
                    if(m.HasChildren){OpenSubmenu(entry);return;}
                    ActivateRow(entry);
                };
                stack.Children.Add(container);
            }

            slideTransform=new TranslateTransform(0,0);
            scaleTransform=new ScaleTransform(1,1);
            var tg=new TransformGroup();tg.Children.Add(scaleTransform);tg.Children.Add(slideTransform);
            rootBorder=new Border {
                Background=surface,
                BorderBrush=border,
                BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(8),
                Padding=new Thickness(4,5,4,5),
                SnapsToDevicePixels=false,
                RenderTransformOrigin=new Point(0.5,1.0),
                RenderTransform=tg,
                Child=stack
            };
            TextOptions.SetTextFormattingMode(rootBorder,TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(rootBorder,TextRenderingMode.Auto);
            TextOptions.SetTextHintingMode(rootBorder,TextHintingMode.Fixed);
            if(!allowAcrylic)RenderOptions.SetClearTypeHint(rootBorder,ClearTypeHint.Enabled);
            return rootBorder;
        }

        private void ApplyDwm()
        {
            var handle=new WindowInteropHelper(this).Handle;
            var source=HwndSource.FromHwnd(handle);
            if(source!=null&&source.CompositionTarget!=null)source.CompositionTarget.BackgroundColor=Colors.Transparent;
            int dark=light?0:1,corner=2,backdrop=3;
            DwmSetWindowAttribute(handle,20,ref dark,4);
            DwmSetWindowAttribute(handle,33,ref corner,4); // Native Windows 11 smooth rounded corners + shadow!
            var margins=new Margins {left=-1,right=-1,top=-1,bottom=-1};
            DwmExtendFrameIntoClientArea(handle,ref margins);
            acrylicActive=DwmSetWindowAttribute(handle,38,ref backdrop,4)==0;
            if(rootBorder!=null){
                rootBorder.Background=B(light?(acrylicActive?"#E2F8F8F5":"#F8F8F5"):(acrylicActive?"#DE161B19":"#161B19"));
            }
        }

        internal void ShowNearPoint(System.Drawing.Point screenPx)
        {
            Content=BuildVisualTree(true);
            var handle=new WindowInteropHelper(this).EnsureHandle();
            var screen=System.Windows.Forms.Screen.FromPoint(screenPx);
            var work=screen.WorkingArea;
            // Move HWND to target monitor first so mixed-DPI secondary screens report target DPI.
            DesktopFacts.SetWindowPos(handle,IntPtr.Zero,work.Left,work.Top,1,1,0x14);
            var source=HwndSource.FromHwnd(handle);
            double scaleX=source!=null&&source.CompositionTarget!=null?source.CompositionTarget.TransformToDevice.M11:1.0;
            double scaleY=source!=null&&source.CompositionTarget!=null?source.CompositionTarget.TransformToDevice.M22:1.0;
            double fromX=scaleX>0?1.0/scaleX:1.0,fromY=scaleY>0?1.0/scaleY:1.0;
            VisualTreeHelper.SetRootDpi(this,new DpiScale(scaleX,scaleY));
            rootBorder.Measure(new Size(320,1200));
            double w=Math.Ceiling(rootBorder.DesiredSize.Width),h=Math.Ceiling(rootBorder.DesiredSize.Height);
            int wPx=(int)Math.Ceiling(w*scaleX),hPx=(int)Math.Ceiling(h*scaleY),padPx=(int)Math.Ceiling(6*scaleX);
            int leftPx=screenPx.X+wPx<=work.Right-padPx?screenPx.X:Math.Max(work.Left+padPx,work.Right-padPx-wPx);
            int topPx=screenPx.Y-hPx-padPx>=work.Top+padPx?screenPx.Y-hPx-padPx:Math.Max(work.Top+padPx,Math.Min(screenPx.Y+4,work.Bottom-padPx-hPx));
            DesktopFacts.SetWindowPos(handle,IntPtr.Zero,leftPx,topPx,wPx,hPx,0x14);
            Left=leftPx*fromX;Top=topPx*fromY;
            PrepareAndShow(0,8);
        }

        private void ShowAsSubmenu(FlyoutPopup owner,RowEntry anchor)
        {
            Content=BuildVisualTree(true);
            var handle=new WindowInteropHelper(this).EnsureHandle();
            var rowOrigin=anchor.Container.PointToScreen(new Point(0,0));
            var screen=System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)rowOrigin.X,(int)rowOrigin.Y));
            var work=screen.WorkingArea;
            DesktopFacts.SetWindowPos(handle,IntPtr.Zero,work.Left,work.Top,1,1,0x14);
            var source=HwndSource.FromHwnd(handle);
            double scaleX=source!=null&&source.CompositionTarget!=null?source.CompositionTarget.TransformToDevice.M11:1.0;
            double scaleY=source!=null&&source.CompositionTarget!=null?source.CompositionTarget.TransformToDevice.M22:1.0;
            double fromX=scaleX>0?1.0/scaleX:1.0,fromY=scaleY>0?1.0/scaleY:1.0;
            VisualTreeHelper.SetRootDpi(this,new DpiScale(scaleX,scaleY));
            rootBorder.Measure(new Size(320,1200));
            double w=Math.Ceiling(rootBorder.DesiredSize.Width),h=Math.Ceiling(rootBorder.DesiredSize.Height);
            double wl=work.Left*fromX+6,wt=work.Top*fromY+6;
            double wr=work.Right*fromX-6,wb=work.Bottom*fromY-6;
            double ownerLeft=owner.Left,ownerRight=owner.Left+owner.ActualWidth;
            double yDip=rowOrigin.Y*fromY-5;
            bool openRight=ownerRight+w-2<=wr;
            Left=openRight?ownerRight-2:Math.Max(wl,ownerLeft-w+2);
            Top=Math.Max(wt,Math.Min(yDip,wb-h));
            PrepareAndShow(openRight?-6:6,0);
        }

        private void PrepareAndShow(double startX,double startY)
        {
            bool animate=SystemParameters.ClientAreaAnimation;
            if(animate){
                rootBorder.Opacity=0;
                slideTransform.X=startX;slideTransform.Y=startY;
                scaleTransform.ScaleX=0.97;scaleTransform.ScaleY=0.97;
            }
            Show();
            if(parentMenu==null){var h=new WindowInteropHelper(this).Handle;if(h!=IntPtr.Zero)DesktopFacts.SetForegroundWindow(h);}
            Activate();
            if(animate){
                var ease=new ExponentialEase {Exponent=5,EasingMode=EasingMode.EaseOut};
                var op=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(145)) {EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}};
                op.Completed+=delegate {rootBorder.BeginAnimation(OpacityProperty,null);rootBorder.Opacity=1;};
                rootBorder.BeginAnimation(OpacityProperty,op);
                if(Math.Abs(startX)>0.1){
                    var ax=new DoubleAnimation(startX,0,TimeSpan.FromMilliseconds(165)) {EasingFunction=ease};
                    ax.Completed+=delegate {slideTransform.BeginAnimation(TranslateTransform.XProperty,null);slideTransform.X=0;};
                    slideTransform.BeginAnimation(TranslateTransform.XProperty,ax);
                }
                if(Math.Abs(startY)>0.1){
                    var ay=new DoubleAnimation(startY,0,TimeSpan.FromMilliseconds(175)) {EasingFunction=ease};
                    ay.Completed+=delegate {slideTransform.BeginAnimation(TranslateTransform.YProperty,null);slideTransform.Y=0;};
                    slideTransform.BeginAnimation(TranslateTransform.YProperty,ay);
                }
                var sx=new DoubleAnimation(0.97,1,TimeSpan.FromMilliseconds(170)) {EasingFunction=ease};
                var sy=new DoubleAnimation(0.97,1,TimeSpan.FromMilliseconds(170)) {EasingFunction=ease};
                sx.Completed+=delegate {scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty,null);scaleTransform.ScaleX=1;};
                sy.Completed+=delegate {scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty,null);scaleTransform.ScaleY=1;};
                scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty,sx);
                scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty,sy);
            }
        }

        private void SetRowHover(RowEntry entry,bool active)
        {
            if(entry==null)return;
            if(!SystemParameters.ClientAreaAnimation){entry.HoverBg.BeginAnimation(OpacityProperty,null);entry.HoverBg.Opacity=active?1:0;return;}
            var anim=new DoubleAnimation(active?1.0:0.0,TimeSpan.FromMilliseconds(active?100:130)) {EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}};
            entry.HoverBg.BeginAnimation(OpacityProperty,anim);
        }

        private void SelectRow(int idx)
        {
            if(selectedIndex==idx)return;
            if(selectedIndex>=0&&selectedIndex<rows.Count&&rows[selectedIndex]!=openSubmenuRow)SetRowHover(rows[selectedIndex],false);
            selectedIndex=idx;
            if(selectedIndex>=0&&selectedIndex<rows.Count)SetRowHover(rows[selectedIndex],true);
        }

        private void OpenSubmenu(RowEntry entry)
        {
            if(openSubmenuRow==entry&&childMenu!=null)return;
            CloseChild();
            openSubmenuRow=entry;
            SetRowHover(entry,true);
            childMenu=new FlyoutPopup(entry.Model.Children,light,this);
            childMenu.ShowAsSubmenu(this,entry);
        }

        private void CloseChild()
        {
            submenuTimer.Stop();pendingSubmenuRow=null;
            if(openSubmenuRow!=null){
                var prev=openSubmenuRow;openSubmenuRow=null;
                if(selectedIndex<0||rows[selectedIndex]!=prev)SetRowHover(prev,false);
            }
            if(childMenu!=null){var c=childMenu;childMenu=null;c.CloseTree();}
        }

        private void ActivateRow(RowEntry entry)
        {
            var action=entry.Model.Click;
            RootMenu().CloseTree();
            if(action!=null)Dispatcher.BeginInvoke(action);
        }

        private void OnMenuKeyDown(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Escape){e.Handled=true;if(parentMenu!=null){parentMenu.CloseChild();parentMenu.Activate();}else RootMenu().CloseTree();return;}
            if(e.Key==Key.Down||e.Key==Key.Up){
                e.Handled=true;
                if(rows.Count==0)return;
                int dir=e.Key==Key.Down?1:-1;
                int next=selectedIndex<0?(dir>0?0:rows.Count-1):(selectedIndex+dir+rows.Count)%rows.Count;
                SelectRow(next);
                return;
            }
            if(e.Key==Key.Right&&selectedIndex>=0&&rows[selectedIndex].Model.HasChildren){e.Handled=true;OpenSubmenu(rows[selectedIndex]);return;}
            if(e.Key==Key.Left&&parentMenu!=null){e.Handled=true;parentMenu.CloseChild();parentMenu.Activate();return;}
            if((e.Key==Key.Enter||e.Key==Key.Space)&&selectedIndex>=0){
                e.Handled=true;
                var entry=rows[selectedIndex];
                if(entry.Model.HasChildren)OpenSubmenu(entry);
                else if(entry.Model.Enabled)ActivateRow(entry);
            }
        }

        internal void CloseTree()
        {
            if(closing)return;
            closing=true;
            CloseChild();
            try {Close();}catch(InvalidOperationException){}
        }
    }
}