using System.Security.Cryptography;

namespace Pictelier;

internal static class RecoveryCodes
{
    public static string Create(){
        var code=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return string.Join("-",Enumerable.Range(0,8).Select(i=>code.Substring(8*i,8)));
    }
}

internal sealed partial class Studio
{
    private async Task<string> ExportRecoveryAsync(object payload){
        if(!IsAdmin||!connected||page!="recovery")throw new InvalidOperationException();
        var result=await service.RequestAsync("exportRecovery",payload);
        if(!IsAdmin||!connected||page!="recovery")throw new OperationCanceledException();
        return result.Str("backup");
    }
    public async Task ApplyRecoveryAsync(string op,object payload){
        if(op is not ("resetAdmin" or "unlock" or "secure")||exitRequested||done||loggingOut||transition)throw new InvalidOperationException();
        if(op=="secure"&&(!IsAdmin||!connected||page!="recovery"))throw new InvalidOperationException();
        if(op!="secure"){
            updateWork?.Cancel();
            if(composer!=null)await composer.FlushDraftAsync();
        }
        var result=await service.RequestAsync(op,payload);
        if(!result.Flag("ok"))throw new InvalidDataException();
        if(op=="secure"){
            if(page=="recovery"&&IsAdmin){Navigate("recovery");Notify(U("凭据保护已保存。请单独保管恢复码。","Protection saved. Keep your recovery code separately."));}
            return;
        }
        Api.ClearSession();Auth=new();Prefs=new();LocalDir=Service.ConfigDir;
        await AppliedAsync(config,result.Str("appUrl"));
        Notify(op=="unlock"?U("应用密钥已重新绑定，请登录。","Key rebound. Please sign in."):U("密码已重置，旧恢复码已失效。请使用新密码登录。","Password reset. The old recovery code is retired. Sign in with your new password."));
    }
}
