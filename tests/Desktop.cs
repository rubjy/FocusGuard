using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

namespace FocusGuard
{
    static partial class Tests
    {
        static partial void DesktopTests()
        {
            string folder = Path.Combine(Path.GetTempPath(), "fg-desktop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var disk = new Disk(folder);
                var s = new Saved();
                s.Config.Apps.Add(new Entry { Target = "GuardProbe.exe", Group = Config.DefaultGroupId });
                s.Config.Websites.Add(new Entry { Target = "example.test", Group = Config.DefaultGroupId });
                disk.Save(s);
                long elapsed = 0;
                var policy = new MemoryStore();
                var startup = new SignInStartup(policy, folder);
                startup.Install(false);
                startup.Set(false);
                using (var host = new Host(WindowsIdentity.GetCurrent().User.Value, folder, () => elapsed, on => BrowserPolicy.Apply(policy, on), startup: startup))
                {
                    string binary = Path.Combine(folder, "GuardProbe.exe");
                    File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), binary);
                    for (int run = 0; run < 2; run++)
                        using (var p = Process.Start(new ProcessStartInfo(binary, "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false }))
                        {
                            try
                            {
                                host.Reconcile();
                                Check(p.WaitForExit(3000), run == 0 ? "Startup reconciliation closes already-running target" : "Repeated launch is closed");
                            }
                            finally
                            {
                                if (!p.HasExited)
                                    p.Kill();
                            }
                        }

                    host.E.Apply(Json.Read<Config>(Json.Write(host.E.Data.Config)), on => {});
                    string pipeName = "FocusGuard.Tests." + Guid.NewGuid().ToString("N");
                    using (var server = new PipeServer(WindowsIdentity.GetCurrent().User.Value, host.Handle, pipeName, Process.GetCurrentProcess().MainModule.FileName))
                    {
                        server.Start();
                        Func<Request, Answer> send = r =>
                        {
                            using (var p = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeAccessRights.ReadWrite, System.IO.Pipes.PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None))
                            {
                                p.Connect(3500);
                                Frame.Put(p, Json.Write(r));
                                return Json.Read<Answer>(Frame.Get(p));
                            }
                        };
                        Check(send(new Request { Op = "view" }).Ok, "Owner can read across the real control pipe");
                        string token;
                        using (var life = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeAccessRights.ReadWrite,
                            System.IO.Pipes.PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None)) {
                            life.Connect(3500);
                            Frame.Put(life, Json.Write(new Request { Op = "window" }));
                            var response = Json.Read<Answer>(Frame.Get(life));
                            Check(response.Ok, "Verified desktop opens a window connection");
                            token = response.Value;
                            Check(send(new Request { Op = "set-lock", Window = token, Enabled = true, Time = TimeSpan.FromDays(3).Ticks }).Ok, "Toggle committed over pipe");
                            var denied = send(new Request { Op = "apply", Window = token, Config = host.E.Data.Config });
                            Check(!denied.Ok && denied.Value.Contains("locked"), "Locked mutation rejected over control pipe");
                            var changeStartup = send(new Request { Op = "set-startup", Window = token, Enabled = true });
                            Check(!changeStartup.Ok && changeStartup.Value.Contains("locked") && !startup.IsEnabled(), "Countdown blocks startup changes over the control pipe");
                        }
                        Check(System.Threading.SpinWait.SpinUntil(() => {
                            var reply = send(new Request { Op = "view", Window = token });
                            return reply.Ok && !Json.Read<Snapshot>(reply.Value).Wait.WindowOpen;
                        }, 4000), "Disconnect revokes the window token");
                        Check(!send(new Request { Op = "_windowOpened" }).Ok, "Internal window operation rejected from peers");
                        Check(!send(new Request { Op = "pin" }).Ok, "Legacy PIN operation removed");
                    }

                    Application.EnableVisualStyles();
                    string latest = null;
                    Func<WindowConnection> open = () => {
                        var id = host.Handle(new Request { Op = "_windowOpened" });
                        latest = id;
                        return new WindowConnection(id, () => host.Handle(new Request { Op = "_windowClosed", Window = id }));
                    };
                    bool failView = false, forceNotice = false;
                    Func<Request, string> handle = request => {
                        if (request.Op == "view" && failView) throw new IOException("Temporarily disconnected");
                        string reply = host.Handle(request);
                        if (request.Op != "pulse" || !forceNotice) return reply;
                        var pulse = Json.Read<Pulse>(reply);
                        pulse.Notice = new Notice { Serial = 798, Label = "Countdown notice probe", Reason = "Restricted" };
                        return Json.Write(pulse);
                    };
                    using (var desk = new Desk(handle, false, open))
                    {
                        desk.ShowInTaskbar = false;
                        desk.StartPosition = FormStartPosition.Manual;
                        desk.Location = new Point(-24000, -24000);
                        desk.Show();
                        Application.DoEvents();
                        Check(OnlyCountdown(desk, "3d 00:00:00"), "First frame of an already locked installation contains only the countdown");
                        foreach (string page in Desk.Pages)
                        {
                            desk.Go(page);
                            Check(OnlyCountdown(desk, "3d 00:00:00"), "Locked route exposes no controls: " + page);
                        }
                        failView = true;
                        desk.Go("Settings");
                        Check(OnlyCountdown(desk, "3d 00:00:00"), "A failed refresh cannot reveal the dashboard");
                        failView = false;
                        desk.TrayMenu.Show(desk, Point.Empty);
                        Check(!desk.TrayMenu.Visible, "The tray menu cannot open over an active countdown");
                        elapsed += TimeSpan.FromSeconds(2).Ticks;
                        forceNotice = true;
                        Check(PumpUntil(() => OnlyCountdown(desk, "2d 23:59:58")), "The countdown advances without input");
                        Check(Application.OpenForms.Cast<Form>().All(f => f == desk), "An enforcement notice cannot cover the countdown");
                        forceNotice = false;
                        var oldWindow = latest;
                        SendMessage(desk.Handle, 0x104, (IntPtr)Keys.F4, new IntPtr(1 << 29));
                        Check(!desk.Visible && !host.E.WaitFor(oldWindow).WindowOpen, "Alt+F4 closes the borderless window and ends its session");
                        Check(MenuOptions(desk) == "Open,Quit", "Default tray menu contains exactly Open and Quit");
                        desk.TrayMenu.Items[0].PerformClick();
                        Check(desk.Visible, "Tray Open restores the main window");
                        Check(latest != oldWindow && OnlyCountdown(desk, "3d 00:00:00"), "Tray reopen restarts the entire wait");
                        desk.OpenDashboard();
                        Check(OnlyCountdown(desk, "3d 00:00:00"), "Second launch cannot expose the dashboard");
                        elapsed += TimeSpan.FromDays(3).Ticks;
                        Check(PumpUntil(() => Labels(desk).Contains("Dashboard")), "Expiry automatically restores navigation");
                        Check(desk.FormBorderStyle == FormBorderStyle.Sizable, "Window controls return at expiry");
                        foreach (string page in Desk.Pages)
                        {
                            desk.Go(page);
                            desk.PerformLayout();
                            Check(Labels(desk).Contains(page), "Page rendered: " + page);
                            Check(!Labels(desk).Contains("Service unavailable"), "Page loaded: " + page);
                        }
                        desk.Go("Settings Lock");
                        var ready = AllControls(desk).OfType<CheckBox>().Single(x => x.Text == "Settings lock");
                        Check(ready.Enabled, "Desktop enables the toggle automatically at expiry");
                        ready.AccessibilityObject.DoDefaultAction();
                        Check(!host.E.Data.LockEnabled, "User can turn the toggle off after expiry");
                        GroupEditorTests(desk, host);
                        desk.Go("Settings");
                        Func<CheckBox> startupBox = () => AllControls(desk).OfType<CheckBox>().Single(x => x.Text == "Start FocusGuard when I sign in");
                        Check(startupBox().Enabled && !startupBox().Checked, "Settings reflects disabled Windows startup");
                        string configBefore = Json.Write(host.E.Data.Config);
                        startupBox().AccessibilityObject.DoDefaultAction();
                        Check(startup.IsEnabled() && startupBox().Checked, "Clicking the startup setting enables the registered tray launch");
                        startupBox().AccessibilityObject.DoDefaultAction();
                        Check(!startup.IsEnabled() && !startupBox().Checked, "Clicking again disables the registered tray launch");
                        Check(Json.Write(host.E.Data.Config) == configBefore, "Startup changes leave active rule and browser settings intact");
                        desk.Go("Dashboard");
                        startup.Set(true);
                        desk.Go("Settings");
                        Check(startupBox().Checked, "Reopening Settings reads changes made outside FocusGuard");
                        startupBox().AccessibilityObject.DoDefaultAction();
                        AllControls(desk).OfType<CheckBox>().Single(x => x.Text == "Hide Quit from the tray menu").AccessibilityObject.DoDefaultAction();
                        Check(MenuOptions(desk) == "Open", "Hide Quit removes the menu item immediately");
                        desk.Close();
                        desk.TrayMenu.Items[0].PerformClick();
                        Check(MenuOptions(desk) == "Open", "Quit remains hidden across a tray reopen");
                        desk.Go("Settings");
                        AllControls(desk).OfType<CheckBox>().Single(x => x.Text == "Hide Quit from the tray menu").AccessibilityObject.DoDefaultAction();
                        Check(MenuOptions(desk) == "Open,Quit", "Quit can be restored from Settings");
                        AllControls(desk).OfType<Button>().Single(b => b.Text == "Switch to dark mode").PerformClick();
                        Check(Style.Dark && desk.BackColor.GetBrightness() < 0.25f, "Dark mode immediately updates the main window");
                        Check(desk.TrayMenu.BackColor == Style.Surface, "Dark tray menu uses the selected palette");
                        using (var dialog = new Fields("Appearance test", 480, 300)) {
                            var input = dialog.Text("Target", "example.test");
                            dialog.Form.StartPosition = FormStartPosition.Manual;
                            dialog.Form.Location = new Point(-24000, -24000);
                            dialog.Form.ShowInTaskbar = false;
                            dialog.Form.Show();
                            Check(input.BackColor == Style.Surface && input.ForeColor == Style.Ink &&
                                dialog.Form.BackColor == desk.BackColor, "Dark editor matches the main window and its inputs remain readable");
                        }
                        AllControls(desk).OfType<Button>().Single(b => b.Text == "Switch to light mode").PerformClick();
                        Check(!Style.Dark && desk.BackColor.GetBrightness() > 0.8f, "Light mode restores the original palette");
                        AllControls(desk).OfType<Button>().Single(b => b.Text == "Switch to dark mode").PerformClick();
                        desk.Go("Groups");
                        var table = AllControls(desk).OfType<ListView>().Single();
                        Check(table.OwnerDraw && table.BackColor == Style.Surface && table.ForeColor == Style.Ink, "Group lists use dark headers and readable body text");
                        using (var b = new Bitmap(desk.Width, desk.Height))
                        {
                            desk.DrawToBitmap(b, desk.ClientRectangle);
                            string capture = Environment.GetEnvironmentVariable("FOCUSGUARD_TEST_SCREENSHOT");
                            if (!String.IsNullOrEmpty(capture))
                                b.Save(capture, System.Drawing.Imaging.ImageFormat.Png);
                        }
                        desk.Go("Settings Lock");
                        var off = AllControls(desk).OfType<CheckBox>().Single(x => x.Text == "Settings lock");
                        off.AccessibilityObject.DoDefaultAction();
                        Check(host.E.WaitFor(latest).Locked && OnlyCountdown(desk, "3d 00:00:00"), "Turning on the lock immediately removes every page control");
                        var clock = desk.Controls.OfType<LockCountdown>().Single();
                        Check(clock.BackColor == Style.Paper && clock.ForeColor == Style.Ink && clock.BackColor.GetBrightness() < .25f, "Countdown honors dark mode");
                        string lockCapture = Environment.GetEnvironmentVariable("FOCUSGUARD_COUNTDOWN_SCREENSHOT");
                        if (!String.IsNullOrEmpty(lockCapture))
                            using (var b = new Bitmap(clock.Width, clock.Height)) {
                                clock.DrawToBitmap(b, clock.ClientRectangle);
                                b.Save(lockCapture, System.Drawing.Imaging.ImageFormat.Png);
                            }
                        clock.SetRemaining(long.MaxValue);
                        Check(clock.Text.StartsWith("10675199d ") && TextRenderer.MeasureText(clock.Text, clock.Font).Width <= clock.Width, "Longest supported duration fits the window");
                        desk.Close();
                        Check(!desk.Visible && MenuOptions(desk) == "Open,Quit", "Closing restores the configured tray menu");
                        Check(host.Handle(new Request { Op = "view" }) != null && host.E.WaitFor(null).Locked,
                            "Closing to the tray keeps enforcement active and resets the settings wait");
                    }
                    using (var hidden = new Desk(host.Handle, true, open))
                    {
                        latest = null;
                        hidden.ShowInTaskbar = false;
                        hidden.StartPosition = FormStartPosition.Manual;
                        hidden.Location = new Point(-24000, -24000);
                        hidden.Show();
                        Check(!hidden.Visible && latest == null, "Sign-in tray startup does not start the settings wait");
                        bool safeFirstFrame = false;
                        hidden.VisibleChanged += (sender, args) => {
                            if (hidden.Visible) safeFirstFrame = OnlyCountdown(hidden, "3d 00:00:00");
                        };
                        hidden.OpenDashboard();
                        Check(safeFirstFrame, "Tray startup shows only the full countdown before the first visible frame");
                        hidden.Close();
                        hidden.TrayMenu.Items[1].PerformClick();
                        Check(PumpUntil(() => hidden.IsDisposed), "Confirmed tray Quit closes the desktop after cleanup");
                        Reject(() => host.Handle(new Request { Op = "view" }), "Quit stops further enforcement requests");
                    }
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        static bool PumpUntil(Func<bool> condition)
        {
            var watch = Stopwatch.StartNew();
            while (!condition() && watch.ElapsedMilliseconds < 6000) {
                Application.DoEvents();
                System.Threading.Thread.Sleep(15);
            }
            return condition();
        }

        static bool OnlyCountdown(Desk desk, string text)
        {
            var clock = desk.Controls.OfType<LockCountdown>().SingleOrDefault();
            return desk.FormBorderStyle == FormBorderStyle.None && desk.Controls.Count == 1 &&
                clock != null && clock.Visible && clock.Text == text && !clock.TabStop &&
                clock.Bounds == desk.ClientRectangle && clock.Font.SizeInPoints >= 32;
        }

        static string MenuOptions(Desk desk)
        {
            return String.Join(",", desk.TrayMenu.Items.Cast<ToolStripItem>().Where(item => item.Available).Select(item => item.Text));
        }

        static System.Collections.Generic.IEnumerable<Control> AllControls(Control parent)
        {
            foreach (Control child in parent.Controls) {
                yield return child;
                foreach (var nested in AllControls(child)) yield return nested;
            }
        }

        static System.Collections.Generic.IEnumerable<string> Labels(Control control)
        {
            if (control is Label)
                yield return control.Text;
            foreach (Control child in control.Controls)
                foreach (var text in Labels(child))
                    yield return text;
        }
    }
}
