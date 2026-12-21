using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

internal static class AppSelfUpdater
{
    private const int MinimumExecutableBytes = 64 * 1024;
    private const int DefaultMinimumReleaseBytes = 1024 * 1024;

    internal static void ValidateTargetDirectoryWritable(string exePath)
    {
        if (String.IsNullOrWhiteSpace(exePath))
            throw new InvalidOperationException("无法确定当前程序路径。");
        string directory = Path.GetDirectoryName(Path.GetFullPath(exePath));
        if (String.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("当前程序目录不存在。");
        string probe = Path.Combine(directory, ".switchbox-write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
        try {
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                stream.WriteByte(0);
            }
        } finally {
            try { if (File.Exists(probe)) File.Delete(probe); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal static void ValidateDownloadedExecutable(string filePath, string expectedVersion, string expectedProductName)
    {
        ValidateDownloadedExecutable(filePath, expectedVersion, expectedProductName, DefaultMinimumReleaseBytes);
    }

    internal static void ValidateDownloadedExecutable(string filePath, string expectedVersion, string expectedProductName, int minimumBytes)
    {
        if (String.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new InvalidDataException("更新文件不存在或未完成下载。");
        int floor = minimumBytes > 0 ? minimumBytes : MinimumExecutableBytes;
        var info = new FileInfo(filePath);
        if (info.Length < floor)
            throw new InvalidDataException("更新文件体积异常，已取消安装。");
        byte[] header = new byte[2];
        using (var stream = File.OpenRead(filePath)) {
            if (stream.Read(header, 0, 2) != 2 || header[0] != 0x4D || header[1] != 0x5A)
                throw new InvalidDataException("更新文件不是有效的 Windows 可执行程序。");
        }
        var versionInfo = FileVersionInfo.GetVersionInfo(filePath);
        if (!String.IsNullOrWhiteSpace(expectedProductName) &&
            !String.Equals((versionInfo.ProductName ?? "").Trim(), expectedProductName.Trim(), StringComparison.OrdinalIgnoreCase)) {
            throw new InvalidDataException("更新文件产品标识不匹配，已取消安装。");
        }
        if (!String.IsNullOrWhiteSpace(expectedVersion)) {
            string actual = versionInfo.ProductVersion ?? versionInfo.FileVersion ?? "";
            if (!VersionsMatchCore(actual, expectedVersion)) {
                throw new InvalidDataException("更新文件版本号不匹配（期望 " + expectedVersion + "，实际 " + actual + "）。");
            }
        }
    }

    internal static bool VersionsMatchCore(string actual, string expected)
    {
        int[] a = ParseCoreTuple(actual);
        int[] b = ParseCoreTuple(expected);
        if (a == null || b == null) return false;
        return a[0] == b[0] && a[1] == b[1] && a[2] == b[2];
    }

    private static int[] ParseCoreTuple(string value)
    {
        if (String.IsNullOrWhiteSpace(value)) return null;
        string trimmed = value.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed.Substring(1);
        int dash = trimmed.IndexOf('-');
        if (dash >= 0) trimmed = trimmed.Substring(0, dash);
        string[] parts = trimmed.Split('.');
        if (parts.Length < 3) return null;
        int major, minor, patch;
        if (!Int32.TryParse(parts[0], out major) || !Int32.TryParse(parts[1], out minor) || !Int32.TryParse(parts[2], out patch))
            return null;
        return new[] { major, minor, patch };
    }

    internal static string ApplyInPlaceAndRelaunch(string currentExePath, string stagedExePath, int currentPid, bool relaunch)
    {
        string target = Path.GetFullPath(currentExePath);
        string staged = Path.GetFullPath(stagedExePath);
        if (!File.Exists(target)) throw new FileNotFoundException("当前程序文件不存在。", target);
        if (!File.Exists(staged)) throw new FileNotFoundException("待安装更新文件不存在。", staged);

        string backup = target + ".old";
        if (File.Exists(backup)) {
            try { File.Delete(backup); }
            catch (IOException) { backup = target + ".old." + currentPid; }
            catch (UnauthorizedAccessException) { backup = target + ".old." + currentPid; }
        }
        if (File.Exists(backup)) {
            backup = target + ".old." + currentPid + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
        }

        File.Move(target, backup);
        try {
            File.Move(staged, target);
        } catch {
            try {
                if (!File.Exists(target) && File.Exists(backup))
                    File.Move(backup, target);
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }

        if (relaunch) {
            string args = "--wait-pid " + currentPid + " --cleanup-old \"" + backup + "\" --after-update";
            var start = new ProcessStartInfo(target, args) {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(target)
            };
            Process.Start(start);
        }
        return backup;
    }

    internal static void HandleStartupArgs(string[] args, string currentExePath)
    {
        if (String.IsNullOrWhiteSpace(currentExePath)) return;
        string fullExe;
        try { fullExe = Path.GetFullPath(currentExePath); }
        catch (ArgumentException) { return; }

        if (args != null) {
            for (int i = 0; i < args.Length - 1; i++) {
                if (args[i] == "--wait-pid") {
                    int pid;
                    if (Int32.TryParse(args[i + 1], out pid) && pid > 0) {
                        WaitForProcessExit(pid, 10000);
                    }
                    i++;
                } else if (args[i] == "--cleanup-old") {
                    TryDeleteOldSibling(fullExe, args[i + 1], 10);
                    i++;
                }
            }
        }
        SweepStaleUpdateFiles(fullExe);
    }

    private static void WaitForProcessExit(int pid, int timeoutMs)
    {
        try {
            using (var process = Process.GetProcessById(pid)) {
                process.WaitForExit(timeoutMs);
            }
        } catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    internal static bool TryDeleteOldSibling(string currentExePath, string candidatePath, int attempts)
    {
        if (String.IsNullOrWhiteSpace(currentExePath) || String.IsNullOrWhiteSpace(candidatePath))
            return false;
        string exeFull, candidateFull;
        try {
            exeFull = Path.GetFullPath(currentExePath);
            candidateFull = Path.GetFullPath(candidatePath);
        } catch (ArgumentException) { return false; }

        string exeDir = Path.GetDirectoryName(exeFull);
        string candidateDir = Path.GetDirectoryName(candidateFull);
        string exeName = Path.GetFileName(exeFull);
        string candidateName = Path.GetFileName(candidateFull);
        if (!String.Equals(exeDir, candidateDir, StringComparison.OrdinalIgnoreCase)) return false;
        if (!candidateName.StartsWith(exeName + ".old", StringComparison.OrdinalIgnoreCase)) return false;

        int tries = attempts > 0 ? attempts : 1;
        for (int i = 0; i < tries; i++) {
            if (!File.Exists(candidateFull)) return true;
            try {
                File.Delete(candidateFull);
                return true;
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (i < tries - 1) Thread.Sleep(200);
        }
        return !File.Exists(candidateFull);
    }

    private static void SweepStaleUpdateFiles(string currentExePath)
    {
        string dir = Path.GetDirectoryName(currentExePath);
        string exeName = Path.GetFileName(currentExePath);
        if (String.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        try {
            foreach (string path in Directory.GetFiles(dir, exeName + ".old*")) {
                TryDeleteOldSibling(currentExePath, path, 1);
            }
            foreach (string path in Directory.GetFiles(dir, "." + exeName + ".update-*.tmp")) {
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
