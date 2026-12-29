// Windows .NET Framework 4.x helper. Only a copy in this instance's private
// work directory is started, so the distribution can replace its own helper.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Pictelier.Update {
    internal sealed class Updater {
        private static readonly string[] Owned = {"core", "licenses", "LICENSE", "NOTICE", "使用说明.txt", "Settings.exe", "Pictelier.exe"};
        private readonly string root, work, id, pool, pending, saved, stage;
        private bool marked, needsRepair, silent;
        private string from, to;

        private static void Require(bool ok) { if (!ok) throw new InvalidDataException(); }
        private static void Local(string name) {
            Require((File.GetAttributes(name) & FileAttributes.ReparsePoint) == 0);
        }
        // A previously selected data folder can outlive a settings change. Never relocate it into a backup.
        private static void CheckProgramTree(string directory) {
            foreach (string path in Directory.EnumerateFileSystemEntries(directory)) {
                var attributes = File.GetAttributes(path);
                Require((attributes & FileAttributes.ReparsePoint) == 0);
                string name = Path.GetFileName(path);
                Require(!name.Equals("app.db", StringComparison.OrdinalIgnoreCase) &&
                        !name.Equals(".pictelier-lock", StringComparison.OrdinalIgnoreCase) &&
                        !name.Equals("portable.json", StringComparison.OrdinalIgnoreCase));
                if ((attributes & FileAttributes.Directory) != 0) CheckProgramTree(path);
            }
        }
        private Updater() {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            Guid guid;
            Require(Guid.TryParseExact(dir.Name, "N", out guid) && dir.Parent.Name == "desktop-updates" && dir.Parent.Parent.Name == "config");
            id = dir.Name; work = dir.FullName; pool = dir.Parent.FullName; root = dir.Parent.Parent.Parent.FullName;
            Require(!root.StartsWith(@"\\", StringComparison.Ordinal));
            Local(work); Local(pool); Local(dir.Parent.Parent.FullName); Local(root);
            pending = Path.Combine(pool, "pending.txt"); saved = Path.Combine(work, "previous"); stage = Path.Combine(work, "candidate");
            Require(!Directory.Exists(saved) && !Directory.Exists(stage));
        }
        private void Mark() {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) {
                marked = true;
                var data = Encoding.ASCII.GetBytes(id); stream.Write(data, 0, data.Length); stream.Flush(true);
            }
        }
        private void Unmark() {
            if (!marked) return;
            Require(File.ReadAllText(pending) == id); File.Delete(pending); marked = false;
        }
        private void Report(string state) {
            try {
                string text = String.Join("\t", state, from, to, id, DateTime.UtcNow.ToString("o"));
                string output = Path.Combine(pool, "last.txt"), temp = Path.Combine(work, "result.tmp");
                File.WriteAllText(temp, text, Encoding.ASCII);
                if (File.Exists(output)) File.Replace(temp, output, null); else File.Move(temp, output);
            } catch { /* Reporting must never undo a committed installation. */ }
        }
        private static void Move(string source, string dest, string name) {
            string path = Path.Combine(source, name), target = Path.Combine(dest, name);
            Local(path);
            for (int count = 0; ; count++) {
                try {
                    if (name == "core" || name == "licenses") Directory.Move(path, target);
                    else File.Move(path, target);
                    return;
                } catch (IOException) { if (count >= 10) throw; Thread.Sleep(150); }
                  catch (UnauthorizedAccessException) { if (count >= 10) throw; Thread.Sleep(150); }
            }
        }
        private Process StartDesktop(bool probe) {
            var dir = Path.Combine(root, "core", "desktop");
            string args = (probe ? "--update-boot " + id : "") + (silent ? " --tray" : "");
            var info = new ProcessStartInfo(Path.Combine(dir, "Pictelier.exe"), args.Trim());
            info.WorkingDirectory = dir; info.UseShellExecute = false; info.CreateNoWindow = true;
            foreach (string key in new[]{"DOTNET_STARTUP_HOOKS","DOTNET_ADDITIONAL_DEPS","DOTNET_SHARED_STORE","DOTNET_ROOT","DOTNET_ROOT_X64"}) info.EnvironmentVariables.Remove(key);
            return Process.Start(info);
        }
        private void WarmStart() {
            string name = @"Local\Pictelier-update-" + id;
            bool a,b;
            using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name+"-ready",out a))
            using (var allow = new EventWaitHandle(false, EventResetMode.ManualReset, name+"-allow",out b)) {
                Require(a && b);
                using (Process child = StartDesktop(true)) {
                    bool approved = false;
                    try {
                        var timer = Stopwatch.StartNew();
                        while (!ready.WaitOne(150)) {
                            if (child.HasExited || timer.ElapsedMilliseconds > 75000) throw new IOException();
                        }
                        Require(!child.HasExited);
                        Unmark();
                        if (!allow.Set()) throw new IOException();
                        approved = true;
                    } finally {
                        // Only this freshly launched, unapproved child may be terminated.
                        // It has not started the service or opened the database.
                        if (!approved && !child.HasExited) { child.Kill(); child.WaitForExit(10000); }
                    }
                }
            }
        }
        private int Install() {
            var undo = new Stack<Action>();
            try {
                Directory.CreateDirectory(saved);
                foreach (var item in Owned) {
                    string part = item;
                    Move(root,saved,part); undo.Push(delegate { Move(saved,root,part); });
                    Move(stage,root,part); undo.Push(delegate { Move(root,stage,part); });
                }
                WarmStart();
                Report("installed"); return 0;
            } catch {
                while (undo.Count > 0) {
                    try { undo.Pop()(); } catch { needsRepair = true; }
                }
                if (needsRepair) { Report("repair"); return 5; }
                Unmark(); Report("rollback");
                using (Process old = StartDesktop(false)) { }
                return 4;
            }
        }
        private static void CleanupStage(string folder) {
            // Never recurse into a reparse point. 'previous' and user data are never cleaned here.
            Local(folder);
            foreach (string item in Directory.GetFileSystemEntries(folder)) {
                Local(item);
                if (Directory.Exists(item)) CleanupStage(item); else File.Delete(item);
            }
            Directory.Delete(folder);
        }
        private int Run() {
            string zip = Path.Combine(work,"package.zip");
            try {
                var args = (Console.ReadLine() ?? "").Split('\t');
                Require(args.Length == 5 && (args[4] == "tray" || args[4] == "normal"));
                int pid; Require(Int32.TryParse(args[0],out pid) && pid > 0);
                using (Process parent = Process.GetProcessById(pid)) {
                    Require(String.Equals(parent.MainModule.FileName, Path.Combine(root,"core","desktop","Pictelier.exe"), StringComparison.OrdinalIgnoreCase));
                    from = File.ReadAllText(Path.Combine(root,"core","portable","windows-version.txt")).Trim();
                    Require(from == args[1]); to = args[2]; silent = args[4] == "tray";
                    foreach (string item in Owned) Local(Path.Combine(root,item));
                    CheckProgramTree(Path.Combine(root,"core")); CheckProgramTree(Path.Combine(root,"licenses"));
                    Local(zip); Directory.CreateDirectory(stage);
                    UpdateArchive.Extract(zip,stage,args[3],from,to);
                    File.Delete(zip);
                    Mark(); Console.WriteLine("ready"); Console.Out.Flush();
                    if (Console.ReadLine() != "commit") return 2;
                    if (!parent.WaitForExit(30000)) { Report("blocked"); return 3; }
                    return Install();
                }
            } finally {
                if (!needsRepair) {
                    try { Unmark(); } catch { }
                    try { if (Directory.Exists(stage)) CleanupStage(stage); } catch { }
                    try { if (File.Exists(zip)) File.Delete(zip); } catch { }
                }
            }
        }
        public static int Main(string[] args) {
            if (args.Length != 1 || args[0] != "--handoff" || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 1;
            try { return new Updater().Run(); }
            catch { try { Console.WriteLine("failed"); } catch { } return 1; }
        }
    }
}
