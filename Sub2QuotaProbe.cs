using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

internal static class Sub2QuotaProbe
{
    [DllImport("advapi32.dll")]
    private static extern int RegOverridePredefKey(IntPtr key,IntPtr value);
    private const string ExampleSub2Origin="https://sub2.example.invalid";
    private const string Tokens = @"{""access_token"":""synthetic-access"",""refresh_token"":""synthetic-refresh"",""expires_in"":3600}";
    private const string Budget = @"{""balance"":{""limit"":1000,""available"":754,""frozen"":100,""reserved"":25,""starts_at"":""2026-11-23T08:00:00+08:00"",""ends_at"":""2026-11-30T08:00:00+08:00""}}";
    private static int passed;

    private static void Check(bool value, string test)
    {
        if (!value) throw new Exception(test);
        Console.WriteLine("PASS " + test);
        passed++;
    }

    private sealed class FakeHttp : HttpMessageHandler
    {
        internal readonly Queue<Func<HttpRequestMessage,HttpResponseMessage>> Route =
            new Queue<Func<HttpRequestMessage,HttpResponseMessage>>();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Check(request.RequestUri.GetLeftPart(UriPartial.Authority) == ExampleSub2Origin, "requests stay on the Sub2 HTTPS origin");
            return Task.FromResult(Route.Dequeue()(request));
        }

