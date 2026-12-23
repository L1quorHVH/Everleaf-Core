using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private static readonly string[] Modules = ["人物档案", "设定库", "伏笔追踪", "写作统计"];
    private static readonly string[] ModuleIcons = ["character","setting","clue","chart"];
    private static readonly string[] ClueStates = ["构思中","已埋设","推进中","已回收","已废弃"];
    private Border? creativePage;
    private int module;
    private bool compactCreative, showCard;
    private string? cardId;
    private ImmutableArray<CreativeCard> cards = [];
    private (int Start, int End, Vector Scroll) writingPosition;
    private Button? returnToCard;
    private string cardQuery = "", categoryFilter = "全部";

    private async Task EnterCreative(int target, string? selected = null)
    {
        Ok(await core.FlushAsync());
        var next = target == 3 ? cards : Ok(await core.ReadCardsAsync(book.Id));
        if (target == 3) await LoadWriting();
        cards = next;
        if (creativePage == null)
        {
            writingPosition = (editor.SelectionStart, editor.SelectionEnd, reader.Offset);
            creativePage = Box(bg: paper);
            surface.Children.Insert(1, creativePage);
            shell.IsVisible = false;
            DismissDeletion();
            ClearReturn();
        }
        module = target; cardId = selected; showCard = selected != null;
        cardQuery = ""; categoryFilter = "全部";
        RenderCreative();
    }

    private void ClearReturn()
    {
        if (returnToCard != null) surface.Children.Remove(returnToCard);
        returnToCard = null;
    }

    private void BackFromCreative()
    {
        if (busy) return;
        if (compactCreative && showCard && module < 3) { showCard = false; RenderCreative(); }
        else LeaveCreative();
    }

    private void LeaveCreative()
    {
        if (creativePage == null) return;
        surface.Children.Remove(creativePage); creativePage = null;
        shell.IsVisible = true; editor.Focus();
        editor.SelectionStart = writingPosition.Start; editor.SelectionEnd = writingPosition.End;
        reader.Offset = writingPosition.Scroll;
    }

    private void RenderCreative()
    {
        if (creativePage == null) return;
        compactCreative = ClientSize.Width < 900;
        var top = Edge(Row("Auto,*,Auto", B(Line(8,Glyph("back",accent), T("返回写作",14,accent,true)),
            () => { if (!busy) LeaveCreative(); }, "返回写作"),
            Box(T(Current.Metadata.Title,13,muted),pad:new(16,0)), T(ShelfName,13,muted)),
            rule, new(0,0,0,1), paper, new(18,12));
        var nav = Enumerable.Range(0,4).Select(i =>
        {
            var button = B(Line(10,Glyph(ModuleIcons[i], i == module ? accent : muted),
                T(Modules[i],14,i == module ? accent : ink,i == module)), () => Run(() => EnterCreative(i)), Modules[i], true);
            button.Height = 41; button.Padding = new(12,0);
            if (i == module) button.Background = active;
            return button;
        }).ToArray();
        var content = module == 3 ? WritingReport() : CardBrowser();
        if (compactCreative)
        {
            creativePage.Child = Rows("Auto,Auto,*",top,Box(Row("*,*,*,*",nav),rail,new(8)),content);
            return;
        }
        var identity = Row("Auto,*", Cover(book.Id,40,55),Box(Stack(6,T(book.Title,17,ink,true),
            T("创作空间",13,muted)),pad:new(12,0,0,0)));
        var sidebar = Edge(Rows("Auto,*,Auto",Stack(28,Box(Logo(),pad:new(8,0)),identity),
            Scroll(Box(Stack(6,nav),pad:new(0,24))),new Image { Source=coast,Stretch=Stretch.UniformToFill,
                OpacityMask=Fade(),Height=180,Opacity=prefs.Theme=="夜航"?.55:1,IsVisible=CoverIndex(book.Id)==0 && ClientSize.Height>670 }),
            rule,new(0,0,1,0),rail,new(14,20,14,0));
        creativePage.Child = Layout("218,*","*",sidebar,Rows("Auto,*",top,content));
    }

    private Control CardBrowser()
    {
        var kind = (CreativeKind)module;
        var subset = cards.Where(c => c.Kind == kind).ToArray();
        var selected = subset.FirstOrDefault(c => c.Id == cardId) ?? subset.FirstOrDefault();
        cardId = selected?.Id;
        var detail = selected == null ? Box(Wrap("从左侧新建资料，或在正文中选中文字后右键关联。",14,muted),pad:new(32))
            : CardDetail(selected);
        if (compactCreative && showCard && selected != null) return detail;
        var list = Stack(4);
        var search = new TextBox { PlaceholderText="搜索名称或别名",Text=cardQuery,FontFamily=ui };
        var categories = subset.Select(c=>c.Category).Distinct().Prepend("全部").ToList();
        if (kind == CreativeKind.Clue) categories.AddRange(["未回收","已逾期"]);
        var filter = Options(categories,Math.Max(0,categories.IndexOf(categoryFilter)));
        filter.Width=96;
        void Refresh()
        {
            list.Children.Clear();
            foreach (var card in subset)
            {
                if (!(card.Name+" "+card.Aliases+" "+card.Description).Contains(cardQuery,StringComparison.OrdinalIgnoreCase)) continue;
                bool open = card.Category is not ("已回收" or "已废弃");
                var plan = Array.FindIndex(chapters,c=>c.Id==card.PlannedChapter);
                bool overdue = kind==CreativeKind.Clue && open && plan>=0 && plan<Index;
                if (categoryFilter!="全部" && categoryFilter!=card.Category &&
                    !(categoryFilter=="未回收" && open) && !(categoryFilter=="已逾期" && overdue)) continue;
                var title = T(card.Name,15,card.Id==cardId?accent:ink,true);
                var text = $"{card.Category}　·　{card.References.Length} 处原文"+(overdue?"　逾期":"");
                var b = B(Row("40,*",Box(Glyph(ModuleIcons[module],accent),active,new(9),20),
                    Box(Stack(5,title,T(text,12,muted)),pad:new(12,0,0,0))),()=>
                {
                    cardId=card.Id;showCard=true;RenderCreative();
                },card.Name,true);
                b.Padding=new(10,13); if(card.Id==cardId)b.Background=active;
                list.Children.Add(b);
            }
            if(list.Children.Count==0)list.Children.Add(Box(Wrap("暂无匹配的资料",13,muted),pad:new(12)));
        }
        search.TextChanged+=(_,_)=>{cardQuery=search.Text?.Trim()??"";Refresh();};
        filter.SelectionChanged+=(_,_)=>{categoryFilter=filter.SelectedItem as string??"全部";Refresh();};
        Refresh();
        var add=Primary("新建",()=>Run(()=>EditCard(NewCard(kind))));
        add.IsEnabled=!Current.IsReadOnly;
        var catalog=Edge(Rows("Auto,*",Stack(16,Row("*,Auto",T(Modules[module],19,ink,true),add),
            Row("*,Auto",Box(search,pad:new(0,0,6,0)),filter)),Scroll(Box(list,pad:new(0,16,0,0)))),
            rule,new(0,0,1,0),side,new(14,20,14,0));
        return compactCreative ? catalog : Layout("280,*","*",catalog,detail);
    }

    private Border CardDetail(CreativeCard card)
    {
        var panel=Stack(18);
        if(compactCreative)panel.Children.Add(B(Line(6,Glyph("back"),T("返回列表")),BackFromCreative,"返回列表"));
        var edit=B(Line(6,Glyph("edit"),T("编辑")),()=>Run(()=>EditCard(card)),"编辑资料");
        edit.IsEnabled=!Current.IsReadOnly;
        panel.Children.Add(Row("Auto,*,Auto",Box(Glyph(ModuleIcons[module],accent,26),active,new(18),32),
            Box(Stack(6,T(card.Category,13,accent),T(card.Name,29,ink,true,serif)),pad:new(18,0)),edit));
        void Field(string label,string value)
        {
            if(value.Length>0)panel.Children.Add(Row("88,*",T(label,14,muted),Wrap(value,15)));
        }
        panel.Children.Add(Edge(new Border(),rule,new(0,1,0,0)));
        Field("别名",card.Aliases);
        Field(new[]{"人物小传","设定描述","线索说明"}[module],card.Description);
        Field(module==0?"动机与秘密":"补充说明",card.Detail);
        var related=new WrapPanel();
        foreach(var c in cards.Where(c=>card.Links.Contains(c.Id)||c.Links.Contains(card.Id)))
        {
            var b=B(Line(6,Glyph(ModuleIcons[(int)c.Kind],accent,15),T(c.Name,13,accent)),
                ()=>Run(()=>EnterCreative((int)c.Kind,c.Id)),c.Name);
            b.Background=active;b.Margin=new(0,0,8,5);related.Children.Add(b);
        }
        if(related.Children.Count>0){panel.Children.Add(T("关联资料",15,ink,true));panel.Children.Add(related);}
        panel.Children.Add(Edge(Box(T(new[]{"出场记录","正文引用","线索进展"}[module],16,ink,true),pad:new(0,18,0,0)),rule,new(0,1,0,0)));
        void References(ReferenceRole role)
        {
            foreach(var r in card.References.Where(r=>r.Role==role))
            {
                var title=chapters.FirstOrDefault(c=>c.Id==r.ChapterId)?.Title??"原章节已变更";
                var b=B(Row("*,Auto",Stack(5,T(title,13,accent),Wrap(r.Quote,15)),Glyph("arrow",accent)),
                    ()=>Run(()=>GoToReference(card,r)),"定位原文",true);
                b.Background=side;b.Padding=new(14,10);panel.Children.Add(b);
            }
        }
        if(module==2)
        {
            foreach(var role in new[]{ReferenceRole.Plant,ReferenceRole.Advance,ReferenceRole.Resolve})
            {
                if(role==ReferenceRole.Resolve)Field("计划回收",card.PlannedChapter==null?"尚未指定":
                    chapters.FirstOrDefault(c=>c.Id==card.PlannedChapter)?.Title??"章节已移除");
                panel.Children.Add(Line(8,Glyph("beats",accent,16),T(role==ReferenceRole.Plant?"埋设":role==ReferenceRole.Advance?"推进":"实际回收",14,accent,true)));
                References(role);
            }
        }
        else References(ReferenceRole.Mention);
        panel.Children.Add(Wrap("在写作页选中原文，右键打开「创作辅助」添加关联。",13,muted));
        return Box(Scroll(Box(panel,pad:new(compactCreative?24:36,32,28,46))));
    }

    private async Task GoToReference(CreativeCard card, ManuscriptReference reference)
    {
        var blocks=Ok(await core.ReadBookBlocksAsync(book.Id));
        var position=await Task.Run(()=>
        {
            var owner=blocks.FirstOrDefault(b=>b.Id==reference.ParagraphId)?.ParentId;
            if(owner==null)return null;
            var content=new ChapterContent(blocks.Where(b=>b.ParentId==owner).OrderBy(b=>b.Order,StringComparer.Ordinal)
                .Select(ChapterParagraph.FromSnapshot).ToImmutableList());
            return reference.Resolve(book.Id,owner,content);
        });
        if(position==null){Notice("原文已变更或无法唯一定位，待重新关联。");return;}
        if(position.ChapterId!=Current.ChapterId)await OpenBook(book.Id,position.ChapterId);
        LeaveCreative();
        Locate(position.Start,position.End);
        returnToCard=B(Line(8,Glyph("back",accent),T("返回 · "+card.Name,14,accent)),()=>Run(()=>EnterCreative((int)card.Kind,card.Id)),"返回资料");
        returnToCard.Background=active;returnToCard.VerticalAlignment=VerticalAlignment.Top;
        returnToCard.Margin=new(0,68,0,0);returnToCard.MaxWidth=310;
        surface.Children.Insert(1,returnToCard);
    }
