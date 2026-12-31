global using Microsoft.UI.Xaml;
global using Microsoft.UI.Xaml.Controls;
global using System.Text.Json.Nodes;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pictelier;

internal static class JsonFields
{
    public static string Str(this JsonNode? obj, string key, string fallback="") => obj is JsonObject o && o[key] is JsonValue v ? v.ToString() : fallback;
    public static bool Flag(this JsonNode? obj, string key, bool fallback=false) => obj is JsonObject o && o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
    public static int Num(this JsonNode? obj, string key, int fallback=0) => int.TryParse(obj.Str(key),out int n) ? n : fallback;
    public static JsonArray Arr(this JsonNode? obj,string key) => (obj as JsonObject)?[key] as JsonArray ?? new();
    public static JsonObject Obj(this JsonNode? obj,string key) => (obj as JsonObject)?[key] as JsonObject ?? new();
}

internal sealed class ApiError(int status,string message) : Exception(message)
{
    public int Status { get; } = status;
}

internal sealed class ApiClient : IDisposable
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = null };
    private readonly CookieContainer cookies = new();
    private HttpClient client;
    private string transport="";
    private string? origin;
    private string apiPrefix="", mediaPrefix="";
    public ApiClient() { client=Client(cookies); }
    private static HttpClient Client(CookieContainer? jar,string pipe="",string token="")
    {
        var handler = new SocketsHttpHandler { UseProxy=false, AllowAutoRedirect=false, UseCookies=jar!=null,
            ConnectTimeout=TimeSpan.FromSeconds(8), PooledConnectionLifetime=TimeSpan.FromMinutes(2),
            AutomaticDecompression=DecompressionMethods.All };
        if (jar!=null) handler.CookieContainer=jar;
        if(pipe.Length>0) handler.ConnectCallback=async (context,ct)=>{
            var stream=new System.IO.Pipes.NamedPipeClientStream(".",pipe,System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous,System.Security.Principal.TokenImpersonationLevel.Anonymous);
            try{await stream.ConnectAsync(8000,ct).ConfigureAwait(false);return stream;}
            catch{stream.Dispose();throw;}
        };
        var http=new HttpClient(handler) { Timeout=Timeout.InfiniteTimeSpan };
        if(pipe.Length>0)http.DefaultRequestHeaders.Add("X-Pictelier-Desktop",token);
        return http;
    }
    private static Uri Local(string value)
    {
        if (!Uri.TryCreate(value,UriKind.Absolute,out var uri) || uri.Scheme!="http" || uri.Host!="127.0.0.1" || uri.UserInfo!="" || uri.Port<1)
            throw new InvalidOperationException("本机服务地址无效。");
        return uri;
    }
    public void Configure(JsonObject cfg,string url,string pipe,string token)
    {
        var uri=Local(url);
        if(uri.Port!=cfg.Num("APP_PORT")) throw new InvalidOperationException("端口与运行配置不匹配。");
        if(cfg.Flag("WEB_ENABLED")) {pipe="";token="";}
        else if(pipe.Length!=42||!pipe.StartsWith("pictelier-")||!pipe[10..].All(char.IsAsciiHexDigit)||token.Length!=64||!token.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("桌面专用通道未建立。");
        if(transport!=pipe){client.Dispose();client=Client(cookies,pipe,token);transport=pipe;}
        origin=uri.GetLeftPart(UriPartial.Authority);
        static string Prefix(string text)=>text.Trim('/') is {Length:>0} p?"/"+p:"";
        apiPrefix=Prefix(cfg.Str("API_BASE_PATH")); mediaPrefix=Prefix(cfg.Str("MEDIA_BASE_PATH"));
    }
    private Uri Resolve(string route)
    {
        if(origin==null)throw new InvalidOperationException("本地服务尚未就绪。");
        if(route.StartsWith("/api/auth/code/",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("仅允许管理员登录。使用码只能在网页端使用。");
        if(route.StartsWith(mediaPrefix+"/media/",StringComparison.Ordinal)) { }
        else if(route.StartsWith("/api/",StringComparison.Ordinal))route=apiPrefix+route;
        else if(route.StartsWith("/media/",StringComparison.Ordinal))route=mediaPrefix+route;
        else throw new InvalidOperationException("仅允许绘坊本机接口与媒体地址。");
        var uri=Local(origin+route);
        if(uri.GetLeftPart(UriPartial.Authority)!=origin)throw new InvalidOperationException("地址与当前服务不匹配。");
        return uri;
    }
    public string Session
    {
        get => origin is null ? "" : cookies.GetCookies(new Uri(origin))[$"pictelier_{new Uri(origin).Port}"]?.Value ?? "";
        set { if(origin!=null && value.Length>0 && value.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_'||c=='-'))cookies.Add(new Uri(origin), new Cookie($"pictelier_{new Uri(origin).Port}",value,"/")); }
    }
    public void ClearSession() {foreach(Cookie c in cookies.GetAllCookies())c.Expired=true;}
    private static async Task<JsonNode> ReadJson(HttpResponseMessage response,CancellationToken ct)
    {
        if(response.StatusCode==HttpStatusCode.NoContent)return new JsonObject();
        JsonNode? value=null;
        try {await using var stream=await response.Content.ReadAsStreamAsync(ct);value=await JsonNode.ParseAsync(stream,cancellationToken:ct);}
        catch(JsonException) { if(response.IsSuccessStatusCode)throw new InvalidDataException("本机服务返回的数据格式不正确。"); }
        if(!response.IsSuccessStatusCode) throw new ApiError((int)response.StatusCode,value.Str("message",$"请求失败 ({(int)response.StatusCode})"));
        return value??new JsonObject();
    }
    private async Task<JsonNode> JsonAsync(HttpMethod method,string route,object? body,CancellationToken ct,string? key=null)
    {
        using var request=new HttpRequestMessage(method,Resolve(route));
        if(body is HttpContent content)request.Content=content;
        else if(body!=null)request.Content=JsonContent.Create(body,options:Options);
        if(key!=null)request.Headers.Add("Idempotency-Key",key);
        using var ttl=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var transfer=body is MultipartFormDataContent || route.Contains("/instance-sync/start") || route.Contains("/admin/data/");
        ttl.CancelAfter(transfer ? TimeSpan.FromHours(12) : TimeSpan.FromSeconds(90));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseContentRead,ttl.Token);
        return await ReadJson(response,ttl.Token);
    }
    public Task<JsonNode> GetAsync(string route,CancellationToken ct=default)=>JsonAsync(HttpMethod.Get,route,null,ct);
    public Task<JsonNode> PostAsync(string route,object? body=null,CancellationToken ct=default)=>JsonAsync(HttpMethod.Post,route,body,ct);
    public Task<JsonNode> PutAsync(string route,object body,CancellationToken ct=default)=>JsonAsync(HttpMethod.Put,route,body,ct);
    public Task<JsonNode> PatchAsync(string route,object body,CancellationToken ct=default)=>JsonAsync(HttpMethod.Patch,route,body,ct);
    public Task<JsonNode> DeleteAsync(string route,CancellationToken ct=default)=>JsonAsync(HttpMethod.Delete,route,null,ct);
    public Task<JsonNode> MultipartAsync(string route,MultipartFormDataContent form,string? idempotencyKey=null,CancellationToken ct=default)=>JsonAsync(HttpMethod.Post,route,form,ct,idempotencyKey);
    public async Task<byte[]> BytesAsync(string route,CancellationToken ct=default)
    {
        using var ttl=CancellationTokenSource.CreateLinkedTokenSource(ct);
        ttl.CancelAfter(TimeSpan.FromMinutes(3));
        using var r=await client.GetAsync(Resolve(route),ttl.Token);
        if(!r.IsSuccessStatusCode)await ReadJson(r,ct);
        return await r.Content.ReadAsByteArrayAsync(ct);
    }
    // HttpClient already buffers ResponseContentRead. Keep that seekable buffer
    // alive through image decoding instead of copying it into two more arrays.
    public async Task<T> ReadMediaAsync<T>(string route,Func<Stream,Task<T>> decode,CancellationToken ct)
    {
        using var ttl=CancellationTokenSource.CreateLinkedTokenSource(ct);
        ttl.CancelAfter(TimeSpan.FromMinutes(3));
        using var response=await client.GetAsync(Resolve(route),HttpCompletionOption.ResponseContentRead,ttl.Token);
        if(!response.IsSuccessStatusCode)await ReadJson(response,ttl.Token);
        using var stream=await response.Content.ReadAsStreamAsync(ttl.Token);
        ct.ThrowIfCancellationRequested();
        return await decode(stream);
    }
    public async Task DownloadAsync(string route,string destination,CancellationToken ct=default,IProgress<long>? progress=null)
    {
        using var ttl=CancellationTokenSource.CreateLinkedTokenSource(ct);
        ttl.CancelAfter(TimeSpan.FromMinutes(3));
        using var r=await client.GetAsync(Resolve(route),HttpCompletionOption.ResponseHeadersRead,ttl.Token);
        if(!r.IsSuccessStatusCode)await ReadJson(r,ct);
        var target=Path.GetFullPath(destination);var tmp=target+"."+Guid.NewGuid().ToString("N")+".part";
        try {
            await using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true)){
                await using var source=await r.Content.ReadAsStreamAsync(ct);
                var buf=new byte[131072];int count;
                while((count=await source.ReadAsync(buf,ttl.Token).ConfigureAwait(false))!=0){
                    ttl.CancelAfter(TimeSpan.FromMinutes(3));
                    await stream.WriteAsync(buf.AsMemory(0,count),ct).ConfigureAwait(false);progress?.Report(stream.Position);
                }
                if(r.Content.Headers.ContentLength is long length&&length!=stream.Length)throw new IOException("下载不完整，未替换目标文件。");
            }
            ct.ThrowIfCancellationRequested();File.Move(tmp,target,true);
        } finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public void Dispose(){client.Dispose();}
}
