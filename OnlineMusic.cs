using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using NAudio.Wave;

sealed record SearchResults(OnlineTrack[] Tracks,int? Total,bool HasMore);

sealed class OnlineTrack(string source,string id,int number,string title,string artist,string album,int duration,bool restricted)
    : INotifyPropertyChanged {
 public string Id=>id;
 public string Source=>source;
 public string Number=>number.ToString("00");
 public string Title=>title;
 public string Artist=>artist;
 public string Album=>album;
 public string Duration=>duration>0 ? $"{duration/60000:00}:{duration/1000%60:00}" : "—";
 // Allow a small difference between the catalogue duration and MP3 frame boundaries.
 public double MinimumSeconds=>Math.Max(0,duration-Math.Min(2500,duration*.05))/1000.0;
 public string Name=>OnlineMusic.SafeName(title,artist);
 public bool CanPlay=>Unavailable.Length==0;
 public bool CanImport=>CanPlay && ImportLimit.Length==0;
 public string Unavailable{get;private set;}=restricted?"暂无公开音源":"";
 double? actualSeconds;
 bool trial;
 public void ResetQuality(){
   actualSeconds=null;
   trial=false;
   if(!restricted)Unavailable="";
   PropertyChanged?.Invoke(this,new(null));
 }
 public string ImportLimit=>duration>900000 || actualSeconds>900 ? "超过 15 分钟" :
   duration<=0 ? "时长未知" : trial || actualSeconds<MinimumSeconds ? "仅可试听片段" : "";
 public string Preview{get;private set;}="试听";
 public event PropertyChangedEventHandler? PropertyChanged;
 public void SetPreview(string label){
   Preview=label;
   PropertyChanged?.Invoke(this,new(nameof(Preview)));
 }
 public void MarkUnavailable(){
   Unavailable="暂无公开音源";
   PropertyChanged?.Invoke(this,new(null));
 }
 public void CheckDuration(TimeSpan actual,bool trialOnly=false){
   trial=trialOnly;
   actualSeconds=actual.TotalSeconds;
   PropertyChanged?.Invoke(this,new(null));
 }
}

// A single, bounded in-memory audio buffer is shared between preview and transcription.
sealed record OnlineAudio(OnlineTrack Track,byte[] Data,string Quality,bool Trial) {
 internal StreamMediaFoundationReader Open()=>new(new MemoryStream(Data,false),new());
}

sealed class NoPublicAudioException():Exception("这首歌暂无公开音源，请换个版本或导入本地文件。");

static class OnlineMusic {
 internal const int PageSize=20;
 const string Api="https://music.mutool.top/api";
 static readonly string[] Hosts=["music.mutool.top","sq-music.mutool.top","zj-music.mutool.top","music-gz.onaws.top"];
 static readonly Uri Referer=new("https://music.mutool.top/app");
 static readonly HttpClient Client=new(new HttpClientHandler{
   AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.All
 }){Timeout=Timeout.InfiniteTimeSpan};

 internal static string SafeName(string title,string artist){
   var value=string.IsNullOrWhiteSpace(artist)?title:title+" - "+artist;
   var invalid=Path.GetInvalidFileNameChars();
   value=string.Concat(value.Select(c=>invalid.Contains(c)||char.IsControl(c)?' ':c)).Trim(' ','.');
   if(value.Length>96)value=value[..(char.IsHighSurrogate(value[95])?95:96)].TrimEnd(' ','.');
   if(value.Length==0)return "在线歌曲";
   var stem=value.Split('.')[0].TrimEnd().ToUpperInvariant();
   if(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
      (stem.Length==4 && (stem.StartsWith("COM")||stem.StartsWith("LPT"))))value="_"+value;
   return value;
 }

 internal static Uri AudioLocation(Uri current,Uri? target){
   if(target==null)throw new NoPublicAudioException();
   var uri=target.IsAbsoluteUri?target:new Uri(current,target);
   if(uri.Scheme is not ("https" or "http") || !uri.IsDefaultPort || uri.UserInfo!="" ||
      !(Hosts.Contains(uri.IdnHost,StringComparer.OrdinalIgnoreCase) && uri.AbsolutePath=="/api" ||
        uri.IdnHost.EndsWith(".music.126.net",StringComparison.OrdinalIgnoreCase) ||
        uri.IdnHost.EndsWith(".music.tc.qq.com",StringComparison.OrdinalIgnoreCase)))
     throw new NoPublicAudioException();
   // The public player sometimes returns an HTTP link. Only use the CDN over TLS.
   return uri.Scheme=="https"?uri:new UriBuilder(uri){Scheme="https",Port=-1}.Uri;
 }

 static async Task<HttpResponseMessage> Get(Uri uri,long? offset,CancellationToken ct){
   for(int hop=0;hop<5;hop++){
     using var request=new HttpRequestMessage(HttpMethod.Get,uri);
     request.Headers.UserAgent.ParseAdd("StarKeys/"+Updater.CurrentText);
     request.Headers.Referrer=Referer;
     if(offset!=null)request.Headers.Range=new(offset,offset+4*1024*1024-1);
     var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
     if((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))return response;
     using(response){
       if(offset==null)throw new HttpRequestException("音源服务重定向异常");
       uri=AudioLocation(uri,response.Headers.Location);
     }
   }
   throw new NoPublicAudioException();
 }

