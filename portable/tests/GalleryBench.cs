using System.Diagnostics;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Pictelier;

internal sealed partial class Studio
{
    private async Task GalleryBenchAsync()
    {
        async Task Fixture(string command)
        {
            var info = new ProcessStartInfo(Path.Combine(Service.Core,"node.exe")) {
                WorkingDirectory=Service.Home, CreateNoWindow=true, UseShellExecute=false,
                ArgumentList={Path.Combine(Service.Home,"gallery-samples.cjs"),command}
            };
            using var node=Process.Start(info)!;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(24));
            try { await node.WaitForExitAsync(timeout.Token); }
            catch { if(!node.HasExited) node.Kill(true); throw; }
            App.Check(node.ExitCode==0,"isolated gallery fixture "+command);
        }
        App.Log("Start synthetic 4K / 8K paging");
        await Fixture("seed");
        try { await gallery!.MeasurePagesAsync(body, async (task,width,ct)=>{
            var timer = Stopwatch.StartNew(); Viewer.Open(this,task);
            try { await ((Viewer)overlay.Child).WaitForOriginalAsync(width,timer,ct); }
            finally { CloseEditor(); }
        }); }
        finally { await Fixture("finish"); }
        gallery!.Refresh();
    }
}

internal sealed partial class Viewer
{
    public async Task WaitForOriginalAsync(int width,Stopwatch timer,CancellationToken ct)
    {
        long first = -1;
        while(primary.Source is not BitmapImage { PixelWidth: >0, DecodePixelWidth: 0 }) {
            if(first<0&&primary.Source is BitmapImage { PixelWidth: >0 })first=timer.ElapsedMilliseconds;
            if(retry.Visibility==Visibility.Visible&&info.Visibility==Visibility.Visible&&note.Text.Length>0)throw new IOException(note.Text);
            await Task.Delay(10,ct);
        }
        var decoded=(BitmapImage)primary.Source;
        App.Check(decoded.PixelWidth==width&&decoded.PixelHeight==width*9/16,$"full bitmap {decoded.PixelWidth}x{decoded.PixelHeight}");
        App.Log($"Viewer {width}: first image {(first<0?timer.ElapsedMilliseconds:first)} ms, original {decoded.PixelWidth}x{decoded.PixelHeight} at {timer.ElapsedMilliseconds} ms");
    }
}

