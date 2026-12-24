using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FocusGuard
{
    internal static partial class Style
    {
        public static readonly Color Navy = Color.FromArgb(24, 39, 54), Teal = Color.FromArgb(20, 104, 103);
        public static Button Button(string title, EventHandler click)
        {
            var b = new ThemedButton
            {
                Text = title,
                AutoSize = true,
                Height = 34,
                FlatStyle = FlatStyle.Flat,
                BackColor = Surface,
                ForeColor = Ink,
                Padding = new Padding(7, 3, 7, 3),
                Margin = new Padding(2, 3, 6, 3)
            };
            b.FlatAppearance.BorderColor = Border;
            b.Click += click;
            return b;
        }

        public static Form Dialog(string title, int width, int height)
        {
            var form = new Form
            {
                Text = title,
                ClientSize = new Size(width, height),
                StartPosition = FormStartPosition.CenterParent,
                Font = new Font("Segoe UI", 10),
                BackColor = Paper,
                ForeColor = Ink,
                Tag = new DialogMarker(),
                MinimizeBox = false,
                MaximizeBox = false,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                AutoScaleMode = AutoScaleMode.Dpi,
                AutoScroll = true
            };
            form.Load += (s, e) => ApplyDialog(form);
            return form;
        }

        public static IEnumerable<string> Installed()
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Several built-in tools have no App Paths registration or Start menu executable shortcut.
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (string relative in new[] { "explorer.exe", "regedit.exe", @"ImmersiveControlPanel\SystemSettings.exe",
                @"System32\taskmgr.exe", @"System32\cmd.exe", @"System32\mmc.exe", @"System32\control.exe",
                @"System32\WindowsPowerShell\v1.0\powershell.exe" })
            {
                string tool = Path.Combine(windows, relative);
                if (File.Exists(tool)) paths.Add(tool);
            }
            foreach (var view in new[]
            {
                RegistryView.Registry64,
                RegistryView.Registry32
            }

            )
                foreach (var hive in new[]
                {
                    RegistryHive.LocalMachine,
                    RegistryHive.CurrentUser
                }

                )
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var apps = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"))
                    {
                        if (apps == null)
                            continue;
                        foreach (string name in apps.GetSubKeyNames())
                            try
                            {
                                using (var k = apps.OpenSubKey(name))
                                {
                                    string path = Environment.ExpandEnvironmentVariables(Convert.ToString(k.GetValue("")).Trim('"'));
                                    if (File.Exists(path) && !ProcessGuard.Protected(path))
                                        paths.Add(path);
                                }
                            }
                            catch (System.Security.SecurityException)
                            {
                            }
                    }

            foreach (string menu in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs)
            }

            )
            {
                try
                {
                    var shellType = Type.GetTypeFromProgID("WScript.Shell");
                    if (shellType == null)
                        continue;
                    dynamic shell = Activator.CreateInstance(shellType);
                    foreach (string shortcut in Directory.EnumerateFiles(menu, "*.lnk", SearchOption.AllDirectories))
                        try
                        {
                            dynamic link = shell.CreateShortcut(shortcut);
                            string path = link.TargetPath;
                            if (!String.IsNullOrEmpty(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path) && !ProcessGuard.Protected(path))
                                paths.Add(path);
                            System.Runtime.InteropServices.Marshal.ReleaseComObject(link);
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                        }

                    System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            return paths.OrderBy(p => Path.GetFileName(p));
        }

        public static IEnumerable<string> Running()
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int session;
            using (var self = Process.GetCurrentProcess()) session = self.SessionId;
            foreach (var p in Process.GetProcesses())
                using (p)
                    try
                    {
                        if (p.SessionId != session)
                            continue;
                        string path = p.MainModule.FileName;
                        if (!ProcessGuard.Protected(path))
                            paths.Add(path);
                    }
                    catch (Exception)
                    {
                    }

            return paths.OrderBy(p => Path.GetFileName(p));
        }
    }
}
