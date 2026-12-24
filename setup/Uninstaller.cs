using System;

namespace FocusGuardSetup
{
    static class Uninstaller
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 0) return Setup.Main(new[] { "--uninstall" });
            if (args.Length == 1 && (args[0] == "--uninstall" || args[0] == "--elevated-uninstall"))
                return Setup.Main(args);
            return 2;
        }
    }
}