        internal void Reply(string path, HttpMethod method, HttpStatusCode code, string payload, string bearer = null, string field = null)
        {
            Route.Enqueue(request => {
                Check(request.RequestUri.AbsolutePath == "/api/v1" + path && request.Method == method, "only " + method + " " + path);
                Check((request.Headers.Authorization == null ? null : request.Headers.Authorization.Parameter) == bearer,
                    "correct bearer scope for " + path);
                if (field != null) Check(request.Content.ReadAsStringAsync().Result.Contains(field), "synthetic credential field on " + path);
                return new HttpResponseMessage(code) { Content = new StringContent("{\"code\":0,\"data\":" + payload + "}",System.Text.Encoding.UTF8,"application/json") };
            });
        }
    }

    private static void Capture(FrameworkElement element,string name)
    {
        element.UpdateLayout();
        var image=new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(element.ActualWidth),(int)Math.Ceiling(element.ActualHeight),
            96,96,System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(element);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        var directory=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","evidence");
        using(var file=System.IO.File.Create(System.IO.Path.Combine(directory,name+".png")))png.Save(file);
    }

    [STAThread]
    private static int Main()
    {
        var currentUser=new IntPtr(unchecked((int)0x80000001));
        string fixture=@"Software\Sub2Plus.MemberProbe."+Guid.NewGuid().ToString("N");
        RegistryKey hive=null;
        try {
            hive=Registry.CurrentUser.CreateSubKey(fixture);
            Check(RegOverridePredefKey(currentUser,hive.Handle.DangerousGetHandle())==0,"member probe preferences are isolated");
            int device;
            long member;
            string handoff = "sub2-codex://connect/42/17?site=" + Uri.EscapeDataString(ExampleSub2Origin);
            Check(CodexConnection.IsBoundLink(handoff) &&
                  !CodexConnection.IsBoundLink("sub2-codex://connect/42/17?site=http%3A%2F%2Fexample.invalid") &&
                  !CodexConnection.IsBoundLink("sub2-codex://configure/42"),
                  "first-run setup guidance only accepts a bound HTTPS-shaped link");
            Check(CodexConnection.ParseBoundRequest(handoff, ExampleSub2Origin, out device, out member) && device == 42 && member == 17, "browser handoff keeps device and member");
            Check(!CodexConnection.ParseBoundRequest(handoff, "https://other.example.invalid", out device, out member), "browser handoff rejects a different configured service");
            Check(!CodexConnection.ParseBoundRequest("sub2-codex://configure/42", ExampleSub2Origin, out device, out member), "browser handoff rejects the former unbound format");
            var discovery = new FakeHttp();
            discovery.Reply("/settings/public", HttpMethod.Get, HttpStatusCode.OK,
                @"{""registration_enabled"":false,""totp_enabled"":true,""site_name"":""Example gateway""}");
            Check(Sub2QuotaApi.DetectAsync(ExampleSub2Origin,discovery,CancellationToken.None).GetAwaiter().GetResult(),
                "public configuration identifies Sub2 without credentials");
            var fallback = new FakeHttp();
            fallback.Reply("/settings/public", HttpMethod.Get, HttpStatusCode.NotFound,"null");
            Check(!Sub2QuotaApi.DetectAsync(ExampleSub2Origin,fallback,CancellationToken.None).GetAwaiter().GetResult(),
                "unknown public endpoint follows the CPA credential flow");
            var generic = new FakeHttp();
            generic.Reply("/settings/public", HttpMethod.Get, HttpStatusCode.OK,@"{""site_name"":""Example site""}");
            Check(!Sub2QuotaApi.DetectAsync(ExampleSub2Origin,generic,CancellationToken.None).GetAwaiter().GetResult(),
                "unrelated JSON does not select Sub2");
            var scenario = new FakeHttp();
            string saved = null;
            scenario.Reply("/auth/login", HttpMethod.Post, HttpStatusCode.OK, @"{""requires_2fa"":true,""temp_token"":""synthetic-challenge""}", field:"synthetic-password");
            scenario.Reply("/auth/login/2fa", HttpMethod.Post, HttpStatusCode.OK, Tokens, field:"synthetic-challenge");
            scenario.Reply("/team-budget/balance", HttpMethod.Get, HttpStatusCode.OK, Budget, "synthetic-access");
            scenario.Reply("/team-budget/balance", HttpMethod.Get, HttpStatusCode.Unauthorized, "null", "synthetic-access");
            scenario.Reply("/auth/refresh", HttpMethod.Post, HttpStatusCode.OK, Tokens.Replace("synthetic-access", "rotated-access").Replace("synthetic-refresh", "rotated-refresh"), field:"synthetic-refresh");
            scenario.Reply("/team-budget/balance", HttpMethod.Get, HttpStatusCode.NotFound, "null", "rotated-access");
            scenario.Reply("/team-budget", HttpMethod.Get, HttpStatusCode.NotFound, "null", "rotated-access");
            scenario.Reply("/keys/codex-devices", HttpMethod.Get, HttpStatusCode.OK,
                @"{""items"":[],""pages"":1}", "rotated-access");
            scenario.Reply("/groups/available", HttpMethod.Get, HttpStatusCode.OK, "[]", "rotated-access");
            scenario.Reply("/keys/codex-devices", HttpMethod.Get, HttpStatusCode.OK,
                @"{""items"":[{""id"":42}],""pages"":1}", "rotated-access");
            scenario.Reply("/team-budget", HttpMethod.Get, HttpStatusCode.NotFound, "null", "rotated-access");
            scenario.Reply("/keys/codex-devices", HttpMethod.Get, HttpStatusCode.OK,
                @"{""items"":[{""id"":42},{""id"":43}],""pages"":1}", "rotated-access");
            scenario.Reply("/team-budget", HttpMethod.Get, HttpStatusCode.NotFound, "null", "rotated-access");
            scenario.Reply("/auth/logout", HttpMethod.Post, HttpStatusCode.OK, "{}", field:"rotated-refresh");
            using (var api = new Sub2QuotaApi(scenario, ExampleSub2Origin, () => saved, value => saved = value)) {
                var challenge = api.SignInAsync("test@sub2.invalid","synthetic-password",CancellationToken.None).GetAwaiter().GetResult();
                Check(challenge == "synthetic-challenge" && saved == null, "MFA required before retaining a session");
                api.CompleteSignInAsync(challenge,"123456",CancellationToken.None).GetAwaiter().GetResult();
                Check(saved == "synthetic-refresh" && api.HasSession(), "only refresh token retained after login");
                var result = api.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                var account = result.accounts.Single();
                Check(account.weekly.remainingPercent == 75 && account.fiveHour == null && result.selection == null, "weekly percentage floored and no fabricated five-hour window or routing");
                Check(account.quotaNote.Contains("部分额度待核对") && account.quotaNote.Contains("有请求正在结算"), "pending and frozen displayed separately");
                var popup = new QuotaPopup();
                try {
                    popup.SetSource(ExampleSub2Origin,true,null);
                    popup.SetData(result);
                    var root = (FrameworkElement)typeof(QuotaPopup).GetField("root",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(popup);
                    Check(((StackPanel)root.FindName("TeamBudgetPanel")).Visibility==Visibility.Visible &&
                          ((TextBlock)root.FindName("TeamPercent")).Text==75.4.ToString("0.#")+"%", "WPF card shows cycle allowance");
                    Check(((TextBlock)root.FindName("TeamReset")).Text.Contains("UTC"), "WPF card shows the reset time zone");
                    Check(((StackPanel)root.FindName("FiveMetric")).Visibility==Visibility.Collapsed &&
                          ((Panel)root.FindName("RoutingActions")).Visibility==Visibility.Collapsed, "Sub2 card hides five-hour and routing controls");
                    Check(((TextBlock)root.FindName("TeamBudgetNote")).Text.Contains("冻结待核对") &&
                          ((TextBlock)root.FindName("TeamFrozenUnits")).Text=="100" &&
                          ((TextBlock)root.FindName("TeamReservedUnits")).Text=="25", "WPF card distinguishes frozen and reserved detail");
                    Check(((DockPanel)root.FindName("AccountHeader")).Visibility==Visibility.Collapsed &&
                          !((Border)root.FindName("StateBadge")).IsVisible,
                          "Sub2 detail omits the repeated account heading and badge");
                    Check(((TextBlock)root.FindName("FailureText")).Visibility==Visibility.Collapsed,
                          "the success layout has no empty feedback row");
                    Check(AccountPresentation.QuotaParts(account,false).Single()=="周 75%" &&
                          AccountPresentation.QuotaParts(account,true).Single()=="周 75%",
                          "taskbar uses the same short weekly label at both widths");
                    popup.SetData(new QuotaResult { accounts = new List<QuotaAccount>{
                        new QuotaAccount { alias="cpa-test", weekly=new QuotaWindow(), supported=true } },
                        selection=new AccountSelection { mode="auto" } });
                    popup.SetSource(null,true,"fake-bound");
                    Check(((Panel)root.FindName("RoutingActions")).Visibility==Visibility.Visible &&
                          ((TextBlock)root.FindName("WeekTitle")).Text=="周额度", "switching to CPA restores its label and routing controls");
                    var button = (Button)root.FindName("SaveKeyButton");
                    var server = (TextBox)root.FindName("ServerInput");
                    var addressPanel = (StackPanel)root.FindName("AddressStep");
                    var cpaPanel = (StackPanel)root.FindName("CpaStep");
                    var sub2Panel = (StackPanel)root.FindName("Sub2Step");
                    var next = new Action(() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                    var back = new Action(() => ((Button)root.FindName("BackButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                    int committed = 0;
                    popup.KeySaveRequested += (value, memberLogin) => { committed++; popup.KeySaved(); };
                    popup.ReuseSub2Session = origin => false;
                    popup.DetectSub2 = (origin, token) => Task.FromResult(origin==ExampleSub2Origin);
                    popup.AuthenticateSub2 = (origin, mail, secret, step, token) => {
                        Check(origin==ExampleSub2Origin,"member credentials remain on the selected Sub2 origin");
                        if (step == null) {
                            Check(mail=="member@sub2.invalid" && secret=="synthetic-password", "Sub2 fields submit inside the existing WPF window");
                            return Task.FromResult("fixture-mfa");
                        }
                        Check(step=="fixture-mfa" && secret=="123456", "verification submits the six-digit code with the challenge");
                        return Task.FromResult<string>(null);
                    };
                    popup.ShowKeyEditor(null);
                    Check(addressPanel.Visibility==Visibility.Visible && cpaPanel.Visibility==Visibility.Collapsed &&
                        sub2Panel.Visibility==Visibility.Collapsed && (string)button.Content=="下一步", "first step only displays the service address");
                    server.Text="http://sub2.example.invalid";
                    next();
                    Check(addressPanel.Visibility==Visibility.Visible && committed==0, "invalid address stays in step one");
                    server.Text="https://cpa.example.invalid";
                    next();
                    Check(cpaPanel.Visibility==Visibility.Visible && sub2Panel.Visibility==Visibility.Collapsed &&
                        addressPanel.Visibility==Visibility.Collapsed, "CPA address reveals only the API Key step");
                    ((PasswordBox)root.FindName("KeyInput")).Password="fake-draft";
                    back();
                    Check(addressPanel.Visibility==Visibility.Visible &&
                        ((PasswordBox)root.FindName("KeyInput")).Password.Length==0, "back clears the draft and restores address entry");
                    server.Text=ExampleSub2Origin;
                    next();
                    Check(sub2Panel.Visibility==Visibility.Visible && cpaPanel.Visibility==Visibility.Collapsed &&
                        ((StackPanel)root.FindName("Sub2EmailRow")).Visibility==Visibility.Visible, "Sub2 address reveals only the member login step");
                    ((TextBox)root.FindName("Sub2Email")).Text="member@sub2.invalid";
                    ((PasswordBox)root.FindName("Sub2Secret")).Password="synthetic-password";
                    next();
                    Check((string)button.Content=="验证" && ((StackPanel)root.FindName("Sub2EmailRow")).Visibility==Visibility.Collapsed,
                        "MFA is shown only when the member login requires it");
                    ((PasswordBox)root.FindName("Sub2Secret")).Password="123456";
                    next();
                    Check(committed==1 && ((StackPanel)root.FindName("HomePage")).Visibility==Visibility.Visible,
                        "successful login closes the flow within the same window");
                    popup.ReuseSub2Session=origin=>origin==ExampleSub2Origin;
                    popup.ShowKeyEditor(null);
                    server.Text=ExampleSub2Origin;
                    next();
                    Check(committed==2 && ((StackPanel)root.FindName("HomePage")).Visibility==Visibility.Visible,
                        "existing Sub2 session is reused without extra credential fields");
                    const string recovery = "助手与网页登录的成员不一致。";
                    popup.ShowKeyEditor(null,recovery);
                    server.Text=ExampleSub2Origin;
                    next();
                    Check(committed==2 && sub2Panel.Visibility==Visibility.Visible &&
                          ((TextBlock)root.FindName("KeyError")).Text==recovery,
                          "handoff recovery shows the reason and never reuses the mismatched session");
                    int browserRequests = 0;
                    popup.EnableBrowserConnectionRequested += () => { browserRequests++; };
                    ((Button)root.FindName("EnableBrowserConnection")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(browserRequests==1,"settings expose explicit browser connection activation");
                    popup.SetSource(ExampleSub2Origin,true,null);
                    popup.ShowSettings();
                    Check(((StackPanel)root.FindName("HomePage")).Visibility==Visibility.Collapsed &&
                          ((StackPanel)root.FindName("SettingsPage")).Visibility==Visibility.Visible,
                          "Codex controls are reached through settings without covering the quota view");
                    var options=(Expander)root.FindName("CodexOptions");
                    Check(!options.IsExpanded &&
                          ((Button)root.FindName("TeamSetupButton")).IsVisible &&
                          ((Button)root.FindName("OfficialCodexButton")).IsVisible,
                          "first view exposes the two launch choices and collapses advanced settings");
                    Capture(root,"codex-profiles-audit");
                    options.IsExpanded=true;
                    root.UpdateLayout();
                    Check(((ComboBox)root.FindName("DefaultCodex")).IsVisible, "expanding startup options exposes the saved profile selector");
                    Capture(root,"codex-profiles-expanded");
                    var profile = (ComboBox)root.FindName("DefaultCodex");
                    var openDefault = (Button)root.FindName("OpenDefaultCodex");
                    var saveDefault = (Button)root.FindName("SaveDefaultCodex");
                    var savedProfiles = new List<bool>();
                    int openDefaultRequests = 0;
                    popup.DefaultCodexChanged += team => { savedProfiles.Add(team); popup.SetDefaultCodex(team); };
                    popup.OpenDefaultCodexRequested += () => { openDefaultRequests++; };
                    popup.SetDefaultCodex(false);
                    profile.SelectedIndex=1;
                    Check(savedProfiles.SequenceEqual(new[]{true}) && ((string)openDefault.Content).Contains("团队 Switchbox"),
                          "the current picker confirms the team default on selection");
                    saveDefault.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    openDefault.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(openDefaultRequests==0 && ((Grid)root.FindName("SwitchConfirmOverlay")).Visibility==Visibility.Visible,
                          "default launch waits for confirmation");
                    ((Button)root.FindName("ConfirmProceedButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(savedProfiles.SequenceEqual(new[]{true,true}) && ((string)openDefault.Content).Contains("团队 Switchbox") && openDefaultRequests==1,
                          "explicit save preserves the team default and the default launcher emits a separate action");
                    profile.SelectedIndex=0;
                    saveDefault.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(savedProfiles.SequenceEqual(new[]{true,true,false,false}) && ((string)openDefault.Content).Contains("官方 Codex"),
                          "switching the default back restores personal routing in the settings UI");
                    var testExe = Assembly.GetExecutingAssembly().Location;
                    var testHome = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"profile-fixture");
                    var teamDesktop = new CodexDesktop(testHome,testExe,testExe,"synthetic-key","gpt-5",ExampleSub2Origin+"/v1");
                    var onboarding = new CodexActions(teamDesktop,false,true);
                    var defaultChoice = (CheckBox)onboarding.View.FindName("MakeTeamDefault");
                    Check(defaultChoice.Visibility==Visibility.Visible && defaultChoice.IsChecked==false,
                          "onboarding offers team default without preselecting it");
                    defaultChoice.IsChecked=true;
                    Check(!onboarding.MakeTeamDefault,"checking the option does not save it before a successful launch");
                    var projectChat=new CodexDesktop.Chat { Title="发布计划", ProjectDirectory=@"E:\fixtures\example-project" };
                    var legacyChat=new CodexDesktop.Chat { Title="个人笔记" };
                    Check(projectChat.Matches("EXAMPLE-PROJECT") && projectChat.Matches("发布") &&
                          !legacyChat.Matches("EXAMPLE-PROJECT") && legacyChat.Matches("笔记"),
                          "history search matches local project paths and still supports chats without projects");
                    var prepared=0;
                    var confirmation=popup.ShowCodexEditor(null,false,true,option=>{
                        prepared++;
                        return Task.FromResult(teamDesktop);
                    },ExampleSub2Origin,"成员 #17 · 设备密钥 #42",scanChats:()=>new List<CodexDesktop.Chat>());
                    var content=(ContentControl)root.FindName("CodexPage");
                    var view=(StackPanel)content.Content;
                    Check(prepared==0 && ((Border)view.FindName("SeparateChoice")).Visibility==Visibility.Collapsed &&
                          ((TextBlock)view.FindName("TeamOrigin")).Text==ExampleSub2Origin,
                          "opening a bound link shows two choices before reading a device key");
                    Capture(root,"codex-team-connect-review");
                    ((Button)view.FindName("CancelChoice")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(confirmation.IsCompleted && confirmation.Result==null && prepared==0,
                          "cancelling a bound connection never prepares a desktop");
                    popup.ShowCodexEditor(teamDesktop,false);
                    var history=(StackPanel)content.Content;
                    var flow=(CodexActions)typeof(QuotaPopup).GetField("codexActions",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(popup);
                    var otherChat=new CodexDesktop.Chat { Title="桌面界面复核", ProjectDirectory=@"E:\fixtures\example-project", Updated="12-03 08:20" };
                    typeof(CodexActions).GetMethod("SetHistory",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(flow,new object[]{new List<CodexDesktop.Chat>{projectChat,legacyChat,otherChat}});
                    ((Button)history.FindName("ChooseOld")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    ((ComboBox)history.FindName("ProjectFilter")).SelectedIndex=1;
                    var chats=(ListBox)history.FindName("Chats");
                    ((Button)history.FindName("SelectAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(chats.Items.Count==2 && chats.SelectedItems.Count==2 &&
                          ((TextBlock)history.FindName("SelectionCount")).Text.Contains("已选 2") &&
                          ((string)((Button)history.FindName("Copy")).Content).Contains("导入并续聊") &&
                          !System.IO.Directory.Exists(testHome),
                          "select all applies only to visible project chats, and import waits for the explicit action");
                    Capture(root,"codex-history-review");
                    ((ComboBox)history.FindName("ProjectFilter")).SelectedIndex=0;
                    Check(chats.Items.Count==3 && chats.SelectedItems.Count==2,"clearing the project filter keeps previous checks");
                    var personalLaunch=CodexDesktop.PersonalLaunch(testExe,testHome);
                    var teamLaunch=teamDesktop.DesktopLaunch(null,false,true);
                    Check(personalLaunch.EnvironmentVariables["CODEX_HOME"]==testHome &&
                          personalLaunch.EnvironmentVariables["SUB2_CODEX_API_KEY"]==null &&
                          !personalLaunch.Arguments.Contains("--user-data-dir") &&
                          teamLaunch.Arguments.Contains("sub2-team.desktop") &&
                          teamLaunch.EnvironmentVariables["SUB2_DESKTOP_CONFIG_OVERRIDES"].Contains("sub2-team"),
                          "personal and team launch plans keep separate desktop state and credentials");
                } finally { popup.Shutdown(); }
                var unavailable = api.ReadAsync(CancellationToken.None).GetAwaiter().GetResult().accounts.Single();
                Check(saved == "rotated-refresh" && unavailable.weekly == null && unavailable.quotaNote.Contains("尚未分配"), "refresh rotation and unconfigured budget handled");
                Check(api.CodexOptionsAsync(CancellationToken.None).GetAwaiter().GetResult().Length==0, "no available device or group is reported explicitly");
                Check(api.CodexOptionsAsync(CancellationToken.None).GetAwaiter().GetResult().Single().Id==42, "sole device can be selected without returning to the website");
                Check(api.CodexOptionsAsync(CancellationToken.None).GetAwaiter().GetResult().Select(option=>option.Id).SequenceEqual(new long[]{42,43}), "multiple devices require explicit selection");
                bool cleared = false;
                api.ForgetAsync(CancellationToken.None, ()=>cleared=true).GetAwaiter().GetResult();
                Check(cleared,"sign-out requests removal of saved device bindings");
                Check(saved == null && scenario.Route.Count == 0, "sign-out removes token and sends no extra requests");
            }
            var negative = Sub2QuotaApi.MakeQuota(new Sub2QuotaApi.Balance {
                limit=100, available=-5, reserved=0, frozen=0,
                starts_at="2026-11-27T08:00:00+08:00", ends_at="2026-11-28T08:00:00+08:00"
            }).accounts.Single();
            Check(negative.weekly.remainingPercent==0 && negative.quotaPeriod=="个人周期额度", "short custom period and negative availability handled");
            Console.WriteLine("Total " + passed + " passed.");
            return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally {
            RegOverridePredefKey(currentUser,IntPtr.Zero);
            if(hive!=null)hive.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(fixture,false);
        }
    }
}
