using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static System.Math;

public sealed class TileStrip : FrameworkElement {
    internal TilePlan? Plan;
    internal int Slot, Lane;
    internal double LeftSlot, Playhead=-1, Cell=56;
    internal const double MarginX=58;
    internal double View => Max(2, (ActualWidth-MarginX-6)*2/Cell);
    internal double MapHeight => ActualHeight<173 ? 0 : Min(65,ActualHeight*.26);
    internal double MapTop => ActualHeight-MapHeight;
    double Available => MapTop-37-(MapHeight==0?0:10);
    internal double LaneHeight => Min(80,Available/(Plan?.Config.Dual==true ? 2 : 1));
    internal double Top => 34+Max(0,(Available-LaneHeight*(Plan?.Config.Dual==true?2:1))/2);
    internal int MapSlot(double x) => (int)Clamp((x-MarginX)/(View*Cell*.5)*(Plan?.Length??0),0,Tiles.Limit);
    DrawingGroup? overview;
    TilePlan? previousPlan;
    Size lastSize;

    internal (int slot,int lane) Pick(Point p) {
        var plan=Plan!;
        int lane=plan.Config.Dual && p.Y>=Top+LaneHeight ? 1 : 0;
        double slot=Max(0,(p.X-MarginX)*2/Cell+LeftSlot);
        foreach(var t in plan.Bricks)
            if(t.Lane==lane && slot>=t.Slot && slot<t.Slot+2) return(t.Slot,lane);
        return (Min(Tiles.Limit,(int)Floor(slot/plan.Config.Step)*plan.Config.Step),lane);
    }

    protected override void OnRender(DrawingContext dc) {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        if(Plan==null || ActualHeight<66 || ActualWidth<90)return;
        TileArt.Row(dc,Plan,MarginX,Top,LeftSlot,View,Cell,LaneHeight,Slot,Lane,Playhead);
        if(MapHeight>0 && Plan.Length>0){
            double width=ActualWidth-MarginX-6;
            if(previousPlan!=Plan || lastSize!=RenderSize){
                previousPlan=Plan;
                lastSize=RenderSize;
                overview=new DrawingGroup();
                using(var layer=overview.Open())TileArt.Map(layer,Plan,MarginX,MapTop,width,MapHeight);
                overview.Freeze();
            }
            dc.DrawDrawing(overview);
            TileArt.Viewport(dc,Plan.Length,MarginX,MapTop,width,MapHeight,LeftSlot,View,Playhead);
        }
    }
}

