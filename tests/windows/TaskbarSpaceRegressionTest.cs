using System;
using System.Collections.Generic;
using System.Drawing;

internal static class TaskbarSpaceRegressionTest
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("ASSERT FAILED: " + message);
    }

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
        Console.WriteLine("PASS_TASKBAR_SPACE_REGRESSION_TESTS (11/11)");
        return 0;
    }
}
