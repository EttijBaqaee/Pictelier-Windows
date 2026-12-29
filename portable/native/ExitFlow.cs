namespace Pictelier;

internal sealed partial class Studio
{
    private readonly ContentControl desktopSurface=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,
        VerticalContentAlignment=VerticalAlignment.Stretch};
    private CancellationTokenSource? pendingExit;
    private Button? cancelExit;

    // Every interactive exit runs inside one Run action. Never count a page's
    // background status polling as unfinished work.
    private string LocalActivity(){
        if(overlay.Visibility==Visibility.Visible)
            return U("请先完成当前预览或编辑并关闭编辑器。","Finish the current preview or edit and close the editor first.");
        if(transition||loggingOut)return U("正在切换服务或账户。","The service or account is changing.");
        if(updateWork!=null)return U("正在检查、下载或验证更新。","An update check, download or verification is underway.");
        if(runningActions>1||composer?.HasActiveWork==true||dialogOpen)
            return U("桌面端仍有操作未完成。","A desktop operation is still in progress.");
        return "";
    }

    private static string DescribeActivity(JsonObject activity){
        var details=new List<string>();
        int running=activity.Num("running"),queued=activity.Num("queued"),uploading=activity.Num("uploading");
        if(running+queued>0)details.Add(U($"运行中 {running} 项，排队中 {queued} 项",$"Running: {running}, queued: {queued}"));
        if(uploading>0)details.Add(U($"正在上传 {uploading} 项",$"Uploading: {uploading}"));
        if(activity.Flag("exporting"))details.Add(U("正在导出或下载文件","Exporting or downloading files"));
        if(activity.Flag("maintenance"))details.Add(U("正在备份、同步或维护数据","Backup, sync or maintenance in progress"));
        if(activity.Flag("writing")&&uploading==0)details.Add(U("正在写入数据","Saving data"));
        return details.Count==0?U("服务仍有任务未完成。","The service has unfinished tasks."):string.Join(" · ",details);
    }

    private ContentDialog ExitQuestion(string activity)=>new(){
        Title=U("还有任务未完成，是否退出绘坊？","Tasks are still active. Exit Pictelier?"),
        Content=Ui.Text(activity+"\n\n"+U("可以等所有任务结束后自动退出，期间可取消退出。网页若继续接收新任务，等待时间会延长。",
            "You can exit automatically once all tasks finish, or cancel while waiting. New web requests may extend the wait.")),
        PrimaryButtonText=U("任务完成后退出","Exit when finished"),CloseButtonText=U("取消","Cancel"),DefaultButton=ContentDialogButton.Close};

    public Task ExitAsync(){
        if(done||exitRequested||pendingExit!=null||dialogOpen){
            if(!done&&(pendingExit!=null||dialogOpen))Restore();
            return Task.CompletedTask;
        }
        return ExitWhenIdleAsync(async question=>{
            Restore(); // A tray exit must not leave a modal dialog in a hidden window.
            return await ShowDialogAsync(question)==ContentDialogResult.Primary;
        });
    }

    private async Task ExitWhenIdleAsync(Func<ContentDialog,Task<bool>> confirm){
        if(done||exitRequested||pendingExit!=null||dialogOpen)return;
        if(fatal){Finish();return;}
        using var request=pendingExit=new CancellationTokenSource();
        InfoBar? waiting=null;
        bool stopping=false,frozen=false;
        try{
            while(!done&&!request.IsCancellationRequested){
                string activity=LocalActivity();
                if(activity.Length==0){
                    if(!frozen){
                        // Prevent new local edits between flushing the draft and stopping.
                        exitRequested=frozen=true;
                        desktopSurface.IsEnabled=desktopSurface.IsHitTestVisible=false;
                        if(composer!=null)await composer.FlushDraftAsync();
                        if(done||request.IsCancellationRequested)return;
                        activity=LocalActivity();
                    }
                    if(activity.Length==0){
                        // No overlapping retries. A stop already being committed cannot be cancelled.
                        if(cancelExit!=null)cancelExit.IsEnabled=false;
                        var state=await service.RequestAsync("exitIfIdle");
                        if(state.Flag("stopping")){stopping=true;return;} // 'bye' closes the window.
                        if(!state.Flag("busy"))throw new InvalidDataException(U("服务未确认退出。","Shutdown was not confirmed."));
                        activity=DescribeActivity(state);
                    }
                }
                if(done||request.IsCancellationRequested)return;
                if(waiting==null){
                    if(!await confirm(ExitQuestion(activity))||done||request.IsCancellationRequested)return;
                    cancelExit=Ui.Button(U("取消退出","Cancel exit"),()=>request.Cancel());
                    waiting=new InfoBar{Title=U("等待任务完成后退出","Exiting when tasks finish"),IsClosable=false,
                        ActionButton=cancelExit,Severity=InfoBarSeverity.Warning,HorizontalAlignment=HorizontalAlignment.Center,
                        VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(16,12,16,0),MaxWidth=780};
                    shell.Children.Add(waiting);waiting.IsOpen=true;
                }
                waiting.Message=activity;
                cancelExit!.IsEnabled=true;
                await Task.Delay(TimeSpan.FromSeconds(2),request.Token);
            }
        }catch(OperationCanceledException)when(request.IsCancellationRequested){ }
        catch{if(!done&&!fatal)Restore();throw;}
        finally{
            pendingExit=null;cancelExit=null;
            if(!done){
                if(waiting!=null)shell.Children.Remove(waiting);
                if(!stopping){exitRequested=false;desktopSurface.IsEnabled=desktopSurface.IsHitTestVisible=true;}
            }
        }
    }
}
