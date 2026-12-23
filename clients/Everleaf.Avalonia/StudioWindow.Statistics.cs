using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private ImmutableArray<DailyWriting> writing = [];
    private bool allBooks;
    private ImmutableArray<(string Title, long Words)> wordSummary = [];
    private ImmutableArray<ShelfBook> statisticsBooks = [];
    private int period = 3;
    private DateOnly startDay, endDay, selectedDay;
    private static DateOnly LocalDay => DateOnly.FromDateTime(DateTime.Today);
    private static string Signed(long n) => n.ToString("+#,0;-#,0;0");
    private static int Weekday(DateOnly d) => ((int)d.DayOfWeek + 6) % 7;

    private async Task LoadWriting()
    {
        if (creativePage == null || module != 3)
        {
            statisticsBooks = Ok(await core.ReadShelfAsync()).Books;
            var counts = Ok(await core.ReadChapterCountsAsync(book.Id));
            wordSummary = chapters.Select(ch => (EntryTitle(ch), counts.GetValueOrDefault(ch.Id))).ToImmutableArray();
        }
        var end = period == 4 ? endDay : LocalDay;
        var start = period switch
        {
            0 => end, 1 => end.AddDays(-Weekday(end)), 2 => end.AddDays(-29), 3 => end.AddDays(-364), _ => startDay
        };
        writing = Ok(await core.ReadWritingAsync(null,start,end));
        startDay = start; endDay = end;
        if (selectedDay < start || selectedDay > end) selectedDay = end;
    }

    private async Task ChangePeriod(int next)
    {
        if(next<0 || next>4)return;
        var previous=(period,startDay,endDay);
        if(next==4)
        {
            var d=Dialog("自选日期",460,270);
            var from=new CalendarDatePicker { SelectedDate=startDay.ToDateTime(TimeOnly.MinValue),DisplayDateEnd=DateTime.Today };
            var to=new CalendarDatePicker { SelectedDate=endDay.ToDateTime(TimeOnly.MinValue),DisplayDateEnd=DateTime.Today };
            var hint=T("最多选择连续 366 天",13,muted);
            d.Content=Box(Stack(15,Row("80,*",T("开始"),from),Row("80,*",T("结束"),to),hint,Actions(d,"确定",()=>
            {
                if(from.SelectedDate is not {} a || to.SelectedDate is not {} b || b<a || b>DateTime.Today || (b-a).Days>365)
                { hint.Text="请选择截至今天、先后有序的 1 至 366 天。";return; }
                startDay=DateOnly.FromDateTime(a);endDay=DateOnly.FromDateTime(b);d.Close(true);
            })),pad:new(24));
            if(!await d.ShowDialog<bool>(this)){RenderCreative();return;}
        }
        period=next;
        try { await LoadWriting(); }
        catch { (period,startDay,endDay)=previous;throw; }
        finally { RenderCreative(); }
    }

    private Control WritingReport()
    {
        var rows=writing.Where(x=>allBooks || x.DocumentId==book.Id).ToLookup(x=>x.Date);
        var sums=rows.ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Net));
        var days=Enumerable.Range(0,endDay.DayNumber-startDay.DayNumber+1).Select(i=>startDay.AddDays(i)).ToArray();
        var scope=Options([book.Title,ShelfName+" · 全部作品"],allBooks?1:0);
        scope.Width=compactCreative?136:176;
        scope.SelectionChanged+=(_,_)=>{allBooks=scope.SelectedIndex==1;RenderCreative();};
        var range=Options(["今日","本周","近 30 天","近一年","自选日期"],period);
        range.Width=124;
        range.SelectionChanged+=(_,_)=>Run(()=>ChangePeriod(range.SelectedIndex));
        var selectors=Line(10,scope,range);
        if(period==4)selectors.Children.Add(I("edit","调整日期",()=>Run(()=>ChangePeriod(4))));
        var title=Row("*,Auto",T("写作统计",compactCreative?24:31,ink,true,serif),selectors);
        var total=sums.Values.Sum();
        int streak=days.Reverse().TakeWhile(sums.ContainsKey).Count();
        Control Metric(string label,string value,bool first=false)=>Stack(7,T(label,13,muted),
            T(value,compactCreative?21:28,first?accent:ink,true,Roman));
        var metrics=Row("*,*,*,*",Metric("区间净增",sums.Count==0?"—":Signed(total),true),
            Metric("创作天数",sums.Count.ToString()),Metric("期末连续天数",streak.ToString()),
            Metric("创作日均净增",sums.Count==0?"—":Signed((long)Math.Round((double)total/sums.Count))));
        var bars=prefs.UseWritingBars;
        var losses=prefs.ShowNetLoss;
        var toggle=new ToggleSwitch { IsChecked=losses,OnContent="显示净减",OffContent="显示净减",FontFamily=ui,FontSize=13 };
        Avalonia.Automation.AutomationProperties.SetName(toggle,"显示净减");
        ToolTip.SetTip(toggle,"仅控制图表标记，合计和明细保留真实净增。");
        toggle.IsCheckedChanged+=(_,_)=>Run(()=>
        {
            prefs.ShowNetLoss=toggle.IsChecked==true;RenderCreative();prefs.Save(prefPath);return Task.CompletedTask;
        });
        Button View(string label,bool useBars)
        {
            var b=B(T(label,13,bars==useBars?accent:ink,bars==useBars),()=>Run(()=>
            {
                prefs.UseWritingBars=useBars;RenderCreative();prefs.Save(prefPath);return Task.CompletedTask;
            }),label);
            if(bars==useBars)b.Background=active;
            return b;
        }
        var tools=Row("*,Auto",Line(8,Glyph("chart",accent),T("每日净增",15,ink,true)),
            Line(10,toggle,Box(Line(2,View("热力图",false),View("柱状图",true)),rail,new(3),8)));
        var details=Stack(12);
        var night=prefs.Theme=="夜航";
        var tones=(night?new[]{"#355e4c","#468867","#70b88e","#afe1b9"}:new[]{"#cbe4cf","#8bc3a2","#439675","#19624f"}).Select(Brush).ToArray();
        var lossColor=Brush("#e8baa3");
        IBrush Tone(long? net)=>net switch
        {
            null=>hover, <0=>losses?lossColor:hover, 0=>paper, <500=>tones[0], <1000=>tones[1], <2000=>tones[2], _=>tones[3]
        };
        Border Square(long? net)
        {
            var mark=net==0?T("·",12,muted,true):net<0&&losses?T("−",11,Brush("#833f24"),true):null;
            if(mark!=null)mark.HorizontalAlignment=HorizontalAlignment.Center;
            var tile=Box(mark,Tone(net),radius:3);
            tile.Width=tile.Height=14;
            if(net==0){tile.BorderBrush=muted;tile.BorderThickness=new(1);}
            return tile;
        }
        var legend=new WrapPanel();
        foreach(var (value,label) in new (long?,string)[]{(null,"无记录"),(0,"修订 0"),(-1,"净减"),(1,"1–499"),(500,"500–999"),(1000,"1,000–1,999"),(2000,"≥2,000")})
        {
            if(value<0 && !losses)continue;
            var item=Line(6,Square(value),T(label,12,muted));item.Margin=new(0,4,18,4);legend.Children.Add(item);
        }
        var grid=new Canvas();
        var cells=new Dictionary<DateOnly,Button>();
        var strip=new ScrollViewer { Content=grid,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled };
        void SelectDay(DateOnly date,bool keyboard=false)
        {
            if(!cells.TryGetValue(date,out var target))return;
            if(cells.TryGetValue(selectedDay,out var old)){old.BorderBrush=Brushes.Transparent;old.IsTabStop=false;}
            selectedDay=date;
            target.BorderBrush=ink;target.IsTabStop=true;
            if(keyboard)target.Focus();
            double x=Canvas.GetLeft(target);
            if(x<strip.Offset.X || x+target.Width>strip.Offset.X+strip.Viewport.Width)
                strip.Offset=new(Math.Max(0,x-strip.Viewport.Width/2),0);
            details.Children.Clear();
            var prev=I("back","前一天",()=>SelectDay(date.AddDays(-1)));prev.IsEnabled=date>startDay;
            var next=I("arrow","后一天",()=>SelectDay(date.AddDays(1)));next.IsEnabled=date<endDay;
            details.Children.Add(Row("*,Auto",T($"{date:yyyy-MM-dd}　周{"一二三四五六日"[Weekday(date)]}",16,ink,true),Line(6,prev,next)));
            if(!sums.TryGetValue(date,out var n)){details.Children.Add(T("当天没有创作记录。",14,muted));return;}
            details.Children.Add(Line(20,T($"净增 {Signed(n)} 字",16,accent,true),T("输入、粘贴和时长未记录",13,muted)));
            foreach(var r in rows[date])details.Children.Add(Edge(Row("*,Auto",T(r.Title),T(Signed(r.Net)+" 字",14,accent)),rule,new(0,1,0,0),pad:new(0,12)));
        }
        int first=Weekday(startDay), weeks=(first+days.Length+6)/7;
        const int pitch=19,baselineHeight=162;
        double max=Math.Max(1000,sums.Values.DefaultIfEmpty().Max());
        double min=losses?Math.Min(-500,sums.Values.DefaultIfEmpty().Min()):0;
        double scale=baselineHeight/(max-min),zero=max*scale;
        int stride=days.Length<=31?28:17;
        grid.Width=bars?stride*days.Length:weeks*pitch+20;
        grid.Height=bars?200:163;
        var axis=new Canvas { Width=bars?62:36,Height=grid.Height };
        static void At(Canvas canvas,Control c,double x,double y)
        {
            Canvas.SetLeft(c,x);Canvas.SetTop(c,y);canvas.Children.Add(c);
        }
        if(!bars)for(int i=0;i<7;i++)At(axis,T("周"+"一二三四五六日"[i],11,muted),0,25+i*pitch);
        else
        {
            At(grid,new Border { Background=muted,Width=grid.Width,Height=1 },0,8+zero);
            At(axis,T(max.ToString("N0"),11,muted),0,0);
            At(axis,T("0",11,muted),0,zero);
            if(min<0 && baselineHeight-zero>15)At(axis,T(min.ToString("N0"),11,muted),0,baselineHeight);
        }
        int month=-1;
        for(int i=0;i<days.Length;i++)
        {
            var day=days[i];
            long? net=sums.TryGetValue(day,out var value)?value:null;
            string label=$"{day:yyyy-MM-dd}　"+(net==null?"无记录":$"净增 {Signed(net.Value)} 字");
            int x=bars?stride*i:(i+first)/7*pitch;
            Control tile;
            if(bars)
            {
                var column=new Canvas{Width=stride-2,Height=baselineHeight+12};
                if(net.HasValue && (net>=0 || losses))
                {
                    var h=Math.Max(2,Math.Abs(net.Value)*scale);
                    At(column,new Border { Height=h,Width=stride-6,Background=net==0?muted:Tone(net),CornerRadius=new(2) },
                        2,6+zero-(net>0?h:0));
                }
                tile=column;
                if(i%5==0)At(grid,T(day.ToString("MM/dd"),11,muted),x,180);
            }
            else
            {
                tile=Square(net);
                if(day.Month!=month&&(i==0||Weekday(day)==0))
                {
                    if(i>0 || days.Length<=7-first || days[7-first].Month==day.Month)At(grid,T(day.Month+"月",11,muted),x,0);
                    month=day.Month;
                }
            }
            var cell=B(tile,()=>SelectDay(day),label);
            cell.Background=Brushes.Transparent;
            cell.Width=bars?stride:18;cell.MinHeight=0;cell.Height=bars?baselineHeight+16:18;
            cell.Padding=new(0);cell.CornerRadius=new(4);cell.BorderThickness=new(1);cell.BorderBrush=Brushes.Transparent;
            cell.IsTabStop=false;
            cell.KeyDown+=(_,e)=>
            {
                int step=e.Key switch {Key.Left=>bars?-1:-7,Key.Right=>bars?1:7,Key.Up=>-1,Key.Down=>1,_=>0};
                if(step==0)return;
                e.Handled=true;
                SelectDay(days[Math.Clamp(day.DayNumber-startDay.DayNumber+step,0,days.Length-1)],true);
            };
            At(grid,cell,x,bars?0:24+Weekday(day)*pitch);
            cells[day]=cell;
        }
        SelectDay(selectedDay);
        strip.Loaded+=(_,_)=>{
            if(cells.TryGetValue(selectedDay,out var current))strip.Offset=new(Math.Max(0,Canvas.GetLeft(current)-strip.Viewport.Width+28),0);
        };
        var overview=Stack(9);
        var summary=allBooks?statisticsBooks.Select(b=>(b.Title,b.Words)).ToImmutableArray():wordSummary;
        var expanded=false;
        var expand=B(T($"{(allBooks?"作品":"分章")}概览　·　共 {summary.Sum(s=>s.Words):N0} 字　⌄",14,accent),()=>
        {
            expanded=!expanded;
            overview.Children.Clear();
            if(expanded)foreach(var item in summary)
                overview.Children.Add(Row("*,Auto",T(item.Title),T($"{item.Words:N0} 字",13,muted)));
        },"展开或收起字数概览");
        expand.HorizontalAlignment=HorizontalAlignment.Left;
        var page=Stack(21,title,Line(10,T($"{startDay:yyyy-MM-dd}　至　{endDay:yyyy-MM-dd}",13,muted),
                T(example?"示例书架":"按本地日期统计",13,muted)),
            Edge(metrics,rule,new(0,1,0,1),pad:new(0,21)),tools,Row("Auto,*",axis,strip),legend,
            Edge(details,rule,new(0,1,0,0),pad:new(0,18,0,0)),
            Stack(8,expand,overview),Wrap("创作日均按有记录的天数计算。仅有整书记录的日期不推算分章明细。",12,muted));
        return Scroll(Box(page,pad:new(compactCreative?22:38,30,24,48)));
    }
}
