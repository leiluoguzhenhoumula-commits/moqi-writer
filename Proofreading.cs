using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Moqi
{
    sealed class SpellingIssue
    {
        internal int Position;
        internal string Original;
        internal string[] Suggestions;
        internal bool English;
    }

    static class Proofreading
    {
        static readonly Dictionary<string, int> ranks = LoadWords();
        static readonly Regex Words = new Regex(@"https?://\S+|www\.\S+|[a-zA-Z0-9_.+-]+@[a-zA-Z0-9.-]+|[a-zA-Z0-9_]+(?:['’][A-Za-z]+)*",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        static readonly Dictionary<string,string> Common = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            {"teh","the"},{"recieve","receive"},{"thier","their"},{"wierd","weird"},{"seperate","separate"},
            {"alot","a lot"},{"definately","definitely"},{"occured","occurred"},{"acommodate","accommodate"},
            {"helllo","hello"},{"helo","hello"},{"wrold","world"},{"speling","spelling"},{"speeling","spelling"},
            {"documment","document"},{"langauge","language"},{"definatly","definitely"},{"adress","address"}
        };

        // Whole expressions avoid applying ambiguous single-character rules.
        static readonly Dictionary<string,string> Chinese = new Dictionary<string,string>
        {
            {"再接再励","再接再厉"},{"迫不急待","迫不及待"},{"一愁莫展","一筹莫展"},{"一如继往","一如既往"},
            {"一股作气","一鼓作气"},{"一诺千斤","一诺千金"},{"一丝不荀","一丝不苟"},{"一如即往","一如既往"},
            {"坚苦奋斗","艰苦奋斗"},{"莫明其妙","莫名其妙"},{"按步就班","按部就班"},{"甘败下风","甘拜下风"},
            {"谈笑风声","谈笑风生"},{"穿流不息","川流不息"},{"美仑美奂","美轮美奂"},{"出奇不意","出其不意"},
            {"不径而走","不胫而走"},{"不记其数","不计其数"},{"不假思锁","不假思索"},{"名符其实","名副其实"},
            {"相形见拙","相形见绌"},{"走头无路","走投无路"},{"犹豫不绝","犹豫不决"},{"直接了当","直截了当"},
            {"变本加利","变本加厉"},{"悬梁刺骨","悬梁刺股"},{"天翻地复","天翻地覆"},{"自抱自弃","自暴自弃"},
            {"滥芋充数","滥竽充数"},{"无可耐何","无可奈何"},{"脍灸人口","脍炙人口"},{"流连忘反","流连忘返"},
            {"世外桃园","世外桃源"},{"委屈求全","委曲求全"},{"既往不究","既往不咎"},{"默守成规","墨守成规"},
            {"黄梁一梦","黄粱一梦"},{"精兵减政","精兵简政"},{"责无旁代","责无旁贷"},{"随声附合","随声附和"},
            {"言简意骇","言简意赅"},{"水笼头","水龙头"},{"哈蜜瓜","哈密瓜"},{"记忆尤新","记忆犹新"},
            {"锻练","锻炼"},{"脉博","脉搏"},{"松驰","松弛"},{"陷井","陷阱"},{"震憾","震撼"},{"座右铭言","座右铭"},
            {"愤概","愤慨"},{"气慨","气概"},{"既使","即使"},{"即然","既然"},{"慷概","慷慨"},{"防碍","妨碍"},
            {"粗旷","粗犷"},{"布署","部署"},{"再三叮属","再三叮嘱"},{"暴燥","暴躁"},{"烦燥","烦躁"},{"干躁","干燥"},
            {"帐蓬","帐篷"},{"影象资料","影像资料"},{"凑和","凑合"},{"书藉","书籍"},{"登陆帐号","登录账号"},
            {"错别宇","错别字"},{"文挡","文档"},{"文裆","文档"},{"拼写检察","拼写检查"},{"拼写检査","拼写检查"},
            {"我门","我们"},{"因该","应该"},{"己经","已经"},{"的的","的"},{"在接再厉","再接再厉"},
            {"，，","，"},{"。。","。"},{"、、","、"},{"；；","；"},{"：：","："}
        };
        static readonly Regex Expressions = new Regex(String.Join("|", Chinese.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)),
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static Dictionary<string,int> LoadWords()
        {
            var words = new Dictionary<string,int>(StringComparer.Ordinal);
            using (var data = Assembly.GetExecutingAssembly().GetManifestResourceStream("english.txt.gz"))
            using (var gzip = new GZipStream(data, CompressionMode.Decompress))
            using (var reader = new StreamReader(gzip))
            {
                string line;
                while ((line = reader.ReadLine()) != null) words[line] = words.Count;
            }
            foreach (string word in "colour colours behaviour centre favourite organise organisation analyse travelling programme customised pdf docx moqi windows word powerpoint excel github openai chatgpt".Split(' '))
                words[word] = words.Count;
            return words;
        }

        static IEnumerable<string> Edits(string word)
        {
            for (int i = 0; i <= word.Length; i++)
            {
                if (i < word.Length) yield return word.Remove(i, 1);
                if (i + 1 < word.Length) yield return word.Substring(0,i) + word[i+1] + word[i] + word.Substring(i+2);
                for (char c = 'a'; c <= 'z'; c++)
                {
                    yield return word.Insert(i, c.ToString());
                    if (i < word.Length && word[i] != c) yield return word.Substring(0,i) + c + word.Substring(i+1);
                }
            }
        }

        static string[] Suggest(string original)
        {
            string value = original.ToLowerInvariant().Replace('’', '\'');
            string preferred;
            Common.TryGetValue(value, out preferred);
            var candidates = new List<string>();
            if (preferred != null) candidates.Add(preferred);
            candidates.AddRange(Edits(value).Where(w => ranks.ContainsKey(w)).OrderBy(w => ranks[w]));
            return candidates.Distinct().Take(3).Select(w => Char.IsUpper(original[0]) ?
                Char.ToUpperInvariant(w[0]) + w.Substring(1) : w).ToArray();
        }

        internal static IEnumerable<SpellingIssue> Scan(ReviewIndex index, HashSet<string> ignored)
        {
            foreach (var part in index.Parts)
            {
                var hits = new List<SpellingIssue>();
                foreach (Match m in Expressions.Matches(part.Text))
                    if (!ignored.Contains(m.Value))
                        hits.Add(new SpellingIssue { Position = part.Start + m.Index, Original = m.Value, Suggestions = new[] { Chinese[m.Value] } });
                foreach (Match m in Words.Matches(part.Text))
                {
                    string raw = m.Value;
                    if (raw.Length < 2 || raw.Length > 32 || raw.Contains("@") || raw.Contains(".") || raw.Contains("/") ||
                        raw.Contains("_") || raw.Any(Char.IsDigit) || raw.All(Char.IsUpper) || ignored.Contains(raw)) continue;
                    string word = raw.ToLowerInvariant().Replace('’', '\'');
                    if (!Common.ContainsKey(word) && (ranks.ContainsKey(word) ||
                        (word.EndsWith("'s") && ranks.ContainsKey(word.Substring(0, word.Length-2))))) continue;
                    hits.Add(new SpellingIssue { English = true, Position = part.Start + m.Index, Original = raw });
                }
                foreach (var hit in hits.OrderBy(item => item.Position))
                {
                    if (hit.English) hit.Suggestions = Suggest(hit.Original);
                    yield return hit;
                }
            }
        }
    }

    sealed partial class Reader
    {
        readonly HashSet<string> ignoredWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ShowSpelling(Panel list, Panel actions)
        {
            var issues = Proofreading.Scan(review.Index, ignoredWords).Take(31).ToArray();
            Find<TextBlock>("ReviewTitle").Text = "拼写检查  " + (issues.Length > 30 ? "30+" : issues.Length.ToString());
            Find<TextBlock>("ReviewHint").Text = issues.Length == 0 ? "未发现可疑拼写。检查范围为英文单词和常见中文错别字。" :
                "点击原文定位，点击建议可替换。中文仅检查常见错别字和重复标点。";
            ActionButton(actions, "重新检查", () => { ignoredWords.Clear(); RefreshReview(); });
            int revision = editRevision;
            foreach (var issue in issues.Take(30))
            {
                var card = ReviewCard(list, issue.English ? "英文拼写" : "中文用词与标点");
                Quote(card, issue.Original, issue.Position, issue.Original.Length);
                var buttons = new WrapPanel { Margin = new System.Windows.Thickness(0, 5, 0, 0) };
                foreach (string candidate in issue.Suggestions)
                    ActionButton(buttons, candidate, () =>
                    {
                        if (editRevision == revision) CorrectText(issue.Position, issue.Original, candidate);
                        else RefreshReview();
                    });
                ActionButton(buttons, "忽略此词", () => { ignoredWords.Add(issue.Original); RefreshReview(); });
                card.Children.Add(buttons);
            }
        }

        void CorrectText(int position, string original, string replacement)
        {
            EnsureReview();
            TextRange range = review.Index.Range(position, original.Length);
            if (range == null || range.Text != original) { RefreshReview(); return; }
            var part = review.Index.At(position, false);
            var run = part.Fonts.FirstOrDefault(f => f.Start <= position && f.End >= position + original.Length);
            using (wordScroll.DeclareChangeBlock())
            {
                range.Text = replacement;
                if (replacement.Length != 0 && run != null && range.Text == replacement)
                    run.Value.ApplyFont(range, null);
            }
            RefreshReview();
            LocateReview(position, replacement.Length);
        }
    }
}
