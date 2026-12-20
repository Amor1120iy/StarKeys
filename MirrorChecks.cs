using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json;
using System.Security.Cryptography;

// Self-test with a disposable library. The optional HTTP probe always uses an empty CDK.
static class MirrorChecks {
 static void Require(bool ok,string message){if(!ok)throw new Exception(message);}
 internal static void Run(){
   var log=new List<string>();
   try{
     var tmp=Directory.CreateTempSubdirectory("StarKeys-mirror-");
     string cdk=Path.Combine(tmp.FullName,"test.cdk");
     const string sample="example+&/?";
     var request=MirrorChyan.BuildApiUri(sample);
     Require(request.Host=="mirrorchyan.com" && request.AbsolutePath=="/api/resources/StarKeys/latest" &&
       request.Query.Contains("current_version=&os=win&arch=x64&channel=stable") &&
       request.Query.Contains("cdk="+Uri.EscapeDataString(sample)) && MirrorChyan.BuildApiUri("").Query.EndsWith("cdk="),"request");
     var empty=MirrorChyan.Parse("""{"code":0,"data":{"version_name":"v1.11.0","arch":"amd64","os":"windows","channel":"stable"}}""");
     Require(empty.Ok && !empty.HasDownload && empty.Latest==new Version(1,11,0,0),"anonymous metadata");
     const string link="https://mirrorchyan.com/api/download/test";
     string digest=new string('e',64);
     MirrorCheckResult Parse(string url,string sha,long size=25,string type="full")=>MirrorChyan.Parse(
       JsonSerializer.Serialize(new{code=0,data=new{version_name="v1.13.0",url,sha256=sha,filesize=size,update_type=type}}));
     Require(Parse(link,digest).HasDownload && !Parse(link,"").HasDownload && !Parse(link,"bad").HasDownload,"digest");
     Require(!Parse(link,digest,0).HasDownload && !Parse(link,digest,Updater.MaxPackageBytes+1).HasDownload,"size");
     foreach(string bad in new[]{"http://mirrorchyan.com/a","https://mirrorchyan.com.example.org/file","https://user@mirrorchyan.com/a"})
       Require(!Parse(bad,digest).HasDownload,"untrusted URL");
     try{Parse(link,digest,25,"incremental");throw new Exception("unexpected incremental");}catch(UpdateException){}
     foreach(int code in new[]{7001,7002,7003,7004,7005,8009,8001,9999}){
       var error=MirrorChyan.Parse(JsonSerializer.Serialize(new{code,msg=sample}));
       Require(!error.Ok && !error.Message.Contains(sample) && error.IsCdkIssue==(code<8000 || code==8009),"error "+code);
     }
     log.Add("Version, query, CDK errors, full archive, HTTPS and digest checks OK");
     int githubCalls=0,mirrorCalls=0;
     string? submitted=null;
     MirrorCheckResult? response=empty;
     var ui=new Studio(tmp.FullName){
       QueryGithub=(version,ct)=>{
         githubCalls++;
         return Task.FromResult(new UpdateCheckResult(version,version,"v1.12.0","","","",null));
       },
       QueryMirror=(key,ct)=>{
         submitted=key;
         mirrorCalls++;
         return Task.FromResult(response??throw new UpdateException("连接 Mirror酱 超时"));
       }
     };
     var view=(FrameworkElement)ui.Content;
     void Render(string name,int width,int height){
       var sz=new Size(width,height);
       ui.Measure(sz);ui.Arrange(new Rect(sz));ui.UpdateLayout();
       view.Measure(sz);view.Arrange(new Rect(sz));view.UpdateLayout();
       var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
       bmp.Render(view);
       var png=new PngBitmapEncoder();
       png.Frames.Add(BitmapFrame.Create(bmp));
       using var file=File.Create(name+".png");
       png.Save(file);
     }
     void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
     Render("sidebar",1160,754);
     Click(ui.MirrorCdkNav);
     Require(ui.MirrorSiteLink.NavigateUri.AbsoluteUri==MirrorChyan.ProjectUrl && ui.MirrorCdk.Password=="","mirror page");
     Render("mirror",1160,754);
     Render("mirror-small",1044,670);
     ui.MirrorCdk.Password=sample;
     Click(ui.CancelChoice);
     Require(ui.MirrorCdk.Password.Length==0 && ui.Workspace.IsEnabled,"cancel");
     ui.Prompt("测试","检查普通对话框");
     Require(ui.MirrorLink.Visibility==Visibility.Collapsed,"dialog reset");
     log.Add("WPF settings, project URL, password clearing, dialog reset OK");
     Click(ui.ConfirmChoice);
     void Probe(MirrorCheckResult? result,string key,string expected){
       int before=mirrorCalls;
       response=result;
       Click(ui.MirrorCdkNav);
       if(key.Length==0)Click(ui.ClearMirrorKey);
       else ui.MirrorCdk.Password=key;
       Click(ui.ConfirmChoice);
       Require(ui.Workspace.IsEnabled && ui.MirrorCdk.Password.Length==0 && mirrorCalls==before && githubCalls==0,"save without network");
       Require(MirrorChyan.LoadCdk(Path.Combine(tmp.FullName,"mirrorchyan.cdk"))==key,"saved key");
       Click(ui.MirrorNav);
       Require(ui.MirrorBox.Visibility==Visibility.Collapsed,"one-click check without settings");
       Require(githubCalls==0 && mirrorCalls==before+1 && submitted==key,"mirror channel isolation");
       Require(ui.Explanation.Text.Contains(expected) && !ui.Explanation.Text.Contains("GitHub"),"Mirror result: "+ui.Explanation.Text);
       if(before==0)Render("mirror-result",1160,754);
       if(ui.ConfirmChoice.Content is "修改 CDK" or "填写 CDK"){
         Click(ui.ConfirmChoice);
         Require(ui.MirrorBox.Visibility==Visibility.Visible && mirrorCalls==before+1,"edit key from result");
       }
       if(ui.CancelChoice.Visibility==Visibility.Visible)Click(ui.CancelChoice);else Click(ui.ConfirmChoice);
     }
     Probe(empty,sample,"Mirror酱 暂无");
     Probe(empty with{Latest=Updater.Current},"","最新正式版");
     Probe(Parse(link,digest),"","填写有效 CDK");
     Probe(Parse(link,""),sample,"完整包");
     Probe(MirrorChyan.Parse("""{"code":7002}"""),sample,"CDK 错误");
     Probe(MirrorChyan.Parse("""{"code":8001}"""),sample,"暂无可用");
     Probe(null,sample,"超时");
     Probe(Parse(link,digest),sample,"由 Mirror酱 提供下载");
     int beforeGit=mirrorCalls;
     Click(ui.UpdateNav);
     Require(mirrorCalls==beforeGit && githubCalls==1 && ui.Explanation.Text.Contains("GitHub"),"GitHub isolation");
     Click(ui.ConfirmChoice);
     log.Add($"Save and clear offline, direct update buttons passed: {mirrorCalls} Mirror checks without GitHub, {githubCalls} independent GitHub check with saved test CDK.");
     MirrorChyan.SaveCdk(sample,cdk);
     Require(MirrorChyan.LoadCdk(cdk)==sample && !File.ReadAllText(cdk).Contains(sample),"CDK encryption");
     MirrorChyan.SaveCdk("",cdk);
     Require(!File.Exists(cdk),"CDK removal");
     log.Add("Windows DPAPI round-trip OK");
     if(Environment.GetEnvironmentVariable("STARKEYS_CHECK_MIRROR_API")=="1"){
       var live=MirrorChyan.CheckAsync("",default).GetAwaiter().GetResult();
       Require(live.Ok && !live.HasDownload,"anonymous query "+live.Code);
       log.Add("MirrorChyan StarKeys stable · "+live.VersionName);
     }
     var path=Path.GetFullPath("test-package.zip");
     if(File.Exists(path)){
       var bytes=File.ReadAllBytes(path);
       var info=new UpdateInfo(Updater.Current,"v"+Updater.CurrentText,"","","","test-package.zip",bytes.Length,link,
         Convert.ToHexString(SHA256.HashData(bytes)),MirrorChyan.SourceName);
       foreach(var hash in new string?[]{null,digest}){
         try{Updater.StagePackageAsync(info with{Sha256=hash},path,tmp.FullName,null,default).GetAwaiter().GetResult();throw new Exception("accepted bad digest");}
         catch(UpdateException){}
       }
       var result=Updater.StagePackageAsync(info,path,tmp.FullName,null,default).GetAwaiter().GetResult();
       Require(File.Exists(result.ExecutablePath),"staging");
       log.Add("Missing and bad hashes refused, real ZIP, digest, unpack and executable version OK");
     }
     log.Add("PASS");
   }catch(Exception e){log.Add(e.ToString());Environment.ExitCode=1;}
   File.WriteAllLines("mirror-checks.log",log);
 }
}