 static async Task<byte[]> Fetch(Uri uri,CancellationToken ct){
   using var response=await Get(uri,null,ct).ConfigureAwait(false);
   response.EnsureSuccessStatusCode();
   const int maximum=2*1024*1024;
   if(response.Content.Headers.ContentLength>maximum)throw new InvalidDataException("返回结果过大，请换个关键词。");
   await using var stream=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
   using var data=new MemoryStream();
   var chunk=new byte[32768];
   int n;
   while((n=await stream.ReadAsync(chunk,ct).ConfigureAwait(false))>0){
     if(data.Length+n>maximum)throw new InvalidDataException("返回结果过大，请换个关键词。");
     data.Write(chunk,0,n);
   }
   return data.ToArray();
 }

 // A node may cap each 206 response. Commit a segment only after checking its offset and size.
 static async Task<bool> ReadSegment(Uri uri,MemoryStream data,long? previousSize,IProgress<int>? progress,CancellationToken ct){
   const int maximum=96*1024*1024;
   long start=data.Length;
   using var response=await Get(uri,start,ct).ConfigureAwait(false);
   response.EnsureSuccessStatusCode();
   var headers=response.Content.Headers;
   if(headers.ContentType?.MediaType?.ToLowerInvariant() is not
       ("audio/mpeg" or "audio/mp3" or "audio/flac" or "audio/x-flac" or "application/octet-stream"))
     throw new NoPublicAudioException();
   long? expected=headers.ContentLength,total=expected;
   if(response.StatusCode==HttpStatusCode.PartialContent){
     var range=headers.ContentRange;
     if(range==null || range.Unit!="bytes" || range.From!=start || range.To is not long last ||
        range.Length is not long length || last>=length || last<start || (expected!=null && expected!=last-start+1))
       throw new IOException("音频分段错误");
     expected=last-start+1;total=length;
   }else if(start!=0 || response.StatusCode!=HttpStatusCode.OK)throw new IOException("音频节点无法续传");
   if(previousSize!=null && total!=previousSize)throw new IOException("音频长度变化");
   if(total>maximum)throw new InvalidDataException("音频超过 96 MB，请改用较低音质。");
   if(total>0 && start==0)data.Capacity=(int)total.Value;
   await using var stream=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
   var chunk=new byte[65536];
   int percent=-1;
   while(expected==null || data.Length-start<expected){
     int want=(int)Math.Min(chunk.Length,(expected??long.MaxValue)-(data.Length-start));
     int n=await stream.ReadAsync(chunk.AsMemory(0,want),ct).ConfigureAwait(false);
     if(n==0){
       if(expected!=null)throw new IOException("音频分段不完整");
       break;
     }
     if(data.Length+n>maximum)throw new InvalidDataException("音频超过 96 MB，请改用较低音质。");
     data.Write(chunk,0,n);
     if(total>0){
       int value=(int)(data.Length*100/total);
       if(percent!=value)progress?.Report(percent=value);
     }
   }
   if(start==0 && !AudioHeader(data))throw new NoPublicAudioException();
   return total==null || data.Length==total;
 }
 static bool AudioHeader(MemoryStream data){
   var bytes=data.GetBuffer().AsSpan(0,(int)data.Length);
   return bytes.Length>=1024 && (bytes.StartsWith("fLaC"u8) || bytes.StartsWith("ID3"u8) || (bytes[0]==255 && (bytes[1]&224)==224));
 }
 static string Text(JsonElement obj,string key){
   if(obj.ValueKind!=JsonValueKind.Object || !obj.TryGetProperty(key,out var v))return "";
   return v.ValueKind switch {
     JsonValueKind.String=>(v.GetString()??"").Trim().ReplaceLineEndings(" "),
     JsonValueKind.Number=>v.GetRawText(),JsonValueKind.True=>"true",_=>""
   };
 }
 static bool Flag(JsonElement obj,string key)=>Text(obj,key) is "true" or "1";
 static int? Number(JsonElement obj,string key)=>int.TryParse(Text(obj,key),out int n)?n:null;
 static JsonDocument Response(byte[] raw,bool audio){
   JsonDocument doc;
   try{doc=JsonDocument.Parse(raw);}
   catch(JsonException e){throw new InvalidDataException("音源服务返回异常，请稍后重试。",e);}
   var root=doc.RootElement;
   if(Number(root,"code")==200 && root.TryGetProperty("data",out var body) && body.ValueKind==JsonValueKind.Object)return doc;
   doc.Dispose();
   if(audio)throw new NoPublicAudioException();
   throw new InvalidDataException("搜索服务暂时不可用，请稍后重试。");
 }

