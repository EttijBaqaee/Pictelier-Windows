// Folder entry point only. No browser, window or service lives in this process.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
[assembly: AssemblyTitle("Pictelier 绘坊")]
[assembly: AssemblyProduct("Pictelier")]
[assembly: AssemblyVersion("0.3.66.31")]
[assembly: AssemblyFileVersion("0.3.66.31")]
internal static class Entry {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int MessageBox(IntPtr owner,string message,string title,uint style);
    [STAThread] static int Main(string[] args) {
        string root=AppDomain.CurrentDomain.BaseDirectory;
        bool setup=Path.GetFileNameWithoutExtension(Assembly.GetExecutingAssembly().Location).Equals("Settings",StringComparison.OrdinalIgnoreCase) || Array.IndexOf(args,"--settings")>=0;
        string dir=Path.Combine(root,"core","desktop");
        if (File.Exists(Path.Combine(root,"config","desktop-updates","pending.txt"))) {
            MessageBox(IntPtr.Zero,"绘坊正在更新，请稍后再打开。如果之前断电或更新中断，请按使用说明恢复程序文件。","Pictelier 绘坊",48);
            return 2;
        }
        try {
            var info=new ProcessStartInfo(Path.Combine(dir,"Pictelier.exe"),setup?"--settings":Array.IndexOf(args,"--tray")>=0?"--tray":"");
            info.WorkingDirectory=dir;info.UseShellExecute=false;
            foreach(var key in new[]{"DOTNET_STARTUP_HOOKS","DOTNET_ADDITIONAL_DEPS","DOTNET_SHARED_STORE","DOTNET_ROOT","DOTNET_ROOT_X64"})info.EnvironmentVariables.Remove(key);
            using(var desktop=Process.Start(info)) {
                if(!desktop.WaitForExit(1800)||desktop.ExitCode==0)return 0;
            }
        } catch(Exception) { }
        MessageBox(IntPtr.Zero,"无法启动 WinUI 3。请完整解压至本机可写目录，检查 Windows 10 1809 或更高版本 x64 和程序完整性。","Pictelier 绘坊",16);
        return 1;
    }
}
