using System.Runtime.InteropServices;

namespace Pictelier;

// Own the tray icon from the actual WinUI window. No Forms event loop.
internal sealed class Tray : IDisposable
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct IconData {
        public uint Size;public nint Hwnd; public uint Id,Flags,Message; public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Tip;
        public uint State,StateMask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)]public string Title;
        public uint InfoFlags; public Guid Guid; public nint Balloon;
    }
    [StructLayout(LayoutKind.Sequential)]struct Point{public int X,Y;}
    delegate nint WindowProc(nint h,uint message,nuint w,nint l,nuint id,nuint data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint h,WindowProc proc,nuint id,nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint h,WindowProc proc,nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint h,uint msg,nuint w,nint l);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern bool Shell_NotifyIconW(uint op,ref IconData icon);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint LoadImageW(nint module,string path,uint type,int cx,int cy,uint flags);
    [DllImport("user32.dll")]static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")]static extern nint CreatePopupMenu();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool AppendMenuW(nint menu,uint flags,nuint id,string? text);
    [DllImport("user32.dll")]static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")]static extern int TrackPopupMenu(nint menu,uint flags,int x,int y,int reserved,nint owner,nint rect);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")]static extern bool ShowWindow(nint h,int cmd);
    [DllImport("user32.dll")]static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")]static extern bool PostMessageW(nint h,uint msg,nuint w,nint l);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterWindowMessageW(string name);
    private readonly uint restart=RegisterWindowMessageW("TaskbarCreated");
    private readonly WindowProc callback;
    private readonly Studio host;
    private IconData icon;
    private const uint Notify=0x8000+417;
    private bool disposed;
    public bool Active{get;private set;}
    public Tray(Studio app) {
        host=app;callback=Filter;
        icon=new(){Size=(uint)Marshal.SizeOf<IconData>(),Hwnd=app.Hwnd,Id=1,Flags=7,Message=Notify,
            Icon=LoadImageW(0,Path.Combine(AppContext.BaseDirectory,"App.ico"),1,24,24,0x10),Tip="绘坊 · Pictelier",Info="",Title=""};
        if(icon.Icon!=0&&SetWindowSubclass(icon.Hwnd,callback,1,0))Active=Shell_NotifyIconW(0,ref icon);
    }
    public void Update(string title) {
        icon.Tip=title.Length<=120?title:title[..119]+"…";
        if(Active&&!Shell_NotifyIconW(1,ref icon))Active=Shell_NotifyIconW(0,ref icon);
    }
    public void Show(){host.AppWindow.Show();if(IsIconic(icon.Hwnd))ShowWindow(icon.Hwnd,9);host.Activate();SetForegroundWindow(icon.Hwnd);}
    public void Hide(){if(Active)host.AppWindow.Hide();}
    private nint Filter(nint h,uint msg,nuint w,nint l,nuint id,nuint data) {
        try {
            if(!disposed&&msg==restart){Active=Shell_NotifyIconW(0,ref icon);if(!Active)host.DispatcherQueue.TryEnqueue(Show);}
            if(!disposed&&Active&&msg==0x112&&(w&0xfff0)==0xf020){host.DispatcherQueue.TryEnqueue(Hide);return 0;}
            if(!disposed&&Active&&msg==5&&w==1)host.DispatcherQueue.TryEnqueue(Hide);
            if(!disposed&&msg==Notify){
                if(l==0x203)host.DispatcherQueue.TryEnqueue(Show);
                if(l==0x205)host.DispatcherQueue.TryEnqueue(Menu);
                return 0;
            }
        }catch{ /* Never unwind managed exceptions into USER32. */ }
        return DefSubclassProc(h,msg,w,l);
    }
    private void Menu() {
        var menu=CreatePopupMenu();if(menu==0)return;
        try {
            AppendMenuW(menu,0,1,Localize.T("显示绘坊"));AppendMenuW(menu,0,2,Localize.T("便携设置")+"…");
            if(host.WebEnabled)AppendMenuW(menu,0,3,Localize.T("复制服务地址"));
            if(host.IsAdmin)AppendMenuW(menu,0,4,Localize.T("打开数据目录"));
            AppendMenuW(menu,0x800,0,null);AppendMenuW(menu,0,5,Localize.T("退出绘坊"));
            GetCursorPos(out var p);SetForegroundWindow(icon.Hwnd);
            var selected=TrackPopupMenu(menu,0x102,p.X,p.Y,0,icon.Hwnd,0);PostMessageW(icon.Hwnd,0,0,0);
            switch(selected) {
                case 1:Show();break;
                case 2:Show();host.Navigate("portable");break;
                case 3:host.CopyAddress();break;
                case 4:host.Send("data");break;
                case 5:_=host.Run(host.ExitAsync);break;
            }
        } finally { DestroyMenu(menu); }
    }
    public void Dispose(){if(disposed)return;disposed=true;RemoveWindowSubclass(icon.Hwnd,callback,1);Shell_NotifyIconW(2,ref icon);if(icon.Icon!=0)DestroyIcon(icon.Icon);Active=false;}
}