 internal static async Task<SearchResults> SearchAsync(string query,int page,string source,CancellationToken ct){
   using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
   timeout.CancelAfter(TimeSpan.FromSeconds(20));
   var uri=new Uri($"{Api}?action=search&source={source}&keyword={Uri.EscapeDataString(query)}&page={page+1}&limit={PageSize}");
   return Parse(await Fetch(uri,timeout.Token).ConfigureAwait(false),page,source);
 }
 internal static SearchResults Parse(byte[] raw,int page,string source="netease"){
   using var response=Response(raw,false);
   var result=response.RootElement.GetProperty("data");
   if(Flag(result,"throttled"))throw new InvalidDataException("搜索过于频繁，请稍后重试。");
   if(!result.TryGetProperty("list",out var list) || list.ValueKind!=JsonValueKind.Array)
     throw new InvalidDataException("无法读取歌曲列表，请稍后重试。");
   var rows=new List<OnlineTrack>();
   foreach(var item in list.EnumerateArray().Take(PageSize)){
     var title=Text(item,"name");
     string provider=Text(item,"source");
     if(provider!="" && provider!=source)continue;
     string id=source=="tencent"?Text(item,"songmid"):"";
     if(id=="")id=Text(item,"url_id");
     if(id=="")id=Text(item,"id");
     if(title=="" || id.Length is 0 or >64 || !id.All(char.IsAsciiLetterOrDigit))continue;
     if(source=="netease" && (!long.TryParse(id,out long n) || n<=0))continue;
     bool restricted=(Number(item,"fee")??0) is not (0 or 8) || Number(item,"status")<0;
     rows.Add(new(source,id,page*PageSize+rows.Count+1,title,Text(item,"artist"),Text(item,"album"),Number(item,"duration")??0,restricted));
   }
   int? total=Number(result,"total");
   if(total<page*PageSize+rows.Count)total=null;
   bool more=result.TryGetProperty("hasMore",out _)?Flag(result,"hasMore"):total>(page+1)*PageSize;
   return new(rows.ToArray(),total,more);
 }

 internal static Uri[] StreamLocations(JsonElement data){
   var query=Text(data,"streamQuery");
   if(query.Length==0){
     var url=Text(data,"url");
     if(Uri.TryCreate(url,UriKind.Absolute,out var direct))return [AudioLocation(new Uri(Api),direct)];
     query=url;
   }
   query=query.TrimStart('?');
   if(!query.Split('&').Contains("action=stream") || query.Contains('#'))throw new NoPublicAudioException();
   return Hosts.Select(host=>new Uri($"https://{host}/api?{query}")).ToArray();
 }

 internal static async Task<OnlineAudio> AudioAsync(OnlineTrack song,string quality,CancellationToken ct,IProgress<int>? progress=null){
   if(!song.CanPlay || quality is not ("standard" or "exhigh" or "lossless"))throw new NoPublicAudioException();
   using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
   limit.CancelAfter(TimeSpan.FromSeconds(120));
   var uri=new Uri($"{Api}?action=url&source={song.Source}&id={Uri.EscapeDataString(song.Id)}&quality={quality}");
   // Only the main API signs a query. The other nodes accept the same signed stream.
   for(int attempt=0;attempt<2;attempt++){
     using var resolve=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
     resolve.CancelAfter(TimeSpan.FromSeconds(30));
     using var doc=Response(await Fetch(uri,resolve.Token).ConfigureAwait(false),true);
     var data=doc.RootElement.GetProperty("data");
     var nodes=StreamLocations(data);
     bool expired=false;
     using var buffer=new MemoryStream();
     int node=0,failures=0;
     progress?.Report(0);
     for(int segment=0;segment<512 && failures<nodes.Length;segment++){
       limit.Token.ThrowIfCancellationRequested();
       var start=buffer.Length;
       using var transfer=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
       transfer.CancelAfter(TimeSpan.FromSeconds(25));
       try{
         if(!await ReadSegment(nodes[node],buffer,start==0?null:buffer.Capacity,progress,transfer.Token).ConfigureAwait(false)){
           failures=0;
           continue;
         }
         var bytes=buffer.Length==buffer.Capacity?buffer.GetBuffer():buffer.ToArray();
         var label=bytes.AsSpan().StartsWith("fLaC"u8)?"FLAC":Number(data,"bitrate") is int rate?$"{rate}K MP3":"MP3";
         if(Flag(data,"downgraded"))label+=" · 已降级";
         return new(song,bytes,label,Flag(data,"trial"));
       }catch(HttpRequestException ex) when(ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.Gone){
         expired=true;
         if(attempt==0)break;
       }catch(OperationCanceledException) when(!limit.IsCancellationRequested){}
       catch(Exception ex) when(ex is IOException or HttpRequestException or NoPublicAudioException){}
       buffer.SetLength(start);
       buffer.Position=start;
       failures++;
       node=(node+1)%nodes.Length;
     }
     limit.Token.ThrowIfCancellationRequested();
     if(!expired)break;
   }
   throw new InvalidDataException("音频节点没有返回完整音频，请重试或切换音质。");
 }
}
