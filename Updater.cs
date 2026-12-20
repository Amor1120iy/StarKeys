using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed class UpdateException:Exception {
 public UpdateException(string message):base(message){}
 public UpdateException(string message,Exception inner):base(message,inner){}
}

enum UpdatePhase { Downloading,Verifying,Extracting }
sealed record UpdateProgress(UpdatePhase Phase,long Done,long Total);
sealed record UpdateInfo(Version Version,string Tag,string Title,string Notes,string ReleaseUrl,string AssetName,long Size,string DownloadUrl,string? Sha256,string Source="GitHub");
sealed record UpdateCheckResult(Version Current,Version Latest,string Tag,string Title,string Notes,string ReleaseUrl,UpdateInfo? Update);
sealed record StagedUpdate(string WorkDirectory,string PackageDirectory,string ExecutablePath,UpdateInfo Release);

// Checks the public GitHub release, verifies its Windows package and stages it for UpdateInstaller.
static class Updater {
 const string Owner="Amor1120iy",Project="StarKeys";
 internal const string ReleasesPage="https://github.com/Amor1120iy/StarKeys/releases";
 const string ApiUrl="https://api.github.com/repos/Amor1120iy/StarKeys/releases/latest";
 internal const long MaxPackageBytes=256L*1024*1024,MaxExtractedBytes=512L*1024*1024;
 const int MaxPackageEntries=2048;
 internal static readonly Version Current=Normalize(typeof(Updater).Assembly.GetName().Version??new Version(9,0,0,0));
 internal static string CurrentText=>FormatVersion(Current);
 internal static string DataDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StarKeys");
 internal static string UpdatesRoot=>Path.Combine(DataDirectory,"updates");
 static string LogFile=>Path.Combine(DataDirectory,"update.log");

 internal static Version Normalize(Version value)=>new(Math.Max(0,value.Major),Math.Max(0,value.Minor),Math.Max(0,value.Build),Math.Max(0,value.Revision));
 internal static string FormatVersion(Version value)=>value.Revision>0?$"{value.Major}.{value.Minor}.{value.Build}.{value.Revision}":$"{value.Major}.{value.Minor}.{value.Build}";
 internal static string? ArgumentValue(string[] args,string name){
   int index=Array.IndexOf(args,name);
   return index>=0 && index+1<args.Length?args[index+1]:null;
 }
 internal static bool IsSafeVersionLabel(string? text)=>!string.IsNullOrEmpty(text) && text.Length<=24 && text.All(c=>char.IsDigit(c)||c=='.');

 internal static bool TryParseVersion(string? tag,out Version version){
   version=new Version(0,0,0,0);
   if(string.IsNullOrWhiteSpace(tag))return false;
   string text=tag.Trim();
   if(text.StartsWith('v') || text.StartsWith('V'))text=text[1..];
   var parts=text.Split('.');
   if(parts.Length is <2 or >4)return false;
   int[] numbers=new int[4];
   for(int i=0;i<parts.Length;i++){
     if(parts[i].Length==0 || !int.TryParse(parts[i],NumberStyles.None,CultureInfo.InvariantCulture,out numbers[i]))return false;
   }
   version=new Version(numbers[0],numbers[1],numbers[2],numbers[3]);
   return true;
 }

