// Synthetic console-only desktop for testing the production updater. Never starts WinUI or a server.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
[assembly: AssemblyVersion("0.3.66.28")]
[assembly: AssemblyFileVersion("0.3.66.28")]

namespace Pictelier.Update {
    internal static class UpdateFixture {
        private const string Old="v0.3.66.28-win.2", Next="v0.3.66.28-win.3";
        private static readonly string Self=Assembly.GetExecutingAssembly().Location;
        private static readonly string[] Parts={"core/portable/Updater.exe","core/portable/Device.exe","core/portable/manager.mjs","core/portable/config.mjs","core/portable/recovery.mjs",
            "core/desktop/Pictelier.exe","core/desktop/Pictelier.dll","core/desktop/App.xbf","core/desktop/Pictelier.pri","core/desktop/App.ico","core/desktop/Icon.png",
            "core/desktop/coreclr.dll","core/desktop/Microsoft.ui.xaml.dll","core/node.exe","core/ffmpeg.exe","core/dist/index.html","core/server/dist/index.js",
            "licenses/Node/LICENSE.txt","licenses/ffmpeg/LICENSE.txt","Pictelier.exe","Settings.exe","LICENSE","NOTICE","使用说明.txt","core/portable/windows-version.txt"};
        private static void Check(bool valid,string test){if(!valid)throw new InvalidDataException(test);}
        private static string Hash(string path){
            using(var file=File.OpenRead(path))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
        }
        private static void Write(string path,string text){Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,text);}
        private static Process Start(string exe,string args){
            var info=new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe),
                RedirectStandardInput=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8};
            return Process.Start(info);
        }
        private static int Desktop(string[] args){
            string root=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".."));
            string[] marker=File.ReadAllLines(Path.Combine(root,".test-only"));
            string id=marker[0],mode=marker[1];Guid g;Check(Guid.TryParseExact(id,"N",out g),"fixture id");
            string path=Path.Combine(root,"config","desktop-updates",id);
            if(args.Length>0&&args[0]=="--fixture"){
                using(Process p=Start(Path.Combine(path,"Updater.exe"),"--handoff")){
                    p.StandardInput.WriteLine(Process.GetCurrentProcess().Id+"\t"+Old+"\t"+Next+"\t"+Hash(Path.Combine(path,"package.zip"))+(mode=="manual"?"\tnormal":"\ttray"));
                    string line=p.StandardOutput.ReadLine();
                    if(mode=="legacy"){
                        Check(line=="failed"&&p.WaitForExit(8000)&&p.ExitCode==1,"legacy database refusal");
                        Console.WriteLine("refused");return 0;
                    }
                    Check(line=="ready","production updater prep: "+line);
                    Console.WriteLine(p.Id);Console.Out.Flush();
                    Check(Console.ReadLine()=="continue","controller");
                    p.StandardInput.WriteLine(mode=="abort"?"abort":"commit");p.StandardInput.Flush();
                }
                return 0;
            }
            if(args.Length>=2&&args[0]=="--update-boot"&&args[1]==id){
                Check(mode=="manual"?args.Length==2:args.Length==3&&args[2]=="--tray","restart mode");
                if(mode=="bad")return 6;
                Check(mode=="ok"||mode=="manual","unexpected new version");
                string name=@"Local\Pictelier-update-"+id;
                using(var ready=EventWaitHandle.OpenExisting(name+"-ready"))using(var allow=EventWaitHandle.OpenExisting(name+"-allow")){
                    ready.Set();Check(allow.WaitOne(10000),"gate refused");
                }
            }else Check((mode=="bad"||mode=="lock")&&args.Length==1&&args[0]=="--tray","unexpected restart");
            using(var signal=EventWaitHandle.OpenExisting(@"Local\Pictelier-test-"+id))signal.Set();
            return 0;
        }
        private static void Scenario(string folder,string mode,string helper){
            string id=Guid.NewGuid().ToString("N"),root=Path.Combine(folder,mode),pool=Path.Combine(root,"config","desktop-updates"),work=Path.Combine(pool,id);
            Directory.CreateDirectory(work);File.Copy(helper,Path.Combine(work,"Updater.exe"));
            Write(Path.Combine(root,".test-only"),id+"\n"+mode);
            bool installed=mode=="ok"||mode=="manual";
            string legacy=Path.Combine(root,"licenses","old-data","app.db");
            if(mode=="legacy")Write(legacy,id);
            var privateNames=new[]{@"config\portable.json",@"config\session.dat",@"data\app.db",@"data\Pictelier.recovery",@"data\media\图.png",@"logs\service.log",@"my-data\keep.txt","用户自留.txt"};
            foreach(string name in privateNames)Write(Path.Combine(root,name),id);
            using(var zip=ZipFile.Open(Path.Combine(work,"package.zip"),ZipArchiveMode.Create,Encoding.UTF8)){
                foreach(string name in Parts){
                    string filename=Path.Combine(root,name);Directory.CreateDirectory(Path.GetDirectoryName(filename));
                    if(name.EndsWith("Pictelier.exe")||name=="Settings.exe"){
                        File.Copy(Self,filename);zip.CreateEntryFromFile(Self,"Pictelier/"+name);continue;
                    }
                    bool version=name.EndsWith("windows-version.txt");
                    Write(filename,version?Old:"old");
                    using(var writer=new StreamWriter(zip.CreateEntry("Pictelier/"+name).Open()))writer.Write(version?Next:"new");
                }
            }
            using(var signal=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\Pictelier-test-"+id))
            using(var hold=mode=="lock"?File.Open(Path.Combine(root,"LICENSE"),FileMode.Open,FileAccess.Read,FileShare.Read):null)
            using(var parent=Start(Path.Combine(root,"core","desktop","Pictelier.exe"),"--fixture")){
                var read=parent.StandardOutput.ReadLineAsync();Check(read.Wait(20000)&&read.Result!=null,"no handoff from helper: "+mode);
                if(mode=="legacy"){
                    Check(read.Result=="refused"&&parent.WaitForExit(8000)&&parent.ExitCode==0&&File.ReadAllText(legacy)==id,"legacy database changed");
                }else using(var p=Process.GetProcessById(Int32.Parse(read.Result))){
                    Check(p.Handle!=IntPtr.Zero,"helper handle");
                    Check(File.ReadAllText(Path.Combine(pool,"pending.txt"))==id,"guard missing");
                    Check(File.ReadAllText(Path.Combine(root,"NOTICE"))=="old","modified before shutdown");
                    parent.StandardInput.WriteLine("continue");
                    Check(parent.WaitForExit(10000)&&parent.ExitCode==0,"old process shutdown");
                    Check(p.WaitForExit(25000),"updater timeout");
                    Check(p.ExitCode==(installed?0:mode=="abort"?2:4),"helper result: "+p.ExitCode);
                    if(mode!="abort")Check(signal.WaitOne(10000),"restart gate failure");
                }
            }
            Check(!File.Exists(Path.Combine(pool,"pending.txt")),"guard not removed");
            Check(!File.Exists(Path.Combine(work,"package.zip"))&&!Directory.Exists(Path.Combine(work,"candidate")),"unclean stage");
            foreach(string name in privateNames)Check(File.ReadAllText(Path.Combine(root,name))==id,"user file changed: "+name);
            foreach(string name in Parts){
                string path=Path.Combine(root,name);Check(File.Exists(path),"missing "+name);
                if(name.EndsWith("Pictelier.exe")||name=="Settings.exe")continue;
                bool version=name.EndsWith("windows-version.txt");
                string older=version?Old:"old",newer=version?Next:"new";
                Check(File.ReadAllText(path)==(installed?newer:older),"wrong file: "+name);
                if(installed)Check(File.ReadAllText(Path.Combine(work,"previous",name))==older,"old program backup");
            }
            if(mode!="abort"&&mode!="legacy")Check(File.ReadAllText(Path.Combine(pool,"last.txt")).StartsWith(installed?"installed\t":"rollback\t"),"receipt");
            Console.WriteLine("PASS production update helper: "+mode+", retained configuration, data, logs, custom files");
        }
        public static int Main(string[] args){
            try{
                if(Path.GetFileName(Self)=="Pictelier.exe")return Desktop(args);
                Check(args.Length==2||args.Length==3,"test args");
                string scratch=Path.GetFullPath(args[0]),program=Path.GetFullPath(args[1]);
                Check(File.Exists(Path.Combine(scratch,".test-only"))&&!Directory.Exists(Path.Combine(program,"data"))&&!Directory.Exists(Path.Combine(program,"config")),"only QA and clean distribution");
                ArchiveTests.Run(scratch,program);
                foreach(string mode in new[]{"ok","manual","abort","bad","lock","legacy"})Scenario(scratch,mode,Path.Combine(program,"core","portable","Updater.exe"));
                if(args.Length==3){
                    string folder=Directory.CreateDirectory(Path.Combine(scratch,"extracted")).FullName;
                    UpdateArchive.Extract(args[2],folder,Hash(args[2]),"v0.3.66.27-win.1",File.ReadAllText(Path.Combine(program,"core","portable","windows-version.txt")).Trim());
                    Check(Hash(Path.Combine(program,"core","desktop","Pictelier.dll"))==Hash(Path.Combine(folder,"core","desktop","Pictelier.dll")),"release content");
                    Console.WriteLine("PASS actual release ZIP accepted and extracted by updater without execution");
                }
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
