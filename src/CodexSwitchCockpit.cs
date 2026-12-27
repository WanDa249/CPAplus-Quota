using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;

internal enum SwitchStepState { Pending, Active, Done, Skipped, Failed, Cancelled }
internal enum SwitchRunState { Running, Succeeded, Failed, Cancelled }

internal sealed class SwitchStep
{
    internal string Key { get; private set; }
    internal string Title { get; private set; }
    internal string Detail { get; set; }
    internal SwitchStepState State { get; set; }
    internal DateTimeOffset? StartedAt { get; set; }
    internal DateTimeOffset? CompletedAt { get; set; }

    internal SwitchStep(string key, string title, string initialDetail = null)
    {
        Key = key;
        Title = title;
        Detail = initialDetail ?? "";
        State = SwitchStepState.Pending;
    }

    internal string DurationText
    {
        get
        {
            if (State == SwitchStepState.Active) return "进行中";
            if (State == SwitchStepState.Skipped) return "已跳过";
            if (State == SwitchStepState.Cancelled) return "已停止";
            if (StartedAt.HasValue && CompletedAt.HasValue)
            {
                double secs = Math.Max(0.0, (CompletedAt.Value - StartedAt.Value).TotalSeconds);
                if (State == SwitchStepState.Failed) return secs < 0.1 ? "失败" : string.Format("失败 · {0:0.0}s", secs);
                return secs < 0.1 ? "<0.1s" : string.Format("{0:0.0}s", secs);
            }
            return State == SwitchStepState.Failed ? "失败" : "";
        }
    }
}

internal sealed class SwitchSession
{
    private readonly object gate = new object();
    internal string ModeKey { get; private set; }
    internal string Title { get; private set; }
    internal string SuccessTitle { get; private set; }
    internal string TargetSummary { get; private set; }
    internal string ConfigPathHint { get; set; }
    internal DateTimeOffset StartedAt { get; set; }
    internal DateTimeOffset? FinishedAt { get; set; }
    internal SwitchRunState State { get; private set; }
    internal List<SwitchStep> Steps { get; private set; }
    internal List<string> Logs { get; private set; }
    internal string StatusHeadline { get; private set; }
    internal string ErrorSummary { get; private set; }
    internal string FailedStepLabel { get; private set; }
    internal string FailedStepShortLabel { get; private set; }
    internal string[] TroubleshootHints { get; private set; }
    internal bool CanCancel { get; set; }
    internal bool CommitLocked { get; set; }
    internal bool OfferRebind { get; set; }
    internal bool OfferRecoverHistory { get; set; }
    internal bool OfferDownloadMirror { get; set; }
    internal Action RetryAction { get; set; }
    internal event Action Changed;

    internal string[] SnapshotLogs() { lock (gate) { return Logs.ToArray(); } }
    internal SwitchStep[] SnapshotSteps() { lock (gate) { return Steps.ToArray(); } }

    private SwitchSession(string modeKey, string title, string successTitle, string targetSummary, IEnumerable<SwitchStep> steps, Action retry)
    {
        ModeKey = modeKey;
        Title = title;
        SuccessTitle = successTitle;
        TargetSummary = targetSummary;
        ConfigPathHint = ShortHomePath();
        StartedAt = DateTimeOffset.Now;
        State = SwitchRunState.Running;
        StatusHeadline = "正在" + title + "…";
        Steps = new List<SwitchStep>(steps);
        Logs = new List<string>();
        TroubleshootHints = new string[0];
        CanCancel = true;
        RetryAction = retry;
        Log("启动", "开始执行：" + title + "（" + targetSummary + "）");
    }

    internal static SwitchSession CreateOfficial(bool deviceLogin, Action retry)
    {
        var steps = new List<SwitchStep>
        {
            new SwitchStep("detect", "检测本机 Codex 环境", "定位配置目录与 Microsoft Store 安装路径"),
            new SwitchStep("quit", "检查并退出旧 Codex 窗口", "避免文件占用或聊天数据库冲突"),
            new SwitchStep("switch", "备份聊天并写入官方配置", "保存当前历史快照并切回 ChatGPT 官方配置")
        };
        if (deviceLogin)
            steps.Add(new SwitchStep("device", "完成官方设备码登录", "在终端中完成 ChatGPT 设备授权"));
        steps.Add(new SwitchStep("launch", "启动官方 Codex 桌面窗口", "以官方配置拉起主窗口"));
        return new SwitchSession(
            deviceLogin ? "official-device" : "official",
            deviceLogin ? "切换到官方 Codex（设备码登录）" : "切换到官方 Codex",
            "已切换到官方 Codex",
            "目标：官方 ChatGPT 账号",
            steps,
            retry);
    }

