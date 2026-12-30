using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Moqi
{
    sealed class GrammarIssue
    {
        internal string Category, Reason, Original, Replacement, Context, Key;
        internal string Evidence;
        internal int EvidenceStart;
        internal int Position;
    }

    // Each rule identifies the smallest editable span. The rest of the match
    // provides context only and retains its own fonts, comments and hyperlinks.
    static class ChineseGrammar
    {
        sealed class Rule
        {
            internal string Category, Reason, Replacement;
            internal Regex Pattern;
            internal Rule(string category, string pattern, string replacement, string reason)
            {
                Category = category;
                Reason = reason;
                Replacement = replacement;
                Pattern = new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
            }
        }

        const string Clause = @"[^，,。！？!?；;：:\n\uFFFC]{1,46}?[，,]\s*";
        const string Beginning = @"(?:^|(?<=[。！？!?；;\n]))[ \t“「]*";
        const string Number = @"[零〇一二三四五六七八九十百千万亿两几\d]+(?:[.点][零一二三四五六七八九\d]+)?(?:万|亿)?(?:%|％|个百分点|小时|分钟|公里|千米|公斤|万元|美元|人民币|人次|个月|个|名|位|人|元|天|年|月|周|次|件|份|本|台|家|吨|米|岁|页|倍|种|项|条|套|张|间|辆|只|所|场|部)?";
        const string Pronoun = @"(?:我们|他们|她们|大家|学生们|同学们|人们|我|他|她|你)";
        const string Subject = @"(?:我们|他们|她们|大家|同学们|我|他|她|你|老师|孩子们|小明|小红|团队|公司)";
        static Rule Pair(string first, string wrong, string right)
        {
            return new Rule("关联词搭配", first + @"[^，,。！？!?；;：:\n\uFFFC]{1,40}?(?:[，,]\s*)?(?:" + Subject + ")?(?<edit>" + wrong + ")", right,
                "如果要表达“" + first + "……" + right + "……”的关系，请核对后半句的关联词。");
        }

        static readonly Rule[] Rules =
        {
            new Rule("主语可能缺失", Beginning + @"(?:通过|经过|由于)" + Clause + @"(?<edit>使得|使|让)" + Pronoun,
                "", "句首介词和后面的使令动词连用，可能使主句缺少主语。可以让后面的代词直接作主语。"),
            Pair("虽然", "所以", "但是"), Pair("尽管", "所以", "但是"),
            Pair("因为", "但是|可是|然而", "所以"), Pair("由于", "但是|可是", "因此"),
            Pair("只要", "才(?=[能会可])", "就"), Pair("只有", "就(?=[能会可])", "才"),
            Pair("如果", "才(?=[能会])|但是", "就"),
            Pair("即使", "但是|就(?=[会能可])", "也"),
            Pair("无论", "也就|就(?=[要会能])|但是", "都"),
            Pair("不仅", "但是|所以", "而且"), Pair("不但", "但是|所以", "而且"),
            Pair("既然", "所以", "就"),
            new Rule("关联词搭配", @"之所以[^。！？；\n]{1,42}?[，,]\s*(?<edit>是所以|是由于因为|所以是因为|所以)", "是因为",
                "“之所以”引出结果，后面通常用“是因为”交代原因。"),
            new Rule("句式杂糅", @"(?:原因|缘故)(?:就|主要|正)?是(?<edit>因为|由于)", "",
                "“原因是……”和“是因为……”两种句式选一种即可。"),
            new Rule("句式杂糅", @"(?:的原因|其原因)(?:主要)?是[^，。！？；\n]{1,28}?(?<edit>造成的|导致的|引起的)(?=[，。！？；\n]|$)", "",
                "“原因是……”已交代原因，句末再说“造成的”可能重复。"),
            new Rule("句式杂糅", @"(?<edit>围绕着|围绕)[^，。！？；\n]{1,20}?为中心", "以",
                "可以说“围绕某个中心”或“以某事为中心”。"),
            new Rule("句式杂糅", @"(?<edit>根据)[^，。！？；\n]{1,24}?(?:显示|表明)[，,：:]", "",
                "可以直接让资料、数据或调查结果作“显示、表明”的主语。"),
            new Rule("句式杂糅", @"(?:的作者|的撰稿人)是[^，。！？；\n]{1,16}?(?<edit>写的|创作的|撰写的)(?=[，。！？；\n]|$)", "",
                "“作者是某人”和“是某人写的”可选用其中一种。"),
            new Rule("句式杂糅", @"(?:由|是由)[^，。！？；\n]{1,18}?组成(?<edit>的组合|而成)", "",
                "“由……组成”和“由……构成”已经表达完整。"),
            new Rule("否定可能多余", @"(?:防止|避免|杜绝)(?:了)?[^，。！？；\n]{0,18}?(?<edit>不再|不会再|不要再)(?=发生|出现|重演|犯|产生)", "再次",
                "前面的动词已经表示阻止。如果想避免再次发生，应去掉后面的否定。"),
            new Rule("否定可能多余", @"(?:禁止|严禁)(?<edit>不准|不得|不要)(?=[\u4e00-\u9fff])", "",
                "“禁止、严禁”已表示不允许，再加否定可能改变原意。"),
            new Rule("数量表达", @"(?:大约|大概|约有|差不多|将近|约)" + Number + @"(?<edit>左右|上下)", "",
                "前面已经说明是概数，“左右、上下”通常可以省略。"),
            new Rule("数量表达", @"(?:超过|多于|至少有|至少|不少于)" + Number + @"(?<edit>以上)", "",
                "前面已经说明数量下限，请确认是否需要保留“以上”。"),
            new Rule("数量表达", @"(?:不超过|至多|不到|少于|最多)" + Number + @"(?<edit>以下|以内)", "",
                "前面已经说明数量上限，后面无需再重复。"),
            new Rule("数量表达", @"(?:下降|减少|降低|缩小)了?(?<edit>一半倍|一倍|1倍)(?![多数])", null,
                "用倍数表示降幅容易产生歧义。请核对原数值，改用分数或百分比，例如“降低了 50%”。"),
            new Rule("助词用法", @"(?:认真|仔细|高兴|开心|努力|积极|耐心|兴奋|激动|大声|小心|飞快|轻轻|慢慢|静静|迅速|默默|不停|熟练)(?<edit>的|得)(?=学习|研究|检查|分析|讨论|工作|说|写|读|听|讲|走|跑|看|笑|跳|哭|回答|处理|完成|参加|进行|打开|关上|点头|鼓掌|唱|解释)",
                "地", "如果前面的词修饰后面的动作，作状语时通常用“地”。"),
            new Rule("助词用法", @"(?:跑|走|做|写|说|唱|跳|笑|讲|读|看|学习|学|工作|回答|吃|睡|玩|听|画|打|飞|过|考|练习|完成|表现|处理)(?<edit>的|地)(?=(?:很|非常|特别|真|太|比较|相当|十分|这么|那么|更|最)?(?:快|慢|好|棒|漂亮|清楚|清晰|流利|精彩|开心|高兴|认真|顺利|熟练|仔细|准确|出色|远|高|对|不错)(?:了|极了|多了|啊|呀|吗|吧|呢)?(?:[，,。！？；!?、\n]|$))",
                "得", "后面说明动作完成的程度或效果，引出补语通常用“得”。"),
            new Rule("助词用法", @"(?:美丽|漂亮|重要|精彩|可爱|优秀|正确|详细|完整|明确|认真|复杂|简单|干净|宽敞|清楚|崭新|温暖|安静|巨大|丰富|良好|理想)(?<edit>地|得)(?=风景|景色|花朵|房间|文件|文档|报告|建议|计划|工作|同学|学生|老师|问题|事情|方法|内容|生活|城市|环境|答案|方案|目标|态度|事物|故事|变化|成绩|结果|表现|任务|作品|机会|家园)",
                "的", "如果前面的词修饰名词，作定语时通常用“的”。"),
            new Rule("助词用法", @"(?:我|你|他|她|我们|你们|他们|她们)(?<edit>地|得)(?=朋友|同学|老师|父母|家人|妈妈|爸爸|书包|手机|电脑|名字|意见|建议|计划|想法|报告|工作|文档|学校|家乡)",
                "的", "表达所属关系时通常用“的”。"),
            new Rule("动宾搭配", @"(?<edit>增强|增加|改善|加大)(?=(?:了)?(?:工作|学习|生产|执行|沟通)?效率)", "提高",
                "“效率”通常与“提高”搭配。"),
            new Rule("动宾搭配", @"(?<edit>提高)(?=了?(?:办学|生活|工作|学习|医疗|交通)条件)", "改善",
                "“条件”通常和“改善”搭配。"),
            new Rule("动宾搭配", @"(?<edit>改进)(?=了?(?:生活|工作|居住|投资|生态)环境)", "改善",
                "改变环境使其变好，通常用“改善环境”。"),
            new Rule("动宾搭配", @"(?<edit>克服)(?=了?(?:这个|这些|上述|所有)?问题)", "解决",
                "通常说“解决问题”或“克服困难”。"),
            new Rule("搭配不当", @"(?<edit>发生)(?=了?(?:巨大|很大|显著|明显|重大)的?进步)", "取得",
                "“进步”通常与“取得”搭配。"),
            new Rule("语义重复", @"(?:非常|十分|特别|格外)(?<edit>非常|十分|特别|格外|很)(?=高兴|开心|重要|优秀|满意|美丽|认真|喜欢|感谢|难过|清楚|激动|有趣|漂亮|希望)",
                "", "相邻的两个程度副词含义接近，保留一个即可。"),
            new Rule("语义重复", @"(?:首先|最先)(?<edit>第一个|第一点)(?=要|是|提出|考虑|需要|想到)", "",
                "前面的词已表明次序。"),
            new Rule("语义重复", @"(?:亲眼)(?<edit>目睹)(?:了)?", "看到", "“目睹”已经表示亲眼看到，可改成“亲眼看到”。"),
            new Rule("语义重复", @"(?<edit>提前)(?=预先|事先)", "", "两个词都表示在事情发生以前，留一个即可。"),
            new Rule("语义重复", @"(?:又|再次)(?<edit>再一次|重新再|再次)(?=[\u4e00-\u9fff])", "", "同一动作前有重复表示“再”的词语。"),
            new Rule("语义重复", @"(?<edit>目前)(?=当下|现在)", "", "两个时间词都表示现在。"),
            new Rule("语义重复", @"(?:截至|截止到)(?:目前|现在|今天)(?<edit>为止)", "", "“截至”和“到……为止”可以选用一种。"),
            new Rule("成分重复", @"(?<word>我们|你们|他们|她们|可以|已经|应该|需要|能够|必须|正在|将要|因为|所以|虽然|但是|而且|如果|就是|进行|这个|那个|为了|希望|认为|发现|今天|昨天|明天|非常)(?<edit>\k<word>)",
                "", "同一个词连续出现了两次，请确认是否重复输入。"),
            new Rule("助词重复", @"(?:完成|发生|发现|获得|提高|增加|结束|写完|参加|去|来|说|吃|看|做|到|学|笑|跑|有)(?<edit>了)(?=了(?:[，。！？；\n]|[\u4e00-\u9fff]|$))", "",
                "两个“了”相邻，请确认是否重复输入。"),
            new Rule("前后呼应", Beginning + @"(?<edit>能否|是否能|是否可以)[^，。！？；\n]{2,26}[，,]?是(?:取得|获得|实现|完成|提高|成功|做好|保证)[^，。！？；\n]{0,18}的(?:关键|前提|保证|基础|条件)",
                null, "前半句包含肯定和否定两种可能，后半句只提到一面。请结合原意检查两边是否对应。")
        };

        internal static IEnumerable<GrammarIssue> Scan(ReviewIndex index, HashSet<string> ignored)
        {
            var context = new ContextGrammar();
            foreach (var part in index.Parts)
            {
                var hits = context.Inspect(part, ignored);
                if (part.Text.Length < 2) continue;
                foreach (var rule in Rules)
                {
                    int occurrence = 0;
                    foreach (Match match in rule.Pattern.Matches(part.Text))
                    {
                        Group edit = match.Groups["edit"];
                        if (!edit.Success || edit.Length == 0 || ContextGrammar.InExample(part.Text, edit.Index)) continue;
                        string key = part.Block.GetHashCode() + ":" + rule.GetHashCode() + ":" + (occurrence++) + ":" + match.Value;
                        if (ignored.Contains(key) || hits.Any(h => h.Position == part.Start + edit.Index)) continue;
                        int a = Math.Max(0, edit.Index - 11), b = Math.Min(part.Text.Length, edit.Index + edit.Length + 11);
                        hits.Add(new GrammarIssue { Category = rule.Category, Reason = rule.Reason, Original = edit.Value,
                            Position = part.Start + edit.Index, Replacement = rule.Replacement, Key = key,
                            Context = part.Text.Substring(a,edit.Index-a) + "【" + edit.Value + "】" +
                                part.Text.Substring(edit.Index + edit.Length, b - edit.Index - edit.Length) });
                        if (hits.Count >= 31) break;
                    }
                    if (hits.Count >= 31) break;
                }
                foreach (var hit in hits.OrderBy(h => h.Position)) yield return hit;
            }
        }
    }

    sealed partial class Reader
    {
        readonly HashSet<string> ignoredGrammar = new HashSet<string>();

        void ShowGrammar(Panel list, Panel actions)
        {
            var hits = ChineseGrammar.Scan(review.Index, ignoredGrammar).Take(31).ToArray();
            Find<TextBlock>("ReviewTitle").Text = "中文语法  " + (hits.Length > 30 ? "30+" : hits.Length.ToString());
            Find<TextBlock>("ReviewHint").Text = hits.Length == 0 ?
                "未发现常见语病或前后矛盾。本地规则无法判断所有语境。" :
                "点击摘录定位原文。跨句提示会列出相关上文，请结合原意核对。";
            ActionButton(actions, "重新检查", () => { ignoredGrammar.Clear(); RefreshReview(); });
            int revision = editRevision;
            foreach (var issue in hits.Take(30))
            {
                var card = ReviewCard(list, issue.Category);
                if (issue.Evidence != null)
                {
                    var evidence = Quote(card, "上文　" + ShortText(issue.Evidence), issue.EvidenceStart, issue.Evidence.Length);
                    ((Button)evidence.Parent).Background = new SolidColorBrush(Color.FromRgb(238, 242, 238));
                }
                Quote(card, issue.Context, issue.Position, issue.Original.Length);
                card.Children.Add(ReviewText(issue.Reason, Brushes.DarkSlateGray));
                var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                if (issue.Replacement != null)
                {
                    string label = issue.Replacement.Length == 0 ? "删除「" + issue.Original + "」" : "改为「" + issue.Replacement + "」";
                    ActionButton(buttons, label, () =>
                    {
                        if (revision == editRevision) CorrectText(issue.Position, issue.Original, issue.Replacement);
                        else RefreshReview();
                    });
                }
                ActionButton(buttons, "忽略此处", () => { ignoredGrammar.Add(issue.Key); RefreshReview(); });
                card.Children.Add(buttons);
            }
        }
    }
}
