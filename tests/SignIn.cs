using System;
using System.IO;
using System.Linq;

namespace FocusGuard
{
    static partial class Tests
    {
        static void SignInTests()
        {
            const string folder = @"C:\Program Files\FocusGuard Desktop";
            const string run = SignInStartup.Run, approved = SignInStartup.Approved, name = SignInStartup.Name;
            var store = new MemoryStore();
            var startup = new SignInStartup(store, folder);
            Func<byte[]> approval = () => (byte[])store.Get(approved, name);
            store.Put(run, "Another app", "Other.exe");
            store.Put(approved, "Another app", new byte[] { 7 });
            Check(!startup.IsEnabled(), "Missing startup entry is off");
            startup.Install(false);
            string tray = "\"" + Path.Combine(folder, "FocusGuard.exe") + "\" --tray";
            Check(startup.IsEnabled() && (string)store.Get(run, name) == tray, "Clean install registers quoted tray command and defaults on");
            startup.Set(false);
            var off = approval();
            Check(!startup.IsEnabled() && off[0] == 3 && BitConverter.ToInt64(off, 4) > 0, "Disabling records the Windows disable time");
            Check((string)store.Get(run, name) == tray, "Disabled tray entry stays visible in Windows startup settings");
            startup.Set(false);
            var reopened = new SignInStartup(store, folder);
            reopened.Install(true);
            Check(!reopened.IsEnabled() && Object.ReferenceEquals(off, approval()), "Repeat disable and reinstall preserve existing Windows choice and time");
            startup.Set(true);
            Check(startup.IsEnabled() && approval()[0] == 2 && BitConverter.ToInt64(approval(), 4) == 0, "Enabling clears the disable time");
            startup.Install(true);
            Check(startup.IsEnabled(), "Reinstall also preserves enabled startup");
            var external = new byte[16];
            external[0] = 7;
            external[15] = 13;
            store.Put(approved, name, external);
            Check(!startup.IsEnabled(), "A disable from Windows takes effect on the next read");
            startup.Set(true);
            Check(approval()[0] == 6 && approval()[15] == 13 && external[0] == 7, "Toggle preserves Windows record family and extra data");
            startup.Set(false);
            Check(approval()[0] == 7 && approval()[15] == 13, "Windows alternate record family round-trips");
            store.FailWritePath = approved;
            Reject(() => startup.Set(true), "Failed enable is reported");
            Check(!startup.IsEnabled(), "Failed enable preserves effective state");
            store.FailWritePath = null;
            startup.Set(true);
            Check(startup.IsEnabled(), "Enable can be retried");
            store.Remove(run, name);
            startup.Install(true);
            Check(!startup.IsEnabled() && (string)store.Get(run, name) == tray, "Reinstall keeps a previously removed launch entry off");
            store.Remove(run, name);
            startup.Set(true);
            Check(startup.IsEnabled() && (string)store.Get(run, name) == tray, "Explicit enable repairs a missing launch command");
            store.Put(approved, name, new byte[] { 9 });
            Reject(() => startup.IsEnabled(), "Unknown approval data is reported");
            Reject(() => startup.Set(false), "Unknown Windows data is preserved");
            Check(approval().SequenceEqual(new byte[] { 9 }), "Unknown approval data stays intact");
            store.Put(run, name, "Other.exe --different");
            Reject(() => startup.Set(true), "Startup edits reject a conflicting command");
            Reject(() => startup.Install(true), "Reinstall detects a conflicting command");
            startup.Uninstall();
            Check((string)store.Get(run, name) == "Other.exe --different" && approval()[0] == 9, "Uninstall preserves a conflicting entry");
            store.Put(run, name, tray);
            startup.Uninstall();
            startup.Uninstall();
            Check(store.Get(run, name) == null && approval() == null, "Repeated uninstall cleans up both FocusGuard values");
            Check((string)store.Get(run, "Another app") == "Other.exe" && ((byte[])store.Get(approved, "Another app"))[0] == 7, "Other startup programs keep their command and approval");
        }
    }
}
