using System.Security.Cryptography;
using System.Text;

namespace Pictelier;

public partial class App : Application
{
    private Studio? window;
    private Mutex? instance;
    private EventWaitHandle? restore, settings;
    private DispatcherTimer? poll;
    public App() {InitializeComponent();}
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var argv=Environment.GetCommandLineArgs();
        int updateArg=Array.IndexOf(argv,"--update-boot");
        string pending=Path.Combine(Service.ConfigDir,"desktop-updates","pending.txt");
        if(updateArg<0&&File.Exists(pending)){Exit();return;}
        bool configure=argv.Contains("--settings"),tray=argv.Contains("--tray")&&!configure;
        string id="Local\\Pictelier-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Service.Home.ToUpperInvariant())));
        instance=new Mutex(true,id,out bool fresh);
        restore=new EventWaitHandle(false,EventResetMode.AutoReset,id+"-show");
        settings=new EventWaitHandle(false,EventResetMode.AutoReset,id+"-settings");
        if(!fresh){if(updateArg<0)(configure?settings:restore).Set();Exit();return;}
        window=new Studio();
        if(updateArg>=0){
            try{
                var token=argv[updateArg+1];
                if(!Guid.TryParseExact(token,"N",out _)||File.ReadAllText(pending)!=token)throw new InvalidDataException();
                if(File.ReadAllText(Path.Combine(Service.Core,"portable","windows-version.txt")).Trim()!=WindowsBuild.Tag)throw new InvalidDataException();
                string name=@"Local\Pictelier-update-"+token;
                using var ready=EventWaitHandle.OpenExisting(name+"-ready");
                using var allow=EventWaitHandle.OpenExisting(name+"-allow");
                if(!ready.Set()||!allow.WaitOne(15000))throw new IOException();
            }catch{Exit();return;}
        }
        poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(300)};
        poll.Tick+=(_,_)=>{if(restore.WaitOne(0))window.Restore();if(settings.WaitOne(0)){window.Restore();window.Navigate("portable");}};
        window.Closed+=(_,_)=>{poll.Stop();restore.Dispose();settings.Dispose();instance.ReleaseMutex();instance.Dispose();};
        poll.Start();window.Start(configure,tray);
    }
}