static class TileArt {
    static Brush ColorBrush(string code){
        var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(code));b.Freeze();return b;
    }
    internal static readonly Brush[] Fill=Tiles.Colors.Select(ColorBrush).ToArray();
    static readonly Brush ink=ColorBrush("#1B3054"), muted=ColorBrush("#62789E"),accent=ColorBrush("#375FE6"),
        paper=ColorBrush("#F5F8FF"),stripe=ColorBrush("#EAF0FC"), line=ColorBrush("#CFDAEE");
    static readonly Typeface normal=new("Microsoft YaHei UI");
    static readonly Typeface bold=new(new FontFamily("Microsoft YaHei UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);

    internal static void Map(DrawingContext dc,TilePlan plan,double x,double y,double w,double h) {
        Text(dc,"全曲",x-30,y+h/2,13,muted,true);
        dc.DrawRoundedRectangle(paper,null,new Rect(x,y,w,h),7,7);
        double height=(h-10)/8;
        foreach(var b in plan.Bricks){
            double left=x+w*b.Slot/plan.Length;
            double length=Min(x+w-left,Max(2,2*w/plan.Length-1));
            dc.DrawRoundedRectangle(Fill[b.Key],null,new Rect(left,y+5+height*(7-b.Key),length,height*.92),1,1);
        }
    }
    static readonly Brush window=ColorBrush("#20385AFF");
    internal static void Viewport(DrawingContext dc,int length,double x,double y,double w,double h,double first,double span,double head) {
        double size=Clamp(w*span/length,12,w);
        double left=Min(x+w-size,x+w*first/length);
        dc.DrawRoundedRectangle(window,new Pen(accent,1.5),new Rect(left,y+1,size,h-2),4,4);
        if(head>=0){
            double p=x+w*head/length;
            dc.DrawLine(new Pen(accent,2),new Point(p,y),new Point(p,y+h));
        }
    }

    static void Text(DrawingContext dc,string text,double x,double y,double size,Brush color,bool strong=false,bool center=true,double max=0) {
        var ft=new FormattedText(text,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,strong?bold:normal,size,color,1);
        if(max>0){ft.MaxTextWidth=max;ft.MaxLineCount=1;ft.Trimming=TextTrimming.CharacterEllipsis;}
        dc.DrawText(ft,new Point(x-(center?ft.Width/2:0),y-ft.Height/2));
    }

    // The live editor and the exported plan share coordinates and colours.
    internal static void Row(DrawingContext dc,TilePlan plan,double x,double y,double first,double span,double cell,double h,
        int selected=-1,int lane=0,double play=-1) {
        double X(double s)=>x+(s-first)*cell/2;
        int lanes=plan.Config.Dual?2:1;
        double width=cell*span/2;
        for(int k=0;k<lanes;k++)Text(dc,k==0?"主排":"副排",x-30,y+h*(k+.5),13,muted,true);
        dc.PushClip(new RectangleGeometry(new Rect(x-1,y-33,width+2,h*lanes+36)));
        var stroke=new Pen(line,1);
        for(int k=0;k<lanes;k++)
            dc.DrawRoundedRectangle(paper,null,new Rect(x,y+h*k,width,h-2),7,7);
        int step=plan.Config.Step;
        for(int s=Max(0,(int)Floor(first)-2);s<=first+span;s++){
            if(s%step!=0)continue;
            double p=X(s);
            if(s%2==0) {
                if(s%4==0)for(int k=0;k<lanes;k++)dc.DrawRectangle(stripe,null,new Rect(p,y+h*k,cell,h-2));
                dc.DrawLine(stroke,new Point(p,y-6),new Point(p,y+h*lanes-2));
                if(p<=x+width-22)Text(dc,Tiles.Pos(s),p+3,y-18,12,muted,false,false);
            }else{
                dc.DrawLine(stroke,new Point(p,y-5),new Point(p,y));
                for(int k=0;k<lanes;k++)dc.DrawEllipse(line,null,new Point(p,y+h*(k+.5)),1.8,1.8);
            }
        }
        foreach(var item in plan.Bricks) {
            if(item.Slot<first-2) continue;
            if(item.Slot>=first+span)break;
            double p=X(item.Slot), cy=y+h*item.Lane;
            var area=new Rect(p+2,cy+3,cell-4,h-8);
            dc.DrawRoundedRectangle(Fill[item.Key],null,area,7,7);
            if(h>=52 && cell>=42) {
                Text(dc,Tiles.Labels[item.Key],p+cell/2,cy+h*.33,Min(18,cell*.34),ink,true);
                Text(dc,Tiles.Names[item.Key],p+cell/2,cy+h*.69,12,ink);
            } else Text(dc,Tiles.Labels[item.Key],p+cell/2,cy+h*.5-1,Min(16,cell*.38),ink,true);
        }
        if(selected>=0 && selected+2>=first && selected<first+span){
            double left=X(selected),top=y+h*lane;
            dc.DrawRoundedRectangle(null,new Pen(accent,2.5),new Rect(left+1.3,top+1.3,cell-2.6,h-4.6),8,8);
            if(plan.At(selected,lane)==null)Text(dc,"+",left+cell*.5,top+h*.5,21,accent);
        }
        if(play>=first && play<=first+span){
            double p=X(play);
            dc.DrawLine(new Pen(accent,3),new Point(p,y-6),new Point(p,y+h*lanes-1));
            dc.DrawEllipse(accent,null,new Point(p,y-5),5,5);
        }
        dc.Pop();
    }

    internal static string ListText(TilePlan plan) {
        var sb=new StringBuilder();
        sb.AppendLine($"星奏  ·  {plan.Source.Name}").AppendLine(plan.Tuning).AppendLine(plan.Stats);
        sb.AppendLine("从 0 格起，坐标为砖的左边缘。两砖之间的空地不铺砖。");
        sb.AppendLine(string.Join("   ",Tiles.Names.Select((s,i)=>$"{s} × {plan.Count(i)}")));
        sb.AppendLine("位置（格）\t主排\t副排\t到达（秒）");
        foreach(var group in plan.Bricks.GroupBy(b=>b.Slot)){
            string Label(int lane)=>group.Where(b=>b.Lane==lane).Select(b=>Tiles.Names[b.Key]).FirstOrDefault()??"—";
            sb.AppendLine($"{Tiles.Pos(group.Key)}\t{Label(0)}\t{Label(1)}\t{group.Key/(plan.Config.Speed*2):0.00}");
        }
        return sb.ToString();
    }

    internal const int PageRows=14;
    // Wrap before a brick that would straddle two rows. With staggered twin lanes there
    // may be no common cut, so include any crossing event on its starting row only.
    internal static int[] Rows(TilePlan plan) {
        var occupied=plan.Bricks.Select(b=>b.Slot).ToHashSet();
        var rows=new List<int>{0};
        while(rows[^1]<plan.Length){
            int next=Min(plan.Length,rows[^1]+48);
            while(next>rows[^1]+36 && occupied.Contains(next-1))next--;
            rows.Add(next);
        }
        return rows.ToArray();
    }

    internal static void SavePage(TilePlan plan,int[] rows,int page,int count,string file) {
        const int width=1450;
        int start=page*PageRows, end=Min(rows.Length-1,start+PageRows);
        int gap=plan.Config.Dual?166:111;
        int height=268+gap*(end-start);
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()){
            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,width,height));
            Text(dc,"星奏   /   音乐地砖",42,43,22,accent,true,false);
            Text(dc,plan.Source.Name,270,43,27,ink,true,false,800);
            Text(dc,$"第 {page+1} / {count} 页",1345,44,18,muted,true);
            Text(dc,plan.Tuning+"     ·     "+plan.Stats,42,93,19,ink,false,false);
            for(int k=0;k<8;k++){
                int x=42+172*k;
                dc.DrawRoundedRectangle(Fill[k],null,new Rect(x,129,154,49),9,9);
                Text(dc,$"{Tiles.Labels[k]}   {Tiles.Names[k]}  × {plan.Count(k)}",x+77,153,16,ink,true);
            }
            for(int i=start;i<end;i++){
                int from=rows[i], to=rows[i+1];
                double y=230+gap*(i-start);
                var pagePlan=plan with {Bricks=plan.Bricks.Where(t=>t.Slot>=from && t.Slot<to).ToArray()};
                bool spill=pagePlan.Length>to;
                Row(dc,pagePlan,96,y,from,to-from+(spill?1:0),53,55);
                if(from%2==1)Text(dc,Tiles.Pos(from),65,y-18,12,accent,true);
            }
            Text(dc,"从 0 格起，按左边缘读坐标。"+(plan.Config.Half?"小刻度为半格，":"")+"每砖宽 1 格。各行从左往右连续铺设，留白处不放砖。"+
                (plan.Config.Dual?"双排沿接缝行走。":""),42,height-36,17,muted,false,false);
        }
        var bitmap=new RenderTargetBitmap(width*2,height*2,192,192,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write);
        encoder.Save(stream);
    }
}
