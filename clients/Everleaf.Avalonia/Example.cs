using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    // Only called for a fresh preview directory. Sample content follows the same command path as user text.
    private async Task SeedAsync()
    {
        var titles = new[] { "雾港来信", "山的背面", "沿途的房间", "长夜星图", "春日手记" };
        var beginnings = new[] { "", "翻过最后一道山梁，才看见外婆说的那片白桦林。", "旅馆临着一条旧电车道。每逢下午三点，房间里的玻璃杯就开始唱歌。", "观测站的最后一盏灯熄灭时，北方的天空多了一颗星。", "早晨的第一场雨下来，院角那棵青梅开始落花。" };
        for (int k = 4; k > 0; k--)
        {
            var s = Ok(await core.CreateBookAsync(titles[k])).Editor!;
            prefs.Covers[s.DocumentId] = k;
            Ok(core.Edit(s.Token, new ReplaceText(0, 0, beginnings[k])));
        }
        var book = Ok(await core.CreateBookAsync(titles[0])).Editor!;
        prefs.LastBook = book.DocumentId;
        prefs.Covers[book.DocumentId] = 0;
        var names = new[] { "离岸", "旧照里的夏天", "失物招领", "末班渡船", "北岸以北", "十七年以后", "潮水带回的信", "守塔人", "回声", "逆流而上", "无风之夜", "天光" };
        var lines = new[] { "海上的风停了整整一夜。清晨，父亲把最后一只木箱搬上船，叫我记得回头看看。", "相纸背面写着一串铅笔字。那年夏天，所有人都以为还有时间。", "车站的失物招领处放着一串钥匙。铜牌背后刻着一行小字，北岸灯塔。", "最后一班渡船从南岸出发，船上除了林澈，再没有别的乘客。", "海图上的北岸是一条细细的蓝线。父亲常说，那条线的尽头才是家。", "电话是星期三傍晚打来的。十七年以后，他又一次听见了故乡的潮声。", Sample, "钥匙比林澈想象得沉。门开的一刻，松脂和旧书的气味一起涌了出来。", "回声比他慢了两拍。", "", "", "" };
        EditorSnapshot? seventh = null;
        string? volume = null;
        for (int i = 0; i < names.Length; i++)
        {
            if (i is 4 or 9) volume = Ok(await core.CreateVolumeAsync(book.DocumentId, i == 4 ? "第二卷　归航" : "第三卷　潮汐")).Id;
            if (i == 0) Ok(core.UpdateMetadata(book.Token, new(names[i], null, [])));
            else Ok(await core.CreateChapterAsync(book.DocumentId, names[i], volume));
            foreach (var line in lines[i].Split('\n'))
            {
                int at = Current.Content.Text.Length;
                if (at != 0) Ok(core.Edit(Current.Token, new ReplaceText(at, at, "", true)));
                at = Current.Content.Text.Length;
                if (line.Length > 0) Ok(core.Edit(Current.Token, new ReplaceText(at, at, line.TrimEnd('\r'))));
            }
            if (i < 6) Ok(await core.MarkChapterDoneAsync(Current.Token));
            if (i != 6) continue;
            prefs.Chapters[book.DocumentId] = Current.ChapterId;
            Ok(core.UpdateMetadata(Current.Token, new(names[i], "林澈阔别十七年后重返雾港。码头上，一位陌生老人交给他一封父亲留下的信，信上的日期却是明天。",
                ["渡船靠岸，熟悉的气味唤起旧日记忆。", "码头偶遇老人，收到父亲留下的信。", "发现邮戳上的日期异常，老人消失在雾里。", "废弃多年的灯塔再次亮起。"])));
            foreach (var (quote, note) in new[] { ("像一枚忘了从地图上拔掉的图钉", "保留这个比喻，和第九章那张旧海图呼应。"), ("邮戳上的日期是明天", "这里先不交代原因。下一章让守塔人说出当年的日期。") })
            {
                var start = Current.Content.Text.IndexOf(quote, StringComparison.Ordinal);
                Annotate(start, start + quote.Length, note);
            }
            Ok(await core.CreateNamedVersionAsync(book.DocumentId, "归航 · 初稿"));
            seventh = Current;
        }
        Ok(await core.FlushAsync());
        if (seventh != null)
        {
            var doc = book.DocumentId;
            ManuscriptReference Anchor(string text, ReferenceRole role = ReferenceRole.Mention)
            {
                var at = seventh.Content.Text.IndexOf(text, StringComparison.Ordinal);
                return ManuscriptReference.Capture(doc, seventh.ChapterId, seventh.Content, at, at+text.Length, role);
            }
            var character = Ok(await core.SaveCardAsync(new(EntityIds.New(),doc,CreativeKind.Character,"林澈","主角","小澈",
                "离开雾港十七年后，他带着一只旧皮箱回到故乡。父亲留给他的最后一封信，盖着明天的邮戳。",
                "不愿提起父亲，却还记得每一次塔灯明灭的含义。",null,[],[Anchor("林澈拎着那只旧皮箱，站在甲板的最前端。")])));
            var tower = Ok(await core.SaveCardAsync(new(EntityIds.New(),doc,CreativeKind.Setting,"北岸灯塔","地点","白塔",
                "雾港北岸的白色灯塔，十年前停用。","短暂熄灯后再亮起，是父亲给林澈的暗号。",null,[character.Id],[Anchor("远处的灯塔忽然亮了一下。")])));
            var target = ReadingOrder(Ok(await core.ReadOutlineAsync(doc)))[7].Id;
            Ok(await core.SaveCardAsync(new(EntityIds.New(),doc,CreativeKind.Clue,"明天的邮戳","推进中","",
                "为什么十七年前托人保管的信，会盖着明天的邮戳？","让守塔人说出当年的日期。",target,[character.Id,tower.Id],
                [Anchor("邮戳上的日期是明天",ReferenceRole.Plant),Anchor("码头上只剩下几个搬货的工人",ReferenceRole.Advance)])));
        }
        prefs.Save(prefPath);
    }

    private const string Sample = """
        渡船靠岸的时候，雾还没有散。
        林澈拎着那只旧皮箱，站在甲板的最前端。十七年了，他以为自己早已忘记这座小城的气味，直到一阵带着海盐和松脂的风迎面吹来。
        码头比记忆里小了许多。卖鱼的棚子拆了，等船的人也少了。只有那座白色的灯塔，依旧立在海岬尽头，像一枚忘了从地图上拔掉的图钉。
        “林家的孩子？”
        他转过身。一个穿着褪色蓝布衫的老人站在身后，手里攥着一封信。信封已经泛黄，四角磨得起了毛，正面却干干净净，只写了他的名字。
        “你父亲走的时候交代过，等你回来，就把这个给你。”
        林澈接过信，翻到背面。邮戳上的日期是明天。
        他抬起头，想问老人是不是弄错了。码头上只剩下几个搬货的工人，拖着生锈的平板车，从雾里走来，又走进雾里。
        远处的灯塔忽然亮了一下。
        那是父亲从前给他的暗号。小时候，每逢他放学赶不上末班船，父亲就把塔灯熄灭片刻，再重新点亮。那意思是，别怕，我看得见你。
        他把信收进大衣内袋，沿着湿漉漉的石阶往上走。走到第三十七级的时候，身后的渡船鸣了一声长笛。直到那声音被群山彻底吞没，他才想起自己忘记问一件事。
        这座灯塔，十年前就已经停用了。
        """;
}