    internal static SwitchSession CreateTeam(string origin, Action retry, bool cpa = false)
    {
        var steps = cpa ? new List<SwitchStep>
        {
            new SwitchStep("auth", "校验 CPA 服务与密钥", "核对 CPA 服务地址与 API Key"),
            new SwitchStep("catalog", "检测本机 Codex 与拉取模型", "从 CPA /v1/models 同步可用模型"),
            new SwitchStep("quit", "检查并退出旧 Codex 窗口", "确保当前会话与历史文件已安全释放"),
            new SwitchStep("switch", "写入 CPA 配置与聊天记录", "原子写入 CPA 代理配置与本地凭据"),
            new SwitchStep("launch", "启动 CPA Codex 桌面窗口", "使用 CPA 代理配置拉起窗口")
        } : new List<SwitchStep>
        {
            new SwitchStep("auth", "校验团队登录与设备绑定", "核对 Switchbox 成员会话与设备密钥"),
            new SwitchStep("catalog", "检测本机 Codex 与拉取模型", "同步团队可用模型列表"),
            new SwitchStep("quit", "检查并退出旧 Codex 窗口", "确保当前会话与历史文件已安全释放"),
            new SwitchStep("switch", "写入团队配置与聊天记录", "原子写入团队网关配置与本地凭证"),
            new SwitchStep("launch", "启动团队 Codex 桌面窗口", "接入团队周期额度网关")
        };
        return new SwitchSession(
            cpa ? "cpa" : "team",
            cpa ? "切换到 CPA Codex" : "切换到团队 Codex",
            cpa ? "已切换到 CPA Codex" : "已切换到团队 Codex",
            string.IsNullOrEmpty(origin) ? (cpa ? "目标：CPA 服务" : "目标：团队 Switchbox 网关") : "目标：" + origin,
            steps,
            retry);
    }

    internal int CompletedStepsCount
    {
        get { return Steps.Count(s => s.State == SwitchStepState.Done || s.State == SwitchStepState.Skipped); }
    }

    internal int ActiveStepNumber
    {
        get
        {
            int idx = Steps.FindIndex(s => s.State == SwitchStepState.Active || s.State == SwitchStepState.Failed);
            if (idx >= 0) return idx + 1;
            int done = CompletedStepsCount;
            return Math.Max(1, Math.Min(Steps.Count, done));
        }
    }

    internal double ProgressRatio
    {
        get
        {
            if (Steps.Count == 0) return 0;
            if (State == SwitchRunState.Succeeded) return 1.0;
            double score = 0;
            foreach (var s in Steps)
            {
                if (s.State == SwitchStepState.Done || s.State == SwitchStepState.Skipped) score += 1.0;
                else if (s.State == SwitchStepState.Active) score += 0.45;
                else if (s.State == SwitchStepState.Failed) score += 0.45;
            }
            return Math.Max(0.06, Math.Min(1.0, score / Steps.Count));
        }
    }

    internal TimeSpan Elapsed
    {
        get { return (FinishedAt ?? DateTimeOffset.Now) - StartedAt; }
    }