private CreativeCard NewCard(CreativeKind kind, ManuscriptReference? origin = null)
    {
        var name = origin?.Quote.Replace('\n',' ') ?? "";
        if (name.Length > 48) name = name[..(char.IsLowSurrogate(name[48]) ? 47 : 48)];
        return new(EntityIds.New(),book.Id,kind,name,kind switch {
            CreativeKind.Character=>"人物", CreativeKind.Setting=>"地点", _=>origin==null?"构思中":"已埋设"
        },"","","",null,[],origin==null?[]:[origin]);
    }

    private async Task EditCard(CreativeCard card)
    {
        var clue = card.Kind == CreativeKind.Clue;
        var person = card.Kind == CreativeKind.Character;
        var d = Dialog((card.Revision==0?"新建":"编辑")+Modules[(int)card.Kind],520,650);
        var name = new TextBox { Text=card.Name,MaxLength=120 };
        var category = new TextBox { Text=card.Category,MaxLength=64 };
        var aliases = new TextBox { Text=card.Aliases,PlaceholderText="多个别名用顿号分隔" };
        var description = new TextBox { Text=card.Description,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=100 };
        var detail = new TextBox { Text=card.Detail,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=70 };
        var status = Options(ClueStates,Math.Max(0,Array.IndexOf(ClueStates,card.Category)));
        var planned = Array.FindIndex(chapters,c=>c.Id==card.PlannedChapter);
        var plan = Options(chapters.Select(c=>c.Title).Prepend("尚未指定"),planned+1);
        var fields = Stack(9,T(person?"姓名":"名称"),name,T(clue?"状态":person?"身份":"分类"),clue?status:category);
        if(clue){fields.Children.Add(T("计划回收章"));fields.Children.Add(plan);}
        else {fields.Children.Add(T("别名"));fields.Children.Add(aliases);}
        fields.Children.Add(T(person?"人物小传":clue?"线索说明":"设定描述"));
        fields.Children.Add(description);
        fields.Children.Add(T(person?"动机与秘密":"补充说明"));fields.Children.Add(detail);
        var links = cards.Where(c=>c.Id!=card.Id).Select(c=>(Card:c,Box:new CheckBox{
            Content=c.Name,IsChecked=card.Links.Contains(c.Id),Margin=new(0,0,14,0)
        })).ToArray();
        if(links.Length>0)
        {
            fields.Children.Add(T("关联资料"));
            var panel=new WrapPanel();
            foreach(var link in links)panel.Children.Add(link.Box);
            fields.Children.Add(panel);
        }
        var error=T("",13,muted);
        bool submitting=false;
        var save=Primary("保存",async ()=>
        {
            if(submitting)return;
            var title=name.Text?.Trim()??"";
            if(title.Length==0){error.Text="请先填写名称。";name.Focus();return;}
            var updated=card with {
                Name=title,Category=clue?ClueStates[status.SelectedIndex]:string.IsNullOrWhiteSpace(category.Text)?(person?"人物":"设定"):category.Text.Trim(),
                Description=description.Text??"",Detail=detail.Text??"",Aliases=aliases.Text??"",
                PlannedChapter=clue&&plan.SelectedIndex>0?chapters[plan.SelectedIndex-1].Id:
                    planned<0?card.PlannedChapter:null,
                Links=links.Where(x=>x.Box.IsChecked==true).Select(x=>x.Card.Id).ToImmutableArray()
            };
            submitting=true;fields.IsEnabled=false;
            try
            {
                var savedCard=Ok(await core.SaveCardAsync(updated));
                pendingBackup=true;submitting=false;d.Close(savedCard);
            }
            catch(Exception ex){error.Text=ex.Message;ToolTip.SetTip(error,ex.Message);submitting=false;fields.IsEnabled=true;}
        });
        d.Closing+=(_,e)=>{if(submitting)e.Cancel=true;};
        d.Content=Box(Rows("*,Auto",Scroll(Box(fields,pad:new(0,0,10,12))),Row("*,Auto,Auto",error,B(T("取消"),()=>d.Close()),save)),pad:new(24));
        d.Opened+=(_,_)=>{name.Focus();name.SelectAll();};
        if(await d.ShowDialog<CreativeCard?>(this) is {} result)await EnterCreative((int)result.Kind,result.Id);
    }

    private void CreativeSelection(ContextMenu menu, SessionToken token)
    {
        var root = new MenuItem { Header="创作辅助" };
        int a=editor.SelectionStart,b=editor.SelectionEnd;
        void Item(string label, CreativeKind? kind, ReferenceRole role)
        {
            var action=new MenuItem { Header=label };
            action.Click+=(_,_)=>Dispatcher.UIThread.Post(()=>Run(async ()=>
            {
                if(showingShelf||creativePage!=null||Current.Token!=token||editor.SelectionStart!=a||editor.SelectionEnd!=b)return;
                var origin=ManuscriptReference.Capture(book.Id,Current.ChapterId,Current.Content,a,b,role);
                Ok(await core.FlushAsync());
                cards=Ok(await core.ReadCardsAsync(book.Id));
                if(kind.HasValue){await EditCard(NewCard(kind.Value,origin));return;}
                var matches=cards.Where(c=>role==ReferenceRole.Mention?c.Kind!=CreativeKind.Clue:c.Kind==CreativeKind.Clue).ToArray();
                if(matches.Length==0){Notice("请先创建对应的资料。");return;}
                var d=Dialog(label,440,460);
                var list=Stack(6);
                foreach(var card in matches)list.Children.Add(B(Stack(4,T(card.Name,15,ink,true),T(card.Category+"　"+card.Description,13,muted)),
                    ()=>d.Close(card),card.Name,true));
                d.Content=Box(Scroll(list),pad:new(20));
                if(await d.ShowDialog<CreativeCard?>(this) is not {} chosen)return;
                var updated=chosen with {
                    Category=role switch {ReferenceRole.Advance=>"推进中",ReferenceRole.Resolve=>"已回收",_=>chosen.Category},
                    References=chosen.References.Contains(origin)?chosen.References:chosen.References.Add(origin)
                };
                Ok(await core.SaveCardAsync(updated));pendingBackup=true;
                await EnterCreative((int)chosen.Kind,chosen.Id);
            }));
            root.Items.Add(action);
        }
        Item("新建人物",CreativeKind.Character,ReferenceRole.Mention);
        Item("新建设定",CreativeKind.Setting,ReferenceRole.Mention);
        Item("埋设伏笔",CreativeKind.Clue,ReferenceRole.Plant);
        Item("关联已有资料",null,ReferenceRole.Mention);
        Item("关联已有伏笔",null,ReferenceRole.Plant);
        Item("推进伏笔",null,ReferenceRole.Advance);
        Item("标记回收",null,ReferenceRole.Resolve);
        menu.Items.Add(root);
    }
}
