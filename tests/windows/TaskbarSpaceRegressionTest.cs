using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal static class TaskbarSpaceRegressionTest
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("ASSERT FAILED: " + message);
    }

    [STAThread]
    public static int Main()
    {
        var bar = new Rectangle(0, 1040, 1920, 40);
        var tray = new Rectangle(1620, 1040, 300, 40);
        var buttons = new List<DesktopFacts.ButtonRect> {
            new DesktopFacts.ButtonRect { id = "Start", x = 0, y = 1040, width = 48, height = 40 },
            new DesktopFacts.ButtonRect { id = "Appid:Codex", x = 120, y = 1040, width = 48, height = 40 },
            new DesktopFacts.ButtonRect { id = "Appid:Browser", x = 168, y = 1040, width = 48, height = 40 },
        };

        // 1. Baseline without DeskBand -> trayLeft = 1620
        int occupied, trayLeft;
        Assert(DesktopMonitor.TryFindTaskbarSpace(bar, tray, buttons, null, out occupied, out trayLeft), "Baseline should find space");
        Assert(occupied == 216 && trayLeft == 1620, "Baseline mismatch: " + occupied + ".." + trayLeft);

        // 2. Win10 Lenovo Vantage Battery DeskBand at [1530..1620] -> trayLeft shifts left to 1530, strip does not overlap
        var lenovoBand = new Rectangle(1530, 1040, 90, 40);
        Assert(DesktopMonitor.TryFindTaskbarSpace(bar, tray, buttons, new[] { lenovoBand }, out occupied, out trayLeft), "Should find space left of Lenovo DeskBand");
        Assert(trayLeft == 1530, "trayLeft must shift to Lenovo DeskBand left (1530), got " + trayLeft);
        var placed = TaskbarStrip.Place(bar, occupied, trayLeft, 80, 96);
        Assert(!placed.IsEmpty && placed.Right <= lenovoBand.Left - 6, "Strip must not overlap Lenovo DeskBand: " + placed);

        // 3. Multiple right obstacles (Weather [1420..1530] + Lenovo [1530..1620]) -> trayLeft = 1420
        var weatherBand = new Rectangle(1420, 1040, 110, 40);
        Assert(DesktopMonitor.TryFindTaskbarSpace(bar, tray, buttons, new[] { lenovoBand, weatherBand }, out occupied, out trayLeft), "Should find space left of both bands");
        Assert(trayLeft == 1420, "trayLeft must shift to leftmost right obstacle (1420), got " + trayLeft);

        // 4. Crowded taskbar where Lenovo DeskBand leaves insufficient space -> Place returns Empty cleanly
        var crowdedButtons = new List<DesktopFacts.ButtonRect> {
            new DesktopFacts.ButtonRect { id = "Appid:Wide", x = 120, y = 1040, width = 1380, height = 40 },
        };
        Assert(DesktopMonitor.TryFindTaskbarSpace(bar, tray, crowdedButtons, new[] { lenovoBand }, out occupied, out trayLeft), "Should still detect narrow gap");
        Assert(TaskbarStrip.Place(bar, occupied, trayLeft, 80, 96).IsEmpty, "Crowded gap must fail closed rather than overlapping DeskBand");

        // 5. Live local Windows 11 taskbar check: TaskbarRightObstacles runs cleanly without throwing
        IntPtr liveBar = DesktopFacts.FindWindow("Shell_TrayWnd", null);
        if (liveBar != IntPtr.Zero) {
            DesktopFacts.Rect br;
            if (DesktopFacts.GetWindowRect(liveBar, out br)) {
                var liveObs = DesktopFacts.TaskbarRightObstacles(liveBar, br.Rectangle, IntPtr.Zero);
                Assert(liveObs != null, "Live TaskbarRightObstacles returned null");
                Console.WriteLine("Live taskbar obstacles count: " + liveObs.Count);
            }
        }

        var moving = new List<DesktopFacts.ButtonRect>(buttons) {
            new DesktopFacts.ButtonRect { id="Appid:Moving", x=1400, y=1040, width=140, height=40 },
        };
        Assert(!DesktopMonitor.TryFindTaskbarSpace(bar,tray,moving,new[]{lenovoBand},out occupied,out trayLeft),
            "A button crossing the DeskBand boundary must hide the strip");
        moving[3]=new DesktopFacts.ButtonRect { id="Appid:Moving", x=1400, y=1040, width=130, height=40 };
        Assert(!DesktopMonitor.TryFindTaskbarSpace(bar,tray,moving,new[]{lenovoBand},out occupied,out trayLeft),
            "A button exactly against the obstacle must hide the strip");
        moving[3]=new DesktopFacts.ButtonRect { id="Appid:Moving", x=1550, y=1040, width=50, height=40 };
        Assert(!DesktopMonitor.TryFindTaskbarSpace(bar,tray,moving,new[]{lenovoBand},out occupied,out trayLeft),
            "An app button beyond the obstacle can indicate an inconsistent layout");
        moving.RemoveAt(3);
        Assert(DesktopMonitor.TryFindTaskbarSpace(bar,tray,moving,new[]{lenovoBand},out occupied,out trayLeft) &&
            !TaskbarStrip.Place(bar,occupied,trayLeft,80,96).IsEmpty,"A fresh consistent layout must allow the strip again");
        Assert(DesktopMonitor.TryFindTaskbarSpace(bar,tray,buttons,new[]{new Rectangle(240,1000,70,40)},out occupied,out trayLeft)
            && trayLeft==tray.Left,"A non-overlapping window on another row must not consume taskbar space");
        Assert(DesktopMonitor.TryFindTaskbarSpace(bar,tray,buttons,new[]{new Rectangle(1500,1040,240,40)},out occupied,out trayLeft)
            && trayLeft==1500,"A real obstacle extending into the tray must still bound the strip");

        // 6. Occlusion matrix assertions (IsOccludingWindowAboveTaskbar)
        var screen = new Rectangle(0, 0, 1920, 1080);
        var stripRect = new Rectangle(1500, 1040, 100, 40);
        Assert(!DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0, "Chrome_WidgetWin_1", new Rectangle(0, 0, 1920, 1040)),
            "Maximized browser above bar must not occlude strip");
        Assert(DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0, "Chrome_WidgetWin_1", new Rectangle(0, 0, 1920, 1080)),
            "Fullscreen browser/game above taskbar must occlude strip");
        Assert(!DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0x8, "Windows.UI.Core.CoreWindow", new Rectangle(600, 300, 720, 720)),
            "Topmost Start Menu not covering screen/bar must not hide strip");
        Assert(!DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0, "UnityWndClass", new Rectangle(-1920, 0, 1920, 1080)),
            "Secondary monitor fullscreen window must not occlude primary taskbar");
        Assert(!DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0x20, "OverlayClass", new Rectangle(0, 0, 1920, 1080)),
            "Click-through WS_EX_TRANSPARENT fullscreen overlay must not occlude strip");
        Assert(!DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, true, 0, "UnityWndClass", new Rectangle(0, 0, 1920, 1080)),
            "Cloaked fullscreen window must not occlude strip");
        Assert(DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0, "UnityWndClass", new Rectangle(1400, 1000, 300, 80)),
            "Non-topmost window overlapping strip above demoted taskbar must occlude strip");
        Assert(!DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0x8, "TopMostFlyout", new Rectangle(1450, 800, 200, 280)),
            "Topmost flyout overlapping strip without covering screen/bar must not hide strip");
        // Win11 transparent shell islands spanning full screen must not hide strip; UWP fullscreen apps still must.
        Assert(!DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0, "Windows.UI.Core.CoreWindow", screen),
            "Win11 TextInputHost CoreWindow (Win+V/Win+.) must not occlude strip");
        Assert(!DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0, "Wnd_StartFeed", screen),
            "Win11 Widgets Wnd_StartFeed (Win+W) must not occlude strip");
        Assert(!DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0, "XamlExplorerHostIslandWindow", screen),
            "Win11 Alt+Tab XamlExplorerHostIslandWindow must not occlude strip");
        Assert(DesktopFacts.IsOccludingWindowAboveTaskbar(screen, bar, stripRect, true, false, false, 0, "ApplicationFrameWindow", screen),
            "UWP fullscreen ApplicationFrameWindow must occlude strip");

        // Win11 XAML Auto-Hide slid-down buttons (only 2px peeking inside bar) must not count as visible space.
        var slidButtons = new List<DesktopFacts.ButtonRect> {
            new DesktopFacts.ButtonRect { id = "Appid:Codex", x = 120, y = 1078, width = 48, height = 40 }
        };
        Assert(!DesktopMonitor.TryFindTaskbarSpace(bar, tray, slidButtons, null, out occupied, out trayLeft),
            "Auto-hide slid-down buttons with only 2px overlap must return false");

        // Fractional-DPI 2px taskbar rounding overhang tolerated, collapsed auto-hide taskbar rejected.
        Assert(DesktopFacts.ContainsWithTolerance(screen, new Rectangle(0, 1040, 1921, 41), 2),
            "2px fractional-DPI taskbar rounding overhang must be tolerated");
        Assert(!DesktopFacts.ContainsWithTolerance(screen, new Rectangle(0, 1078, 1920, 40), 2),
            "Collapsed auto-hide taskbar hanging off bottom must not pass containment");

        // 7. Live offscreen Win32 HWND Z-order assertions
        RunOffscreenZOrderChecks();

        Console.WriteLine("PASS_TASKBAR_SPACE_REGRESSION_TESTS (all checks)");
        return 0;
    }

    private sealed class OffscreenProbeForm : Form
    {
        private readonly bool topmost;
        private readonly bool toolWindow;
        public OffscreenProbeForm(Rectangle bounds, bool topmost, bool toolWindow)
        {
            this.topmost = topmost;
            this.toolWindow = toolWindow;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            CreateHandle();
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                if (toolWindow) p.ExStyle |= 0x80; // WS_EX_TOOLWINDOW
                if (topmost) p.ExStyle |= 0x8; // WS_EX_TOPMOST
                return p;
            }
        }
    }

    private static void RunOffscreenZOrderChecks()
    {
        var offScreen = new Rectangle(-32000, -32000, 1920, 1080);
        var offBar = new Rectangle(-32000, -32000 + 1040, 1920, 40);
        var offFlyoutRect = new Rectangle(-32000 + 1400, -32000 + 800, 200, 280);
        var noActivateShow = (uint)(0x1 | 0x2 | 0x10 | 0x40 | 0x200);
        OffscreenProbeForm fakeTaskbar = null, fakeFlyout = null, fakeGame = null;
        TaskbarStrip strip = null;
        try {
            fakeTaskbar = new OffscreenProbeForm(offBar, true, true);
            fakeFlyout = new OffscreenProbeForm(offFlyoutRect, true, true);
            fakeGame = new OffscreenProbeForm(offScreen, false, true);
            strip = new TaskbarStrip();
            var account = new QuotaAccount {
                alias = "zorder-test",
                supported = true,
                available = true,
                availabilityKnown = true,
                weekly = new QuotaWindow { remainingPercent = 85 }
            };
            var result = new QuotaResult { accounts = new List<QuotaAccount> { account } };
            strip.UpdateData(result, null);
            Assert(strip.Present(offBar, -32000 + 200, -32000 + 1600, 96), "Offscreen strip must present cleanly");
            fakeTaskbar.Show();
            fakeFlyout.Show();

            // Simulate Explorer raising Shell_TrayWnd above strip without focus change (Web GPT exit fullscreen).
            DesktopFacts.SetWindowPos(fakeTaskbar.Handle, new IntPtr(-1), 0, 0, 0, 0, noActivateShow);
            Assert(!DesktopFacts.IsAboveWindow(strip.Handle, fakeTaskbar.Handle), "Precondition: fakeTaskbar raised above strip");
            strip.EnsureAboveTaskbar(fakeTaskbar.Handle);
            Assert(DesktopFacts.IsAboveWindow(strip.Handle, fakeTaskbar.Handle), "EnsureAboveTaskbar must raise strip back above fakeTaskbar");

            // Simulate topmost flyout above taskbar while strip was buried beneath taskbar.
            DesktopFacts.SetWindowPos(fakeFlyout.Handle, new IntPtr(-1), 0, 0, 0, 0, noActivateShow);
            DesktopFacts.SetWindowPos(fakeTaskbar.Handle, fakeFlyout.Handle, 0, 0, 0, 0, noActivateShow);
            Assert(!DesktopFacts.IsAboveWindow(strip.Handle, fakeTaskbar.Handle), "Precondition: fakeTaskbar above strip below fakeFlyout");
            strip.EnsureAboveTaskbar(fakeTaskbar.Handle);
            Assert(DesktopFacts.IsAboveWindow(strip.Handle, fakeTaskbar.Handle), "Strip must sit above fakeTaskbar");
            Assert(DesktopFacts.IsAboveWindow(fakeFlyout.Handle, strip.Handle), "Topmost flyout must remain above strip");

            // Tuck-down & fixed-point convergence: strip starts ABOVE fakeFlyout -> EnsureAboveTaskbar tucks it below fakeFlyout and above fakeTaskbar.
            DesktopFacts.SetWindowPos(strip.Handle, new IntPtr(-1), 0, 0, 0, 0, noActivateShow);
            Assert(DesktopFacts.IsAboveWindow(strip.Handle, fakeFlyout.Handle), "Precondition: strip temporarily above fakeFlyout");
            strip.EnsureAboveTaskbar(fakeTaskbar.Handle);
            Assert(DesktopFacts.IsAboveWindow(strip.Handle, fakeTaskbar.Handle), "Tucked strip must stay above fakeTaskbar");
            Assert(DesktopFacts.IsAboveWindow(fakeFlyout.Handle, strip.Handle), "Tucked strip must yield below fakeFlyout");
            bool anchored;
            DesktopFacts.FindTaskbarAnchorInsertAfter(strip.Handle, fakeTaskbar.Handle, out anchored);
            Assert(anchored, "FindTaskbarAnchorInsertAfter must reach fixed-point anchored=true immediately");

            // Third-party taskbar-docked monitor widget (TrafficMonitor style) must be detected as a right obstacle.
            fakeFlyout.Hide();
            strip.Hide();
            using (var fakeMonitor = new OffscreenProbeForm(new Rectangle(offBar.Left + 1480, offBar.Top, 90, 40), true, true)) {
                fakeMonitor.Text = "TrafficMonitor";
                fakeMonitor.Show();
                DesktopFacts.SetWindowPos(fakeTaskbar.Handle, new IntPtr(-1), 0, 0, 0, 0, noActivateShow);
                DesktopFacts.SetWindowPos(fakeMonitor.Handle, new IntPtr(-1), 0, 0, 0, 0, noActivateShow);
                var obs = DesktopFacts.TaskbarRightObstacles(fakeTaskbar.Handle, offBar, IntPtr.Zero);
                Assert(obs.Exists(o => o.Left == offBar.Left + 1480 && o.Width == 90),
                    "Third-party TrafficMonitor-style widget above fakeTaskbar must be reported in TaskbarRightObstacles");
                var offButtons = new List<DesktopFacts.ButtonRect> {
                    new DesktopFacts.ButtonRect { id = "Appid:Codex", x = offBar.Left + 120, y = offBar.Top, width = 48, height = 40 }
                };
                int occ, tl;
                Assert(DesktopMonitor.TryFindTaskbarSpace(offBar, new Rectangle(offBar.Left + 1620, offBar.Top, 300, 40), offButtons, obs, out occ, out tl)
                    && tl <= offBar.Left + 1480,
                    "TryFindTaskbarSpace must shift trayLeft left of TrafficMonitor widget");
            }

            // Simulate fullscreen game + Win key twice (without changing foreground window).
            fakeGame.Show();
            DesktopFacts.SetWindowPos(fakeGame.Handle, new IntPtr(-1), 0, 0, 0, 0, noActivateShow);
            Assert(DesktopFacts.IsTaskbarCoveredInZOrder(fakeTaskbar.Handle, offScreen, offBar, Rectangle.Empty, strip.Handle, 0),
                "Fullscreen game raised above fakeTaskbar must report covered");
            // 1st Win key: taskbar raised above game.
            DesktopFacts.SetWindowPos(fakeTaskbar.Handle, new IntPtr(-1), 0, 0, 0, 0, noActivateShow);
            Assert(!DesktopFacts.IsTaskbarCoveredInZOrder(fakeTaskbar.Handle, offScreen, offBar, Rectangle.Empty, strip.Handle, 0),
                "Taskbar raised above game (1st Win key) must not report covered");
            // 2nd Win key: game returns above taskbar without changing foreground window.
            DesktopFacts.SetWindowPos(fakeGame.Handle, new IntPtr(-1), 0, 0, 0, 0, noActivateShow);
            Assert(DesktopFacts.IsTaskbarCoveredInZOrder(fakeTaskbar.Handle, offScreen, offBar, Rectangle.Empty, strip.Handle, 0),
                "Game back above taskbar (2nd Win key) must report covered even without foreground change");
        } finally {
            if (strip != null) strip.Dispose();
            if (fakeGame != null) fakeGame.Dispose();
            if (fakeFlyout != null) fakeFlyout.Dispose();
            if (fakeTaskbar != null) fakeTaskbar.Dispose();
        }
    }
}
