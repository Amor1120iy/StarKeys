using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.Principal;

public partial class Studio {
 Action? decision;
 IInputElement? previousFocus;
 bool DialogOpen=>Overlay.Visibility==Visibility.Visible;
 static SolidColorBrush Ink(string hex)=>new((Color)ColorConverter.ConvertFromString(hex));
 internal void Prompt(string title,string description,string confirm="知道了",Action? apply=null,string? song=null,bool mirrorInput=false){
   if(DialogOpen)return;
   previousFocus=Keyboard.FocusedElement;
   decision=apply;
   bool removal=song!=null;
   DialogTitle.Text=title;Explanation.Text=description;ConfirmChoice.Content=confirm;
   SongName.Text=song??"";
   SongBox.Visibility=removal?Visibility.Visible:Visibility.Collapsed;
   DialogScroll.ScrollToTop();
   GithubOnce.Visibility=mirrorInput?Visibility.Visible:Visibility.Collapsed;
   MirrorBox.Visibility=mirrorInput?Visibility.Visible:Visibility.Collapsed;
   MirrorLink.Visibility=mirrorInput?Visibility.Visible:Visibility.Collapsed;
   MirrorSiteLink.NavigateUri=new Uri(MirrorChyan.ProjectUrl);
   if(mirrorInput){
     MirrorCdk.Password=dir==Updater.DataDirectory ? MirrorChyan.LoadCdk() : "";
   }else MirrorCdk.Clear();
   UpdateProgress.Visibility=Visibility.Collapsed;UpdateProgress.Value=0;
   DialogBadge.Background=Ink(removal?"#FFF0F0":"#E9F1FF");
   DialogSymbol.Stroke=ConfirmChoice.Background=Ink(removal?"#CE3E4C":"#235FED");
   DialogSymbol.Data=Geometry.Parse(removal?
     "M 2,6 H 22 M 9,6 V 3 H 15 V 6 M 5,6 L 6,20 Q 6,22 8,22 H 16 Q 18,22 18,20 L 19,6 M 10,10 V 18 M 14,10 V 18":
     "M 12,2 A 10,10 0 1 1 11.99,2 M 12,10 V 17 M 12,6 V 7");
   CancelChoice.Visibility=apply==null?Visibility.Collapsed:Visibility.Visible;
   Workspace.IsEnabled=false;Overlay.Visibility=Visibility.Visible;
   if(mirrorInput)MirrorCdk.Focus();else if(apply==null)ConfirmChoice.Focus();else CancelChoice.Focus();
 }
 void Dismiss(object sender,RoutedEventArgs e){
   try{updateJob?.Cancel();}catch(ObjectDisposedException){}
   if(sender!=ConfirmChoice)MirrorCdk.Clear();
   decision=null;Overlay.Visibility=Visibility.Collapsed;Workspace.IsEnabled=true;
   if(previousFocus!=null)Keyboard.Focus(previousFocus);
   previousFocus=null;
 }
 void Accept(object sender,RoutedEventArgs e){
   var action=decision;Dismiss(sender,e);action?.Invoke();
 }
 static readonly HashSet<string> Supported=new(StringComparer.OrdinalIgnoreCase){".wav",".mp3",".flac",".m4a",".aac",".wma",".mp4",".mid",".midi"};
 internal static string[] MusicFiles(string[] paths)=>paths.Where(p=>!string.IsNullOrWhiteSpace(p)
   && Path.IsPathFullyQualified(p) && Supported.Contains(Path.GetExtension(p)))
   .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
 internal void ImportDrop(string[] paths){
   ClearDrag();
   if(DialogOpen)return;
   if(job!=null){Say("当前任务结束后可拖入音乐");return;}
   var files=MusicFiles(paths).Where(File.Exists).ToArray();
   if(files.Length==0){Prompt("没有可导入的音乐","请拖入 MIDI、MP3、WAV、FLAC、M4A、AAC、WMA 或带音轨的 MP4 文件。");return;}
   if(files.Length!=paths.Length)Say($"已跳过 {paths.Length-files.Length} 个重复、无效或不支持的文件");
   Analyze(files);
 }
 void ClearDrag(){DropBanner.Visibility=Visibility.Collapsed;Add.Tag=job==null?null:"busy";}
 static string[] ReadFiles(DragEventArgs e){
   try{return e.Data.GetData(DataFormats.FileDrop,true) as string[]??[];}
   catch(COMException){return [];}
 }
 void DragHint(object sender,DragEventArgs e){
   var count=MusicFiles(ReadFiles(e)).Length;
   bool ready=count>0 && job==null && !DialogOpen && (e.AllowedEffects&DragDropEffects.Copy)!=0;
   e.Effects=ready?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
   Add.Tag=ready?"ready":job==null?null:"busy";
   DropHint.Text=ready?$"松开即可导入 {count} 个文件":job!=null?"当前任务结束后可导入":"请拖入音乐文件或 MP4";
   DropBanner.Visibility=DialogOpen?Visibility.Collapsed:Visibility.Visible;
 }
 void WireInput(){
   PreviewKeyDown+=(_,e)=>{
     if(!DialogOpen && Tiling && TilePage.Shortcut(e)){e.Handled=true;return;}
     if(!DialogOpen && Searching && e.Key==Key.Escape){
       e.Handled=true;
       if(Search.Busy)Search.Stop();else ShowLibrary();
       return;
     }
     if(!DialogOpen && !Search.Query.IsKeyboardFocusWithin && e.Key==Key.V && Keyboard.Modifiers==ModifierKeys.Control && job==null){
       try{if(Clipboard.ContainsFileDropList()){e.Handled=true;ImportDrop(Clipboard.GetFileDropList().Cast<string>().ToArray());}}
       catch(COMException){Say("无法读取文件列表，请重新复制音乐文件");}
     }
     if(DialogOpen && e.Key==Key.Escape){e.Handled=true;Dismiss(this,e);}};
   PreviewDragEnter+=DragHint;PreviewDragOver+=DragHint;
   PreviewDragLeave+=(_,e)=>{ClearDrag();e.Handled=true;};
   PreviewDrop+=(_,e)=>{
     var files=ReadFiles(e);e.Handled=true;
     Say($"已接收拖放 · {files.Length} 个文件");
     e.Effects=job==null&&!DialogOpen&&MusicFiles(files).Length>0?e.AllowedEffects&DragDropEffects.Copy:DragDropEffects.None;
     ClearDrag();
     if(files.Length>0 && (e.AllowedEffects&DragDropEffects.Copy)!=0)Dispatcher.BeginInvoke(()=>ImportDrop(files));
   };
 }
 // Elevated windows use the shell's file-list drop format instead of OLE.
 [DllImport("shell32.dll")] static extern void DragAcceptFiles(nint hwnd,bool allow);
 [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern uint DragQueryFile(nint drop,uint index,StringBuilder? path,uint capacity);
 [DllImport("shell32.dll")] static extern void DragFinish(nint drop);
 [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(nint hwnd,uint message,uint action,nint status);
 const int FileDropMessage=0x233;
 bool shellDrop;
 void ConfigureFileDrop(){
   using var identity=WindowsIdentity.GetCurrent();
   if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))return;
   Say("当前以管理员模式启动，建议退出后双击星奏，以便正常拖入音乐");
   DragAcceptFiles(handle,true);shellDrop=true;
   if(!ChangeWindowMessageFilterEx(handle,FileDropMessage,1,0)||!ChangeWindowMessageFilterEx(handle,0x49,1,0))
     Say("系统限制了跨权限拖放，请点击导入区选择文件");
 }
 void ShellFiles(nint drop){
   var paths=new List<string>();
   try{
     uint count=DragQueryFile(drop,uint.MaxValue,null,0);
     for(uint i=0;i<count;i++){
       uint n=DragQueryFile(drop,i,null,0);
       if(n==0||n>32767)continue;
       var buffer=new StringBuilder((int)n+1);
       if(DragQueryFile(drop,i,buffer,n+1)==n)paths.Add(buffer.ToString());
     }
   }finally{DragFinish(drop);}
   if(paths.Count>0)Dispatcher.BeginInvoke(()=>ImportDrop(paths.ToArray()));
 }
}