 internal static UpdateCheckResult ParseReleaseResponse(string json,Version current){
   try{
     using var document=JsonDocument.Parse(json);
     var root=document.RootElement;
     if(root.ValueKind!=JsonValueKind.Object)throw new UpdateException("GitHub 返回了无法识别的版本信息，请稍后再试。");
     string tag=Text(root,"tag_name").Trim();
     string body=Text(root,"body");
     if(!TryParseVersion(tag,out var latest))throw new UpdateException("GitHub 最新版本号无法识别，请稍后再试。");
     if(Flag(root,"draft") || Flag(root,"prerelease"))throw new UpdateException("GitHub 上还没有新的正式版本，请稍后再试。");
     string title=Text(root,"name").Trim();
     if(title.Length==0)title="星奏 v"+FormatVersion(latest);
     string html=Text(root,"html_url").Trim();
     string releaseUrl=IsAllowedReleasePage(html)?html:ReleasesPage+"/tag/"+Uri.EscapeDataString(tag);
     current=Normalize(current);
     if(latest<=current)return new UpdateCheckResult(current,latest,tag,title,body,releaseUrl,null);

     if(!root.TryGetProperty("assets",out var assets) || assets.ValueKind!=JsonValueKind.Array)
       throw new UpdateException("GitHub 发布信息中没有更新包列表，请稍后再试。");
     string[] names=tag.StartsWith('v') || tag.StartsWith('V')
       ? new[]{$"StarKeys-{tag}-win-x64.zip"}
       : new[]{$"StarKeys-{tag}-win-x64.zip",$"StarKeys-v{tag}-win-x64.zip"};
     JsonElement? chosen=null;
     foreach(string name in names){
       foreach(var candidate in assets.EnumerateArray()){
         if(candidate.ValueKind==JsonValueKind.Object && string.Equals(Text(candidate,"name"),name,StringComparison.OrdinalIgnoreCase)){chosen=candidate;break;}
       }
       if(chosen is not null)break;
     }
     if(chosen is not JsonElement asset)throw new UpdateException($"最新正式版 v{FormatVersion(latest)} 暂未提供 Windows x64 更新包，请稍后再试。");
     string assetName=Text(asset,"name");
     if(!asset.TryGetProperty("size",out var sizeElement) || !sizeElement.TryGetInt64(out long size) || size<=0 || size>MaxPackageBytes)
       throw new UpdateException("GitHub 返回的更新包大小异常，已停止检查。");
     string download=Text(asset,"browser_download_url").Trim();
     if(!Uri.TryCreate(download,UriKind.Absolute,out var downloadUri) || !IsAllowedDownloadUri(downloadUri))
       throw new UpdateException("GitHub 返回的更新包地址无效，已停止检查。");
     string? sha256=null;
     string digest=Text(asset,"digest").Trim();
     if(digest.Length>0){
       if(!digest.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase))throw new UpdateException("更新包使用了无法识别的校验算法，已停止检查。");
       string hex=digest[7..].ToLowerInvariant();
       if(hex.Length!=64 || hex.Any(c=>!Uri.IsHexDigit(c)))throw new UpdateException("GitHub 返回的更新包校验值无效，已停止检查。");
       sha256=hex;
     }
     if(sha256 is null)throw new UpdateException("GitHub 尚未提供更新包校验值，请稍后再试。");
     var info=new UpdateInfo(latest,tag,title,body,releaseUrl,assetName,size,downloadUri.AbsoluteUri,sha256);
     return new UpdateCheckResult(current,latest,tag,title,body,releaseUrl,info);
   }catch(JsonException){throw new UpdateException("GitHub 返回了无法识别的版本信息，请稍后再试。");}
 }

 static string Text(JsonElement element,string name)=>element.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String?value.GetString()??"":"";
 static bool Flag(JsonElement element,string name)=>element.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.True;

 internal static bool IsHttps(Uri uri)=>uri.IsAbsoluteUri && uri.Scheme==Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo);
 static bool IsAllowedApiUri(Uri uri)=>IsHttps(uri) && uri.Host.Equals("api.github.com",StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath.Equals("/repos/"+Owner+"/"+Project+"/releases/latest",StringComparison.Ordinal);
 static bool IsAllowedReleasePageUri(Uri uri)=>IsHttps(uri) && uri.Host.Equals("github.com",StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath.StartsWith("/"+Owner+"/"+Project+"/releases/",StringComparison.OrdinalIgnoreCase);
 static bool IsAllowedReleasePage(string value)=>Uri.TryCreate(value,UriKind.Absolute,out var uri) && IsAllowedReleasePageUri(uri);
 static bool IsAllowedDownloadUri(Uri uri){
   if(!IsHttps(uri))return false;
   if(uri.Host.Equals("github.com",StringComparison.OrdinalIgnoreCase))
     return uri.AbsolutePath.StartsWith("/"+Owner+"/"+Project+"/releases/download/",StringComparison.OrdinalIgnoreCase);
   return uri.Host.Equals("release-assets.githubusercontent.com",StringComparison.OrdinalIgnoreCase)
     || uri.Host.Equals("objects.githubusercontent.com",StringComparison.OrdinalIgnoreCase)
     || uri.Host.Equals("github-releases.githubusercontent.com",StringComparison.OrdinalIgnoreCase);
 }
 internal static bool IsAllowedMirrorDownloadUri(Uri uri)=>IsHttps(uri) && uri.IsDefaultPort
   && (uri.Host.Equals("mirrorchyan.com",StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".mirrorchyan.com",StringComparison.OrdinalIgnoreCase));

 static HttpClient CreateClient(bool api){
   var handler=new SocketsHttpHandler{
     AllowAutoRedirect=false,
     AutomaticDecompression=api?DecompressionMethods.GZip|DecompressionMethods.Deflate|DecompressionMethods.Brotli:DecompressionMethods.None,
     ConnectTimeout=TimeSpan.FromSeconds(15),
     PooledConnectionLifetime=TimeSpan.FromMinutes(5)
   };
   var client=new HttpClient(handler,true){Timeout=Timeout.InfiniteTimeSpan};
   client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("StarKeys",CurrentText));
   client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(+https://github.com/"+Owner+"/"+Project+")"));
   if(api){
     client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
     client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version","2022-11-28");
     string? token=Environment.GetEnvironmentVariable("GITHUB_TOKEN");
     if(!string.IsNullOrWhiteSpace(token))client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",token.Trim());
   }
   return client;
 }

 // Redirects are followed by hand so every hop is still an HTTPS GitHub address.
 static async Task<HttpResponseMessage> SendCheckedAsync(HttpClient client,Uri uri,HttpCompletionOption option,Func<Uri,bool> allowed,CancellationToken ct){
   for(int hop=0;hop<=8;hop++){
     if(!allowed(uri))throw new UpdateException("更新地址不是受信任的 GitHub 地址，已停止。");
     using var request=new HttpRequestMessage(HttpMethod.Get,uri);
     var response=await client.SendAsync(request,option,ct).ConfigureAwait(false);
     int code=(int)response.StatusCode;
     if(code is 301 or 302 or 303 or 307 or 308){
       Uri? location=response.Headers.Location;
       if(location is null){response.Dispose();throw new UpdateException("GitHub 返回了不完整的更新跳转，请稍后再试。");}
       Uri next=location.IsAbsoluteUri?location:new Uri(uri,location);
       response.Dispose();
       uri=next;continue;
     }
     return response;
   }
   throw new UpdateException("更新地址跳转次数过多，已停止。");
 }

 internal static async Task<UpdateCheckResult> CheckAsync(Version current,CancellationToken ct){
   using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
   timeout.CancelAfter(TimeSpan.FromSeconds(25));
   try{
     using var client=CreateClient(true);
     using var response=await SendCheckedAsync(client,new Uri(ApiUrl),HttpCompletionOption.ResponseHeadersRead,IsAllowedApiUri,timeout.Token).ConfigureAwait(false);
     if(!response.IsSuccessStatusCode)throw new UpdateException(ApiError(response.StatusCode));
     using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
     byte[] bytes=await ReadLimitedAsync(stream,1024*1024,timeout.Token).ConfigureAwait(false);
     return ParseReleaseResponse(Encoding.UTF8.GetString(bytes),current);
   }catch(OperationCanceledException) when(!ct.IsCancellationRequested){
     throw new UpdateException("连接 GitHub 超时，请检查网络后重试。");
   }catch(HttpRequestException ex){
     throw new UpdateException("无法连接 GitHub 检查更新，请检查网络后重试。",ex);
   }catch(IOException ex){
     throw new UpdateException("读取 GitHub 版本信息失败，请稍后重试。",ex);
   }
 }

 static string ApiError(HttpStatusCode status)=>status switch{
   HttpStatusCode.NotFound=>"GitHub 仓库还没有发布正式版本。",
   HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests=>"GitHub 暂时限制了更新查询，请稍后再试。",
   _=>$"GitHub 返回错误（HTTP {(int)status}），请稍后再试。"
 };
 static string DownloadError(HttpStatusCode status,string service)=>status switch{
   HttpStatusCode.NotFound=>$"更新包已从 {service} 下架或尚未上传完成，请稍后再试。",
   HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests=>$"{service} 暂时限制了下载，请稍后再试。",
   _=>$"{service} 下载服务返回错误（HTTP {(int)status}），请稍后再试。"
 };

 internal static async Task<byte[]> ReadLimitedAsync(Stream stream,int limit,CancellationToken ct){
   using var memory=new MemoryStream();
   byte[] buffer=new byte[16384];
   int read;
   while((read=await stream.ReadAsync(buffer.AsMemory(),ct).ConfigureAwait(false))>0){
     if(memory.Length+read>limit)throw new UpdateException("更新服务返回的版本信息过大，已停止读取。");
     memory.Write(buffer,0,read);
   }
   return memory.ToArray();
 }

 static async Task<HttpResponseMessage> GetDownloadAsync(UpdateInfo info,CancellationToken ct){
   Uri uri=new Uri(info.DownloadUrl);
   bool mirror=info.Source==MirrorChyan.SourceName;
   string service=mirror?MirrorChyan.SourceName:"GitHub";
   using var headerTimeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
   headerTimeout.CancelAfter(TimeSpan.FromSeconds(25));
   try{
     using var client=CreateClient(false);
     var response=mirror
       ? await SendMirrorAsync(client,uri,headerTimeout.Token).ConfigureAwait(false)
       : await SendCheckedAsync(client,uri,HttpCompletionOption.ResponseHeadersRead,IsAllowedDownloadUri,headerTimeout.Token).ConfigureAwait(false);
     if(!response.IsSuccessStatusCode){
       var code=response.StatusCode;
       string? detail=null;
       if(mirror)detail=await MirrorChyan.DescribeFailureAsync(response,headerTimeout.Token).ConfigureAwait(false);
       response.Dispose();
       throw new UpdateException(detail??DownloadError(code,service));
     }
     return response;
   }catch(OperationCanceledException) when(!ct.IsCancellationRequested){
     throw new UpdateException($"连接 {service} 下载服务器超时，请检查网络后重试。");
   }catch(HttpRequestException ex){
     throw new UpdateException($"无法连接 {service} 下载服务器，请检查网络后重试。",ex);
   }
 }

 // Mirror酱 的下载链接只在第一跳要求属于 mirrorchyan.com，随后跟随 CDN 的 HTTPS 重定向。
 static async Task<HttpResponseMessage> SendMirrorAsync(HttpClient client,Uri uri,CancellationToken ct){
   bool first=true;
   for(int hop=0;hop<=8;hop++){
     bool allowed=first?IsAllowedMirrorDownloadUri(uri):IsHttps(uri);
     if(!allowed)throw new UpdateException("更新地址不是受信任的 Mirror酱 地址，已停止。");
     first=false;
     using var request=new HttpRequestMessage(HttpMethod.Get,uri);
     var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
     int code=(int)response.StatusCode;
     if(code is 301 or 302 or 303 or 307 or 308){
       Uri? location=response.Headers.Location;
       if(location is null){response.Dispose();throw new UpdateException("Mirror酱 返回了不完整的更新跳转，请稍后再试。");}
       Uri next=location.IsAbsoluteUri?location:new Uri(uri,location);
       response.Dispose();
       uri=next;continue;
     }
     return response;
   }
   throw new UpdateException("更新地址跳转次数过多，已停止。");
 }

 static async Task DownloadPackageAsync(UpdateInfo info,string destination,IProgress<UpdateProgress>? progress,CancellationToken ct){
   try{
     using var response=await GetDownloadAsync(info,ct).ConfigureAwait(false);
     long? announced=response.Content.Headers.ContentLength;
     if(announced is long length && length!=info.Size)throw new UpdateException($"{info.Source} 返回的更新包大小与发布信息不符，已停止下载。");
     using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
     using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);
     byte[] buffer=new byte[81920];
     long total=0,reported=0;
     while(true){
       using var readTimeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
       readTimeout.CancelAfter(TimeSpan.FromSeconds(30));
       int read=await input.ReadAsync(buffer.AsMemory(),readTimeout.Token).ConfigureAwait(false);
       if(read==0)break;
       total+=read;
       if(total>info.Size)throw new UpdateException("下载的数据超过更新包大小，已停止。");
       await output.WriteAsync(buffer.AsMemory(0,read),ct).ConfigureAwait(false);
       if(total-reported>=64*1024 || total==info.Size){
         reported=total;progress?.Report(new(UpdatePhase.Downloading,total,info.Size));
       }
     }
     await output.FlushAsync(ct).ConfigureAwait(false);
     if(total!=info.Size)throw new UpdateException("下载的更新包不完整，请重试。");
     progress?.Report(new(UpdatePhase.Downloading,total,info.Size));
   }catch(OperationCanceledException) when(!ct.IsCancellationRequested){
     throw new UpdateException("下载更新包超时，请检查网络后重试。");
   }catch(HttpRequestException ex){
     throw new UpdateException("下载更新包时网络中断，请重试。",ex);
   }catch(IOException ex){
     throw new UpdateException("下载更新包失败，请检查网络或磁盘空间后重试。",ex);
   }
 }

 internal static async Task<StagedUpdate> PrepareUpdateAsync(UpdateInfo info,IProgress<UpdateProgress>? progress,CancellationToken ct){
   Directory.CreateDirectory(UpdatesRoot);
   string work=Path.Combine(UpdatesRoot,DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")[..8]);
   Directory.CreateDirectory(work);
   try{
     string archive=Path.Combine(work,"package.zip");
     await DownloadPackageAsync(info,archive,progress,ct).ConfigureAwait(false);
     var staged=await StagePackageAsync(info,archive,work,progress,ct).ConfigureAwait(false);
     TryDeleteFile(archive);
     return staged;
   }catch(OperationCanceledException){TryDeleteUpdateDirectory(work);throw;}
   catch(UpdateException){TryDeleteUpdateDirectory(work);throw;}
   catch(Exception ex){TryDeleteUpdateDirectory(work);throw new UpdateException("准备更新失败："+ex.Message,ex);}
 }

 // Checks size, published SHA-256 digest, ZIP paths and the version inside StarKeys.exe.
 internal static async Task<StagedUpdate> StagePackageAsync(UpdateInfo info,string archive,string workDirectory,IProgress<UpdateProgress>? progress,CancellationToken ct){
   workDirectory=Path.GetFullPath(workDirectory);
   if(!Path.IsPathFullyQualified(archive) || !File.Exists(archive))throw new UpdateException("下载的更新包不存在，请重新检查更新。");
   if(new FileInfo(archive).Length!=info.Size)throw new UpdateException("更新包大小与发布信息不符，已停止安装。");
   if(info.Sha256 is null)throw new UpdateException("更新包缺少 SHA-256，已停止安装。");
   {
     ct.ThrowIfCancellationRequested();progress?.Report(new(UpdatePhase.Verifying,info.Size,info.Size));
     byte[] hash;
     try{
       await using var file=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);
       hash=await SHA256.HashDataAsync(file,ct).ConfigureAwait(false);
     }catch(IOException ex){throw new UpdateException("读取更新包校验值时失败，请重新检查更新。",ex);}
     string actual=Convert.ToHexString(hash).ToLowerInvariant();
     if(!string.Equals(actual,info.Sha256,StringComparison.OrdinalIgnoreCase))throw new UpdateException("更新包 SHA-256 校验失败，文件可能不完整或已被替换，已停止安装。");
   }
   ct.ThrowIfCancellationRequested();
   string root=Path.Combine(workDirectory,"extract");
   try{
     var extracted=await Task.Run(()=>ExtractPackage(archive,root,info.Version,progress,ct),ct).ConfigureAwait(false);
     string packageDir=Path.GetDirectoryName(extracted)!;
     return new StagedUpdate(workDirectory,packageDir,extracted,info);
   }catch(UpdateException){throw;}
   catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException){
     throw new UpdateException("更新包无法校验或解压，请确认磁盘空间充足后重试。",ex);
   }
 }

 static string ExtractPackage(string archive,string root,Version expected,IProgress<UpdateProgress>? progress,CancellationToken ct){
   root=Path.GetFullPath(root);
   if(Directory.Exists(root))Directory.Delete(root,true);
   Directory.CreateDirectory(root);
   using(var zip=ZipFile.OpenRead(archive)){
     if(zip.Entries.Count==0 || zip.Entries.Count>MaxPackageEntries)throw new UpdateException("更新包文件数量异常，已停止安装。");
     int total=zip.Entries.Count(entry=>!string.IsNullOrEmpty(entry.Name)),processed=0;
     long declared=0;
     foreach(var entry in zip.Entries){
       ct.ThrowIfCancellationRequested();
       if(entry.Length<0 || declared+entry.Length>MaxExtractedBytes)throw new UpdateException("更新包解压后体积异常，已停止安装。");
       declared+=entry.Length;
       if(((entry.ExternalAttributes>>16)&0xf000)==0xa000 || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint)!=0)
         throw new UpdateException("更新包包含链接，已停止安装。");
       string destination=SafeDestination(root,entry.FullName.TrimEnd('/','\\'));
       if(string.IsNullOrEmpty(entry.Name))continue;
       string? parent=Path.GetDirectoryName(destination);
       if(parent is not null)Directory.CreateDirectory(parent);
       using var source=entry.Open();
       using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,FileOptions.SequentialScan);
       source.CopyTo(output);
       processed++;progress?.Report(new(UpdatePhase.Extracting,processed,total));
     }
   }
   string[] executables=Directory.GetFiles(root,"StarKeys.exe",SearchOption.AllDirectories);
   if(executables.Length!=1)throw new UpdateException("更新包中没有找到唯一的 StarKeys.exe，已停止安装。");
   string exe=executables[0];
   var version=FileVersionInfo.GetVersionInfo(exe);
   var actual=new Version(Math.Max(0,version.FileMajorPart),Math.Max(0,version.FileMinorPart),Math.Max(0,version.FileBuildPart),Math.Max(0,version.FilePrivatePart));
   if(actual!=Normalize(expected))throw new UpdateException("更新包中的程序版本与发布信息不一致，已停止安装。");
   return exe;
 }

 internal static string FormatReleaseNotes(string notes,int limit=1800){
   if(string.IsNullOrWhiteSpace(notes))return "本次发布暂未填写更新说明，可以前往发布页查看。";
   var kept=new List<string>();
   foreach(string raw in notes.Replace("\r\n","\n").Replace('\r','\n').Split('\n')){
     string line=raw.Trim();
     if(line.StartsWith("```") || (line.StartsWith("![") && line.Contains("](")) || Regex.IsMatch(line,"^<img\\b",RegexOptions.IgnoreCase))continue;
     line=Regex.Replace(line,@"^#{1,6}\s*","");
     line=Regex.Replace(line,@"^>\s?","");
     line=Regex.Replace(line,@"^[-*+]\s+","• ");
     line=Regex.Replace(line,@"\[([^\]]+)\]\([^)]+\)","$1");
     line=Regex.Replace(line,@"<https?://[^>]+>","");
     line=line.Replace("**","").Replace("__","").Replace("`","");
     if(line.Length==0){if(kept.Count>0 && kept[^1].Length>0)kept.Add("");}
     else kept.Add(line);
   }
   string text=string.Join("\n",kept).Trim();
   if(text.Length==0)return "本次发布说明主要包含图片，可以前往 GitHub 查看发布页。";
   return text.Length<=limit?text:text[..limit].TrimEnd()+"\n…（完整说明请见 GitHub 发布页）";
 }

 static string SafeDestination(string root,string entryName){
   string normalized=entryName.Replace('\\','/');
   if(normalized.StartsWith('/') || normalized.Length>=2 && normalized[1]==':' || normalized.Contains('\0'))throw new UpdateException("更新包中包含不安全的文件路径，已停止安装。");
   string[] parts=normalized.Split('/',StringSplitOptions.RemoveEmptyEntries);
   if(parts.Length==0 || parts.Any(part=>part is "." or ".." || part.Contains(':') || part.EndsWith('.') || part.EndsWith(' ')))throw new UpdateException("更新包中包含不安全的文件路径，已停止安装。");
   string destination=Path.GetFullPath(Path.Combine(new[]{root}.Concat(parts).ToArray()));
   string prefix=root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
   if(!destination.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new UpdateException("更新包中包含不安全的文件路径，已停止安装。");
   return destination;
 }

 internal static void Log(string message){
   try{Directory.CreateDirectory(DataDirectory);File.AppendAllText(LogFile,$"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\n");}catch{}
 }
 internal static bool TryDeleteUpdateDirectory(string? path){
   try{
     if(string.IsNullOrWhiteSpace(path))return false;
     string root=Path.GetFullPath(UpdatesRoot).TrimEnd(Path.DirectorySeparatorChar);
     string full=Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
     if(!full.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return false;
     if(Directory.Exists(full))Directory.Delete(full,true);
     return !Directory.Exists(full);
   }catch{return false;}
 }
 static void TryDeleteFile(string path){
   try{if(File.Exists(path))File.Delete(path);}catch{}
 }
 // Old download folders are removed on the next launch. A fresh folder stays untouched in case another window is using it.
 internal static void CleanupStaleInBackground(){
   _=Task.Run(()=>{
     try{
       if(!Directory.Exists(UpdatesRoot))return;
       foreach(string folder in Directory.EnumerateDirectories(UpdatesRoot)){
         try{if(Directory.GetLastWriteTimeUtc(folder)<DateTime.UtcNow.AddHours(-24))Directory.Delete(folder,true);}catch{}
       }
     }catch{}
   });
 }
}
