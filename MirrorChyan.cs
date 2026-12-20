using System.Security.Cryptography;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

sealed record MirrorCheckResult(int Code,string Message,bool Ok,Version Latest,string VersionName,string Notes,string? DownloadUrl,long? Size,string? Sha256){
 internal bool HasDownload=>Ok && Sha256 is not null && DownloadUrl is not null && Size is long size && size>0 && size<=Updater.MaxPackageBytes;
 internal bool IsCdkIssue=>Code is 7001 or 7002 or 7003 or 7004 or 7005 or 8009;
}

// Mirror酱（MirrorChyan）更新通道：版本检查、CDK 存取和错误提示。
// CDK 只出现在检查请求的 query 中，不写入日志，也不进入任何导出。
static class MirrorChyan {
 internal const string SourceName="Mirror酱";
 internal const string ResourceId="StarKeys";
 internal const string ProjectUrl="https://mirrorchyan.com/zh/projects?rid=StarKeys";
 const string ApiUrl="https://mirrorchyan.com/api/resources/"+ResourceId+"/latest";
 static string CdkPath=>Path.Combine(Updater.DataDirectory,"mirrorchyan.cdk");

 internal static string LoadCdk(string? path=null){
   try{
     path??=CdkPath;
     if(!File.Exists(path) || new FileInfo(path).Length>4096)return "";
     var bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
     try{return Encoding.UTF8.GetString(bytes);}
     finally{CryptographicOperations.ZeroMemory(bytes);}
   }catch(Exception ex) when(ex is IOException or CryptographicException or UnauthorizedAccessException){return "";}
 }

