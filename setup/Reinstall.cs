using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace FocusGuardSetup
{
    // Desktop policy and usage files live in Data. The replacement manifest
    // contains only program files shipped with FocusGuard.
    internal sealed class Reinstall
    {
        readonly string folder, incoming, backup;
        readonly string[] files;
        readonly List<string> installed = new List<string>();
        readonly List<string> retired = new List<string>();

        internal Reinstall(string folder, string incoming, string backup, IEnumerable<string> names)
        {
            this.folder = folder;
            this.incoming = incoming;
            this.backup = backup;
            files = names.ToArray();
        }

        internal void Validate()
        {
            foreach (string name in files)
            {
                if (Path.GetFileName(name) != name || String.IsNullOrWhiteSpace(name))
                    throw new InvalidDataException("Invalid program manifest.");
                var staged = new FileInfo(Path.Combine(incoming, name));
                if (!staged.Exists || staged.Length == 0)
                    throw new InvalidDataException("Installer payload is missing " + name + ".");
                RejectRedirect(Path.Combine(folder, name));
            }
        }

        internal static void RejectRedirect(string path)
        {
            try {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Redirected installation path: " + path);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        static void MoveProgramFile(string source, string destination)
        {
            // The service can report Stopped just before Windows releases its image.
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(source, destination); return; }
                catch (IOException error)
                {
                    int code = error.HResult & 0xffff;
                    if ((code != 32 && code != 33) || attempt == 40) throw;
                    Thread.Sleep(250);
                }
            }
        }

        internal static void CleanStage(string stage, IEnumerable<string> programFiles, IEnumerable<string> snapshots)
        {
            string next = Path.Combine(stage, "Incoming"), previous = Path.Combine(stage, "Previous");
            RejectRedirect(stage); RejectRedirect(next); RejectRedirect(previous);
            foreach (string name in programFiles)
            {
                File.Delete(Path.Combine(next, name));
                File.Delete(Path.Combine(previous, name));
            }
            foreach (string name in snapshots) File.Delete(Path.Combine(previous, name));
            Directory.Delete(next);
            Directory.Delete(previous);
            Directory.Delete(stage);
        }

        internal void Run(string executingFile, Func<bool> hasService, Action stopExisting,
            Action register, Action createService, Action configure, Action verify,
            Action beforeRestore, Action restoreRegistration)
        {
            Validate();
            bool existed = hasService();
            bool activationStarted = false;
            try
            {
                if (existed) stopExisting();
                foreach (string name in files)
                {
                    string target = Path.Combine(folder, name);
                    if (String.Equals(target, executingFile, StringComparison.OrdinalIgnoreCase))
                        continue; // Setup invoked from its installed copy already has these exact bytes.
                    if (File.Exists(target))
                    {
                        MoveProgramFile(target, Path.Combine(backup, name));
                        retired.Add(name);
                    }
                    MoveProgramFile(Path.Combine(incoming, name), target);
                    installed.Add(name);
                }
                activationStarted = true;
                register();
                if (!existed) createService();
                configure();
                verify();
            }
            catch (Exception failure)
            {
                try
                {
                    if (activationStarted) beforeRestore();
                    foreach (string name in installed.AsEnumerable().Reverse())
                        File.Delete(Path.Combine(folder, name));
                    foreach (string name in retired.AsEnumerable().Reverse())
                        MoveProgramFile(Path.Combine(backup, name), Path.Combine(folder, name));
                    restoreRegistration();
                }
                catch (Exception rollback)
                {
                    throw new IOException("Installation failed: " + failure.Message +
                        " Restoration also failed: " + rollback.Message +
                        ". Retained previous files at " + backup, new AggregateException(failure, rollback));
                }
                throw;
            }
        }
    }
}