    internal SwitchStep FindStep(string key)
    {
        return Steps.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));
    }

    internal void StartStep(string key, string detail = null)
    {
        var now = DateTimeOffset.Now;
        int idx = Steps.FindIndex(s => string.Equals(s.Key, key, StringComparison.Ordinal));
        if (idx < 0) return;
        for (int i = 0; i < idx; i++)
        {
            if (Steps[i].State == SwitchStepState.Active || Steps[i].State == SwitchStepState.Pending)
            {
                if (!Steps[i].StartedAt.HasValue) Steps[i].StartedAt = now;
                Steps[i].CompletedAt = now;
                Steps[i].State = SwitchStepState.Done;
            }
        }
        var step = Steps[idx];
        if (!step.StartedAt.HasValue) step.StartedAt = now;
        step.State = SwitchStepState.Active;
        if (!string.IsNullOrEmpty(detail)) step.Detail = detail;
        StatusHeadline = ShortPhaseHeadline(step.Key, step.Title);
        Log("步骤 " + (idx + 1), step.Title + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
        Notify();
    }

    private static string ShortPhaseHeadline(string key, string fallback)
    {
        switch (key)
        {
            case "detect": return "检测本机 Codex";
            case "auth": return "校验团队登录";
            case "catalog": return "拉取团队模型";
            case "quit": return "正在退出旧窗口";
            case "switch": return "正在写入配置";
            case "device": return "等待设备码登录";
            case "launch": return "正在启动 Codex";
            default: return fallback;
        }
    }

    internal void UpdateActiveDetail(string key, string detail, bool appendLog = true)
    {
        var step = FindStep(key);
        if (step == null) return;
        if (!string.IsNullOrEmpty(detail)) step.Detail = detail;
        if (appendLog && !string.IsNullOrEmpty(detail)) Log(step.Title, detail);
        Notify();
    }

    internal void CompleteStep(string key, string detail = null, bool skipped = false)
    {
        var step = FindStep(key);
        if (step == null) return;
        var now = DateTimeOffset.Now;
        if (!step.StartedAt.HasValue) step.StartedAt = now;
        step.CompletedAt = now;
        step.State = skipped ? SwitchStepState.Skipped : SwitchStepState.Done;
        if (!string.IsNullOrEmpty(detail)) step.Detail = detail;
        Log(skipped ? "跳过" : "完成", step.Title + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
        Notify();
    }

    internal void SetCancelable(bool cancelable, bool commitLocked = false)
    {
        CanCancel = cancelable;
        CommitLocked = commitLocked;
        if (commitLocked) Log("提交", "进入原子配置写入阶段，暂不可取消以防聊天记录损坏");
        Notify();
    }

    internal void Log(string tag, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        string stamp = DateTimeOffset.Now.ToString("HH:mm:ss.fff");
        lock (gate)
        {
            Logs.Add(string.Format("{0} [{1}] {2}", stamp, tag, message.Trim()));
            if (Logs.Count > 120) Logs.RemoveAt(0);
        }
    }

    internal void AppendStatus(string tag, string message)
    {
        Log(tag, message);
        Notify();
    }

    internal void CompleteSuccess(string message = null)
    {
        var now = DateTimeOffset.Now;
        foreach (var s in Steps)
        {
            if (s.State == SwitchStepState.Active || s.State == SwitchStepState.Pending)
            {
                if (!s.StartedAt.HasValue) s.StartedAt = now;
                s.CompletedAt = now;
                s.State = SwitchStepState.Done;
            }
        }
        State = SwitchRunState.Succeeded;
        FinishedAt = now;
        CanCancel = false;
        CommitLocked = false;
        StatusHeadline = SuccessTitle;
        Log("完成", string.IsNullOrEmpty(message) ? SuccessTitle : message);
        Notify();
    }

    internal void CompleteCancelled(string message)
    {
        var now = DateTimeOffset.Now;
        foreach (var s in Steps)
        {
            if (s.State == SwitchStepState.Active)
            {
                s.CompletedAt = now;
                s.State = SwitchStepState.Cancelled;
                if (!string.IsNullOrEmpty(message)) s.Detail = message;
            }
        }
        State = SwitchRunState.Cancelled;
        FinishedAt = now;
        CanCancel = false;
        CommitLocked = false;
        StatusHeadline = "已停止切换";
        ErrorSummary = message ?? "已取消切换。";
        Log("取消", ErrorSummary);
        Notify();
    }

    internal void CompleteFailed(Exception error, string userMessage)
    {
        var now = DateTimeOffset.Now;
        int failIdx = Steps.FindIndex(s => s.State == SwitchStepState.Active);
        if (failIdx < 0) failIdx = Steps.FindIndex(s => s.State == SwitchStepState.Pending);
        if (failIdx < 0) failIdx = Math.Max(0, Steps.Count - 1);

        var failed = Steps.Count > 0 ? Steps[failIdx] : null;
        if (failed != null)
        {
            if (!failed.StartedAt.HasValue) failed.StartedAt = now;
            failed.CompletedAt = now;
            failed.State = SwitchStepState.Failed;
            if (!string.IsNullOrEmpty(userMessage)) failed.Detail = userMessage;
        }

        State = SwitchRunState.Failed;
        FinishedAt = now;
        CanCancel = false;
        CommitLocked = false;
        StatusHeadline = "切换未完成";
        ErrorSummary = !string.IsNullOrEmpty(userMessage) ? userMessage : (error != null ? error.Message : "切换过程出现未知错误。");
        FailedStepLabel = failed == null ? "切换过程" : string.Format("步骤 {0} · {1}", failIdx + 1, failed.Title);
        FailedStepShortLabel = failed == null ? "异常" : string.Format("步骤 {0}", failIdx + 1);

        bool rebind, recover, downloadMirror;
        TroubleshootHints = BuildTroubleshootHints(error, failed == null ? "" : failed.Key, ErrorSummary, out rebind, out recover, out downloadMirror);
        OfferRebind = OfferRebind || rebind;
        OfferRecoverHistory = OfferRecoverHistory || recover || HasPendingHistory();
        OfferDownloadMirror = !Brand.CpaOnly && (OfferDownloadMirror || downloadMirror);

        Log("失败", FailedStepLabel + "：" + ErrorSummary);
        if (error != null)
            Log("异常", error.GetType().Name + (error is System.ComponentModel.Win32Exception ? " (Win32=" + ((System.ComponentModel.Win32Exception)error).NativeErrorCode + ")" : ""));
        Notify();
    }

    internal string BuildDiagnosticReport()
    {
        var steps = SnapshotSteps();
        var logs = SnapshotLogs();
        var sb = new StringBuilder();
        sb.AppendLine("=== " + Brand.Name + " Codex 切换诊断报告 ===");
        sb.AppendLine("助手版本: " + UiFonts.AppVersion);
        sb.AppendLine("系统版本: " + Environment.OSVersion.VersionString);
        sb.AppendLine("目标操作: " + Title + " (" + TargetSummary + ")");
        sb.AppendLine("配置目录: " + ConfigPathHint);
        sb.AppendLine("助手网络设置: " + (ServiceEndpoint.UseSystemProxy ? "跟随系统代理设置" : "不使用系统代理"));
        if (Brand.CpaOnly) sb.AppendLine("网卡提示: " + CpaNetwork.TunnelHint());
        sb.AppendLine("运行状态: " + State + " · 耗时 " + FormatElapsed(Elapsed));
        if (!string.IsNullOrEmpty(FailedStepLabel)) sb.AppendLine("失败阶段: " + FailedStepLabel);
        if (!string.IsNullOrEmpty(ErrorSummary)) sb.AppendLine("错误摘要: " + ErrorSummary);
        sb.AppendLine();
        sb.AppendLine("--- 执行步骤 ---");
        for (int i = 0; i < steps.Length; i++)
        {
            var s = steps[i];
            sb.AppendFormat("{0}. [{1}] {2} ({3}) {4}", i + 1, s.State, s.Title, s.DurationText, s.Detail).AppendLine();
        }
        if (TroubleshootHints != null && TroubleshootHints.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- 建议排查方向 ---");
            foreach (var h in TroubleshootHints) sb.AppendLine(h);
        }
        sb.AppendLine();
        sb.AppendLine("--- 进程日志 ---");
        foreach (var line in logs) sb.AppendLine(line);
        return sb.ToString();
    }

    internal static string FormatElapsed(TimeSpan elapsed)
    {
        int totalSec = Math.Max(0, (int)Math.Floor(elapsed.TotalSeconds));
        return string.Format("{0:00}:{1:00}", totalSec / 60, totalSec % 60);
    }

    private static string ShortHomePath()
    {
        try
        {
            string home = CodexConnection.Home();
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile) && home.StartsWith(profile, StringComparison.OrdinalIgnoreCase))
                return "~" + home.Substring(profile.Length);
            return home;
        }
        catch (SystemException)
        {
            return "~/.codex";
        }
    }

    private static bool HasPendingHistory()
    {
        try { return Directory.Exists(Path.Combine(CodexConnection.Home(), "switchbox-history", "pending")); }
        catch (SystemException) { return false; }
    }

    private string[] BuildTroubleshootHints(Exception error, string stepKey, string msg, out bool offerRebind, out bool offerRecover, out bool offerDownloadMirror)
    {
        offerRebind = false;
        offerRecover = false;
        offerDownloadMirror = false;
        string text = msg ?? "";

        if (error is CodexDeviceUnavailableException || text.IndexOf("设备已失效", StringComparison.Ordinal) >= 0)
        {
            offerRebind = true;
            return new[]
            {
                "1. 本机绑定的团队设备密钥已失效、被禁用或已解绑。",
                "2. 点击下方「重新选择团队设备」重新完成本机绑定。",
                "3. 若团队分组列表为空，请联系管理员核对账号权限。"
            };
        }
        if (error is CodexDeviceAllowanceException || text.IndexOf("额度不足", StringComparison.Ordinal) >= 0)
        {
            return new[]
            {
                "1. 当前设备对应的团队周期额度不足或存在冻结额度。",
                "2. 返回额度首页展开「账本明细」查看可用与冻结数额。",
                "3. 如需追加配额，请联系团队管理员处理。"
            };
        }
        if (text.IndexOf("Microsoft Store", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("未检测到可用", StringComparison.Ordinal) >= 0 || text.IndexOf("未检测到官方", StringComparison.Ordinal) >= 0 || text.IndexOf("确认官方桌面应用已安装", StringComparison.Ordinal) >= 0)
        {
            offerDownloadMirror = true;
            return new[]
            {
                "1. 点击下方「站内镜像下载 Codex（免梯子）」前往团队首页下载安装包，或通过 Microsoft Store 安装。",
                "2. 安装后先手动打开一次 Codex，确认应用能正常加载。",
                "3. 回到此页面点击「重试切换」。"
            };
        }
        if (text.IndexOf("多个使用默认聊天", StringComparison.Ordinal) >= 0)
        {
            return new[]
            {
                "1. 当前检测到多个使用默认聊天目录的 Codex 窗口同时运行。",
                "2. 请先逐个关闭这些 Codex 窗口（可在窗口内按 Ctrl+Q）。",
                "3. 全部关闭后，点击下方「重试切换」。"
            };
        }
        if (stepKey == "quit" || text.IndexOf("尚未退出", StringComparison.Ordinal) >= 0 || text.IndexOf("未能切到", StringComparison.Ordinal) >= 0 || text.IndexOf("后台写入", StringComparison.Ordinal) >= 0)
        {
            return new[]
            {
                "1. 切到正在运行的 Codex 窗口，处理未保存提示或按 Ctrl+Q 正常退出。",
                "2. 若窗口卡死无响应，按 Ctrl+Shift+Esc 打开任务管理器结束 Codex / ChatGPT 进程。",
                "3. 确认旧进程退出后，点击下方「重试切换」。"
            };
        }
        if (error is HttpRequestException || text.IndexOf("网络", StringComparison.Ordinal) >= 0 || text.IndexOf("超时", StringComparison.Ordinal) >= 0)
        {
            if (ModeKey == "cpa") return new[]
            {
                "1. 用浏览器打开 CPA 服务地址下的 /healthz，检查是否能及时响应，无需输入密钥。",
                "2. 如果也超时，请检查网络或 VPN；如果能打开，请核对助手设置中的「使用系统网络代理」。",
                "3. 网络恢复后点击「重试切换」。仍失败时请复制诊断报告。"
            };
            return new[]
            {
                "1. 检查当前网络连接与系统代理/VPN 配置是否畅通。",
                "2. 用浏览器尝试打开 Switchbox 网站，确认服务可正常访问。",
                "3. 网络恢复后点击下方「重试切换」。"
            };
        }
        if (error is QuotaAuthException || error is CodexMemberMismatchException || text.IndexOf("登录已失效", StringComparison.Ordinal) >= 0 || text.IndexOf("不一致", StringComparison.Ordinal) >= 0)
        {
            return new[]
            {
                "1. 当前成员登录会话已失效，或与浏览器登录的账号不一致。",
                "2. 返回「设置 → 服务地址」重新登录你的 Switchbox 成员账号。"
            };
        }
        if (stepKey == "device" || text.IndexOf("设备码登录", StringComparison.Ordinal) >= 0)
        {
            return new[]
            {
                "1. 确认你的 ChatGPT 账号已开启设备码登录（Device Code Login）。",
                "2. 检查网络代理是否允许访问 OpenAI 授权页面，完成后点击「重试切换」。"
            };
        }
        if (stepKey == "switch" || error is IOException || error is UnauthorizedAccessException || text.IndexOf("权限", StringComparison.Ordinal) >= 0 || text.IndexOf("未完成", StringComparison.Ordinal) >= 0)
        {
            offerRecover = HasPendingHistory();
            return new[]
            {
                "1. 确认旧 Codex 进程已完全退出，未被占用或锁定 .codex 文件。",
                "2. 检查杀毒软件/Windows 安全中心是否拦截了对 .codex 目录的写入。",
                "3. 如存在中断残留，可先点「恢复未完成切换」，或点「复制排查日志」发给管理员。"
            };
        }
        return new[]
        {
            "1. 检查本机 Codex 桌面应用是否能正常手动启动。",
            "2. 确认 Windows 凭据管理器与 .codex 目录读写权限正常。",
            "3. 若重试仍失败，点击「复制排查日志」发给团队管理员协助定位。"
        };
    }

    private void Notify()
    {
        var handler = Changed;
        if (handler != null) handler();
    }
}