 internal static void SaveCdk(string? cdk,string? path=null){
   string value=(cdk??"").Trim();
   if(value.Length>256 || value.Any(char.IsControl))throw new UpdateException("请检查 CDK 的长度与格式。");
   path??=CdkPath;
   try{
     if(value.Length==0){File.Delete(path);return;}
     Directory.CreateDirectory(Path.GetDirectoryName(path)!);
     string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
     byte[] bytes=Encoding.UTF8.GetBytes(value);
     try{
       File.WriteAllBytes(temp,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
       File.Move(temp,path,true);
     }finally{
       CryptographicOperations.ZeroMemory(bytes);
       try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
     }
   }catch(Exception ex){throw new UpdateException("无法保存 Mirror酱 CDK，请检查当前 Windows 账户和磁盘权限。",ex);}
 }

 // StarKeys distributes full win-x64 archives, never patches.
 internal static Uri BuildApiUri(string? cdk)=>new(ApiUrl+
   "?current_version=&os=win&arch=x64&channel=stable&user_agent=starkeys_desktop&cdk="+Uri.EscapeDataString(cdk??""));

 static HttpClient CreateClient(){
   var handler=new SocketsHttpHandler{
     AllowAutoRedirect=false,
     AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate|DecompressionMethods.Brotli,
     ConnectTimeout=TimeSpan.FromSeconds(15),
     PooledConnectionLifetime=TimeSpan.FromMinutes(5)
   };
   var client=new HttpClient(handler,true){Timeout=Timeout.InfiniteTimeSpan};
   client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("StarKeys",Updater.CurrentText));
   client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(+https://github.com/Amor1120iy/StarKeys)"));
   client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
   return client;
 }

 internal static async Task<MirrorCheckResult> CheckAsync(string? cdk,CancellationToken ct){
   using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
   timeout.CancelAfter(TimeSpan.FromSeconds(12));
   try{
     using var client=CreateClient();
     using var request=new HttpRequestMessage(HttpMethod.Get,BuildApiUri(cdk));
     using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
     using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
     byte[] bytes=await Updater.ReadLimitedAsync(stream,1024*1024,timeout.Token).ConfigureAwait(false);
     string body=Encoding.UTF8.GetString(bytes);
     MirrorCheckResult result=Parse(body);
     if(!response.IsSuccessStatusCode && result.Ok)
       return Failure((int)response.StatusCode,$"Mirror酱 服务返回错误（HTTP {(int)response.StatusCode}），请稍后再试或改用 GitHub 更新。");
     return result;
   }catch(OperationCanceledException) when(!ct.IsCancellationRequested){
     throw new UpdateException("连接 Mirror酱 超时，请检查网络后重试。");
   }catch(HttpRequestException ex){
     throw new UpdateException("无法连接 Mirror酱 检查更新，请检查网络后重试。",ex);
   }catch(IOException ex){
     throw new UpdateException("读取 Mirror酱 版本信息失败，请稍后重试。",ex);
   }
 }

 internal static MirrorCheckResult Parse(string json){
   try{
     using var document=JsonDocument.Parse(json);
     var root=document.RootElement;
     if(root.ValueKind!=JsonValueKind.Object)throw new UpdateException("Mirror酱 返回了无法识别的版本信息，请稍后再试。");
     if(!root.TryGetProperty("code",out var codeElement) || codeElement.ValueKind!=JsonValueKind.Number || !codeElement.TryGetInt32(out int code))
       throw new UpdateException("Mirror酱 返回了无法识别的版本信息，请稍后再试。");
     if(code!=0)return Failure(code,Describe(code));
     if(!root.TryGetProperty("data",out var data) || data.ValueKind!=JsonValueKind.Object)
       throw new UpdateException("Mirror酱 返回了无法识别的版本信息，请稍后再试。");
     if(Text(data,"channel").ToLowerInvariant() is not ("" or "stable") ||
        Text(data,"os").ToLowerInvariant() is not ("" or "win" or "windows") ||
        Text(data,"arch").ToLowerInvariant() is not ("" or "x64" or "amd64") ||
        Text(data,"update_type").ToLowerInvariant() is not ("" or "full"))
       throw new UpdateException("Mirror酱 未提供适用的 Windows x64 正式版完整包。");
     string versionName=Text(data,"version_name").Trim();
     if(!Updater.TryParseVersion(versionName,out var latest))
       throw new UpdateException("Mirror酱 返回的最新版本号无法识别，请稍后再试。");
     string notes=Text(data,"release_note");
     string url=Text(data,"url").Trim();
     long? size=null;
     if(data.TryGetProperty("filesize",out var sizeElement)){
       if(sizeElement.ValueKind==JsonValueKind.Number && sizeElement.TryGetInt64(out long number))size=number;
       else if(sizeElement.ValueKind==JsonValueKind.String && long.TryParse(sizeElement.GetString(),NumberStyles.None,CultureInfo.InvariantCulture,out long parsed))size=parsed;
     }
     string? download=null;
     if(url.Length>0 && Uri.TryCreate(url,UriKind.Absolute,out var uri) && Updater.IsAllowedMirrorDownloadUri(uri))download=uri.AbsoluteUri;
     string sha=Text(data,"sha256").Trim().ToLowerInvariant();
     string? sha256=sha.Length==64 && sha.All(c=>Uri.IsHexDigit(c))?sha:null;
     return new MirrorCheckResult(0,"",true,latest,versionName,notes,download,size,sha256);
   }catch(JsonException){throw new UpdateException("Mirror酱 返回了无法识别的版本信息，请稍后再试。");}
 }

 internal static async Task<string?> DescribeFailureAsync(HttpResponseMessage response,CancellationToken ct){
   try{
     using var stream=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
     byte[] bytes=await Updater.ReadLimitedAsync(stream,64*1024,ct).ConfigureAwait(false);
     return DescribeFailure(Encoding.UTF8.GetString(bytes));
   }catch(Exception ex) when(ex is IOException or HttpRequestException or OperationCanceledException or UpdateException){return null;}
 }

 internal static string? DescribeFailure(string json){
   try{
     using var document=JsonDocument.Parse(json);
     var root=document.RootElement;
     if(root.ValueKind!=JsonValueKind.Object)return null;
     if(!root.TryGetProperty("code",out var codeElement) || codeElement.ValueKind!=JsonValueKind.Number || !codeElement.TryGetInt32(out int code) || code==0)return null;
     return Describe(code);
   }catch(JsonException){return null;}
 }

 static MirrorCheckResult Failure(int code,string message)=>new(code,message,false,new Version(0,0,0,0),"","",null,null,null);

 static string Text(JsonElement element,string name)=>element.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String?value.GetString()??"":"";

 internal static string Describe(int code)=>code switch{
   1001=>"Mirror酱 请求参数不正确，请稍后再试或改用 GitHub 更新。",
   7001=>"Mirror酱 CDK 已过期，请更换或续费 CDK，或改用 GitHub 更新。",
   7002=>"Mirror酱 CDK 错误，请检查输入并重新填写，或改用 GitHub 更新。",
   7003=>"Mirror酱 CDK 今日下载次数已达上限，请明日再试或改用 GitHub 更新。",
   7004=>"Mirror酱 CDK 类型与星奏不匹配，请使用适用于本应用的 CDK。",
   7005=>"Mirror酱 CDK 已被封禁，请联系 Mirror酱 用户售后。",
   8001=>"当前平台暂无可用的 Mirror酱 更新资源，请改用 GitHub 更新。",
   8002 or 8003 or 8004=>"Mirror酱 请求参数不正确，请改用 GitHub 更新。",
   8009=>"该 CDK 仅用于流程测试，不支持实际下载，请改用正式 CDK 或 GitHub 更新。",
   <0=>"Mirror酱 服务出现异常，请稍后再试或改用 GitHub 更新。",
   _=>$"Mirror酱 返回错误（{code}），请稍后再试或改用 GitHub 更新。"
 };
}