internal sealed partial class Gallery
{
    public async Task MeasurePagesAsync(Border host,Func<JsonObject,int,CancellationToken,Task> open)
    {
        var priorWidth=host.Width; var priorHeight=host.Height; int index=sizes.SelectedIndex;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(52));var ct=timeout.Token;
        async Task WaitPage(){
            while(fetch!=null)await Task.Delay(5,ct);
            poll.Stop();host.UpdateLayout();
            App.Check(!hasError&&lastRoute==Route()&&pageItems.Length==PageSize&&tiles.Count>0&&tiles.Count<PageSize,"page contents: "+state.Text);
        }
        try {
            privacy.Reset(false);host.Width=1304;host.Height=732;host.UpdateLayout();
            foreach(int pageSize in new[]{50,72}){
                changing=true;sizes.SelectedIndex=pageSize==50?1:2;changing=false;
                Refresh();await WaitPage();
                foreach(int width in new[]{3840,7680}){
                    int target=width==3840?2:pageSize==50?5:4;
                    if(page!=target-1){Go(target-1);await WaitPage();}
                    var sw=Stopwatch.StartNew();
                    await app.Api.GetAsync($"/api/tasks?page={target}&pageSize={pageSize}",ct);
                    long api=sw.ElapsedMilliseconds;sw.Restart();Go(page+1);await WaitPage();long layout=sw.ElapsedMilliseconds;
                    var first=ViewerMedia.Assets(tiles[0].Data).First(a=>a.Output);
                    App.Check(first.Width==width&&first.Preview.Contains("/thumbs/")&&first.Route.EndsWith(".png"),"use thumbnail, not original: "+first.Size);
                    int visible=Math.Max(1,(int)Math.Ceiling((scroll.ViewportHeight-wall.ActualOffset.Y)/(CardHeight+wall.RowSpacing)))*columns;
                    App.Log($"page {pageSize} {width}: API {api} ms, layout {layout} ms, {visible} covers, {tiles.Count} cards, original {first.Bytes} bytes");
                    App.Check(tiles.Count>=visible&&tiles.Count<=visible+columns&&tiles[0].Id==pageItems[0].Str("id"),"only viewport and one adjacent row");
                    using var scope=CancellationTokenSource.CreateLinkedTokenSource(ct);scope.CancelAfter(10000);
                    while(!tiles.Take(visible).Any(t=>t.Thumbnail.Source!=null))await Task.Delay(5,scope.Token);
                    long firstThumb=sw.ElapsedMilliseconds;
                    while(tiles.Take(visible).Any(t=>t.Thumbnail.Source==null))await Task.Delay(5,scope.Token);
                    long full=sw.ElapsedMilliseconds;
                    App.Check(tiles.Take(visible).All(t=>t.Thumbnail.Source is BitmapImage {DecodePixelWidth:330}),"bounded thumbnail decode");
                    sw.Restart();await open(tiles[0].Data,width,scope.Token);
                    App.Log($"PASS page {pageSize} {width}x{width*9/16}: API sample {api} ms, layout {layout} ms, first {firstThumb} ms, viewport {full} ms, original {sw.ElapsedMilliseconds} ms");
                }
                var firstId=pageItems[0].Str("id");var lastId=pageItems[^1].Str("id");
                SelectAll();host.UpdateLayout();
                App.Check(Selected.Length==pageSize&&Selected[^1].Str("id")==lastId,"select whole virtual page");
                scroll.ChangeView(null,scroll.ScrollableHeight,null,true);
                while(tiles[^1].Id!=lastId)await Task.Delay(10,ct);
                host.UpdateLayout();
                App.Check(tiles.Count<pageSize&&tiles.All(t=>t.Box.Visibility==Visibility.Visible)&&Grid.GetRow(tiles[^1].Shell)==(pageSize-1)/columns,"selected last row");
                ToggleSelection(lastId);App.Check(Selected.Length==pageSize-1,"offscreen selection preserved");
                scroll.ChangeView(null,0,null,true);
                while(tiles[0].Id!=firstId)await Task.Delay(10,ct);
                host.UpdateLayout();
                App.Check(tiles[0].Box.Visibility==Visibility.Visible&&Selected.Length==pageSize-1,"return to first row");
                ClearSelection(); Go(1);Go(3);Go(2);await WaitPage();
                App.Check(page==2&&selected.Count==0&&tiles[0].Id==pageItems[0].Str("id")&&wall.Children.Count==tiles.Count,"rapid navigation to last requested page");
                ToggleCover(tiles[0].Id);
                while(tiles[0].Thumbnail.Source==null)await Task.Delay(10,ct);
                App.Check(tiles[0].Thumbnail.Source is BitmapImage {DecodePixelWidth:10},"no stale unblurred bitmap");
                ToggleCover(tiles[0].Id);
                App.Log($"PASS page {pageSize} virtual selection, bottom and back, rapid paging, privacy during decode");
                var laps=new List<long>();
                foreach(int destination in new[]{3,4,3,2,1,2}){
                    var shell=tiles[0].Shell;var prior=tiles[0].Id;
                    var sw=Stopwatch.StartNew();Go(destination);await WaitPage();
                    while(tiles.Take(9).Any(t=>t.Thumbnail.Source==null))await Task.Delay(5,ct);
                    laps.Add(sw.ElapsedMilliseconds);
                    App.Check(tiles[0].Shell==shell&&tiles[0].Id!=prior&&page==destination,"reuse standard cards across pages");
                    for(int i=0;i<tiles.Count;i++){
                        var tile=tiles[i];var data=pageItems[i];
                        App.Check(tile.Id==data.Str("id")&&tile.Title.Text==data.Str("prompt")&&tile.Url==ViewerMedia.Assets(data).First().Preview&&
                            Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(tile.Badge).EndsWith(tile.Id),"current prompt, preview and task number");
                    }
                }
                SelectAll();host.UpdateLayout();
                var peer=new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(tiles[0].Box);
                ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
                while(selected.Count==pageSize)await Task.Delay(5,ct);
                App.Check(Selected.Length==pageSize-1&&!selected.Contains(pageItems[0].Str("id")),"button targets current page after reuse");
                ClearSelection();
                App.Log($"PASS page {pageSize} six consecutive viewports ms: {string.Join(", ",laps)}; current command target");
            }
        } finally {changing=true;sizes.SelectedIndex=index;changing=false;host.Width=priorWidth;host.Height=priorHeight;}
    }
}
