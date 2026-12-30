using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Documents;

namespace Moqi
{
    // Keep only neighbouring statements in the same text flow. Never connect
    // cells, list items, headings, blank lines, examples or quoted dialogue.
    sealed class ContextGrammar
    {
        sealed class Sentence
        {
            internal string Text;
            internal int Start;
        }

        Sentence previous, introduction;
        int remaining;
        object parent;
        static readonly Regex Statements = new Regex(@"[^。！？!?；;\n\uFFFC]+|[\n\uFFFC]", RegexOptions.Compiled);
        static readonly Regex Example = new Regex(@"(?:病句|错句|原句|反例|错误(?:示例|示范|表达|用法|写法)|误用示例|待修改句子|例句)\s*[：:]");
        static readonly Regex Quoted = new Regex(@"“[^”\n]*”|「[^」\n]*」|《[^》\n]*》");
        static readonly Regex Switch = new Regex(@"^(?:另一个|另一方面|另据|相比之下|与此同时|换个话题|假如|假设|举例|例如|比如|如果|若是)");
        static readonly Regex Cues = new Regex(@"^(?:我们|他们|大家|他|她|这次|这个项目)?(?<cue>虽然|尽管|即使|因为|由于|只有|只要|不仅|不但|既然|无论)");
        static readonly Regex Continuation = new Regex(@"^(?:我们|他|她|他们|大家|我|你|这次)?(?<edit>所以|因此|于是|但是|然而|可是|而且|才(?=[会能可])|就(?=[会能可]))");
        static readonly Regex ExplicitPerson = new Regex(@"(?:[\u4e00-\u9fff]{1,3}(?:女士|先生|小姐))|(?:母亲|父亲|奶奶|爷爷|外公|外婆|爸爸|妈妈|女儿|儿子|姐姐|哥哥|妹妹|弟弟|女同学|男同学|女生|男生|女老师|男老师|女医生|男医生|女性|男性)");
        static readonly Regex People = new Regex(@"(?:小|老)[赵钱孙李周吴郑王冯陈褚卫蒋沈韩杨张刘林黄徐朱何胡郭马罗梁宋谢唐许邓明华红刚芳强美丽伟杰亮刚雨雪]|[\u4e00-\u9fff]{1,2}(?:老师|医生|先生|女士|经理|主任|同学)");
        static readonly Regex Pronoun = new Regex(@"^(?:随后|接着|后来|第二天|当天|过了一会儿|这时|今天|昨天|明天|然后|但|于是)?[，,]?\s*(?<edit>[她他])(?!们|人)");
        static readonly Regex Day = new Regex(@"^(?<when>昨天|今天|明天|后天|前天)(?:正好|恰好)?(?:是|为)?(?:星期|周|礼拜)(?<day>[一二三四五六日天])(?:[，,]|$)");
        static readonly Regex Total = new Regex(@"(?:包括以下|分为以下|分为|包含|共有|一共有|主要有|有以下|包括|有|以下|提出了|提出)(?<count>[一二两三四五六七八九十]|\d{1,2})(?:个方面|个部分|个步骤|个阶段|类|项|点|条|种|个|方面|位)(?:[^，,:：]{0,9})[：:]?$");
        static readonly Regex Ordinal = new Regex(@"^(?:第(?<count>[一二三四五六七八九十]|\d{1,2})[、，,：:]|(?<count>[一二三四五六七八九十]|\d{1,2})[、.])");
        static readonly Regex ListItems = new Regex(@"^(?:分别为|分别是|具体为|包括|即|具体是|具体如下)[：:]?\s*(?<items>[^，,。；：:]{3,88})$");
        static readonly Regex Metric = new Regex(@"^(?<time>去年|今年|上年|本年|上个月|这个月|上月|本月|上周|本周|上季度|本季度|昨天|今天|此前|之前|现在|目前|20\d{2}年|\d{1,2}月)?[，,]?(?<subject>[\u4e00-\u9fff]{0,6}?(?:销售额|销量|人数|收入|产量|利润|成本|价格|用户数|完成率|合格率|增长率|通过率|营业额|温度|气温|订单量|订单数|支出|预算|得分|数量|库存|客流量))?(?<verb>为|是|达到|达|有|共计|上升到|提高到|增长到|增加到|增至|升至|下降到|降低到|减少到|降至|减至)?\s*(?<value>\d{1,10}(?:\.\d{1,4})?)\s*(?<unit>万元|亿元|元|人次|人|件|个|吨|万件|台|套|次|度|分|册|单|%|％|℃)\s*(?:$|[，,])");
        static readonly Regex Sequence = new Regex(@"^(?<subject>[\u4e00-\u9fff]{0,7}?(?:会议|比赛|培训|活动|讲座|考试|项目|典礼|演出))(?<state>定于|将于|计划于|预计于|于)?(?<time>昨天|昨日|上周|上月|去年|明天|明日|下周|下月|明年)(?:上午|下午|晚上|早上)?(?:已经|已|正式|顺利|圆满)?(?<verb>结束|完成|召开|举行|开幕|开始|启动|举办|落幕|闭幕)");
        static readonly string[] Days = { "一", "二", "三", "四", "五", "六", "日" };

        static int Count(string token)
        {
            int number;
            if (Int32.TryParse(token, out number)) return number;
            return token == "两" ? 2 : "零一二三四五六七八九十".IndexOf(token, StringComparison.Ordinal);
        }

        static int Offset(string token)
        {
            return Array.IndexOf(new[] { "前天", "昨天", "今天", "明天", "后天" }, token) - 2;
        }

        static string TimeKey(string value)
        {
            switch (value)
            {
                case "去年": case "上年": return "今年";
                case "上月": case "上个月": return "本月";
                case "上周": return "本周";
                case "上季度": return "本季度";
                case "昨天": return "今天";
                case "此前": case "之前": return "现在";
                default: return "";
            }
        }

        static bool Consecutive(string a, string b)
        {
            if (b == "这个月") b = "本月";
            if (b == "目前") b = "现在";
            if (b == "本年") b = "今年";
            if (a.Length == 0 || b.Length == 0) return a.Length == 0 && b.Length == 0;
            if (TimeKey(a) == b) return true;
            int first, second;
            return a.Last() == b.Last() && Int32.TryParse(a.TrimEnd('月','年'), out first)
                && Int32.TryParse(b.TrimEnd('月','年'), out second) && second == first + 1;
        }

        static string SuggestCue(string first, string next)
        {
            switch (first)
            {
                case "虽然": case "尽管": if (next == "所以" || next == "因此" || next == "于是") return "但是"; break;
                case "因为": case "由于": if (next == "但是" || next == "然而" || next == "可是") return "因此"; break;
                case "不仅": case "不但": if (next == "但是" || next == "所以") return "而且"; break;
                case "只有": if (next == "就") return "才"; break;
                case "只要": if (next == "才") return "就"; break;
                case "即使": case "无论": if (next == "但是" || next == "就") return first == "即使" ? "也" : "都"; break;
                case "既然": if (next == "所以") return "就"; break;
            }
            return null;
        }

        void Reset()
        {
            previous = introduction = null;
            remaining = 0;
        }

        internal static bool InExample(string text, int position)
        {
            int start = position == 0 ? 0 : text.LastIndexOfAny(new[] { '。','！','？','\n' }, position - 1) + 1;
            int length = Math.Min(100, position - start);
            string prefix = text.Substring(position - length, length);
            if (Example.IsMatch(prefix)) return true;
            if (prefix.LastIndexOf('《') > prefix.LastIndexOf('》')) return true;
            if (prefix.LastIndexOf('“') > prefix.LastIndexOf('”') &&
                Regex.IsMatch(prefix, @"例[如句]|比如|原文|病句|错误|不应|不要写|改为|改成|误写")) return true;
            return false;
        }

        internal List<GrammarIssue> Inspect(ReviewParagraph part, HashSet<string> ignored)
        {
            var hits = new List<GrammarIssue>();
            if (parent != part.Block.Parent || WordHeading.Level(part.Block).HasValue ||
                String.IsNullOrWhiteSpace(part.Text) || part.Block.PreviousBlock is Table) Reset();
            parent = part.Block.Parent;
            if (WordHeading.Level(part.Block).HasValue) return hits;
            foreach (Match m in Statements.Matches(part.Text))
            {
                string value = m.Value.Trim();
                if (value.Length == 0 || value.Length > 300 || value.Contains("\ufffc") ||
                    Example.IsMatch(value) || Quoted.IsMatch(value) || value.IndexOfAny(new[] { '“','”','「','」' }) >= 0)
                { Reset(); continue; }
                if (Switch.IsMatch(value)) Reset();
                var current = new Sentence { Text = value, Start = part.Start + m.Index + m.Value.IndexOf(value, StringComparison.Ordinal) };
                Action<Sentence,Group,string,string,string> flag = (source, word, category, reason, suggestion) =>
                {
                    if (word == null || !word.Success || word.Length == 0) return;
                    int pos = current.Start + word.Index;
                    string key = "context:" + part.Block.GetHashCode() + ":" + source.Text + ":" + current.Text + ":" + category;
                    if (ignored.Contains(key) || hits.Any(h => h.Position == pos)) return;
                    int a = Math.Max(0, word.Index - 12);
                    int b = Math.Min(current.Text.Length, word.Index + word.Length + 14);
                    hits.Add(new GrammarIssue { Category = category, Key = key, Position = pos,
                        Original = word.Value, Replacement = suggestion, Reason = reason, Evidence = source.Text,
                        EvidenceStart = source.Start, Context = current.Text.Substring(a, word.Index - a) + "【" + word.Value + "】" +
                            current.Text.Substring(word.Index + word.Length, b - word.Index - word.Length) });
                };
                if (previous != null) Compare(previous, current, flag);
                if (introduction != null)
                {
                    var ordinal = Ordinal.Match(value);
                    int declared = Count(Total.Match(introduction.Text).Groups["count"].Value);
                    if (ordinal.Success && Count(ordinal.Groups["count"].Value) > declared)
                        flag(introduction, ordinal.Groups["count"], "列举数量", "前文说共有 " + declared + " 项，这里的序号已超出范围。请核对总数或序号。", null);
                    if (--remaining <= 0 || !ordinal.Success) introduction = null;
                }
                if (Total.IsMatch(value)) { introduction = current; remaining = 12; }
                previous = current;
                if (hits.Count >= 31) break;
            }
            if (part.Block.Parent is ListItem) Reset();
            return hits;
        }

        static void Compare(Sentence prev, Sentence now, Action<Sentence,Group,string,string,string> flag)
        {
            string a = prev.Text, b = now.Text;
            var cue = Cues.Match(a);
            var next = Continuation.Match(b);
            if (cue.Success && next.Success && !Regex.IsMatch(a.Substring(cue.Length), "但是|然而|可是|仍然|却|因此|所以|而且|就能|才能|不过|依然"))
            {
                var first = cue.Groups["cue"].Value;
                string replacement = SuggestCue(first, next.Groups["edit"].Value);
                if (replacement != null) flag(prev, next.Groups["edit"], "跨句关联词",
                    "如果后句承接前句的“" + first + "”，可用“" + first + "……" + replacement + "……”来衔接。", replacement);
            }
            var name = Pronoun.Match(b);
            if (name.Success)
            {
                var persons = People.Matches(a).Cast<Match>().Select(m => m.Value).Distinct().ToArray();
                var genders = ExplicitPerson.Matches(a);
                if (persons.Length >= 2 && Regex.IsMatch(a, "告诉|提醒|邀请|问|请|和|与|向|交给|通知|拜访|看见|遇到|联系|找到"))
                    flag(prev, name.Groups["edit"], "指代可能不清", "前句提到“" + persons[0] + "”和“" + persons[1] +
                        "”。请确认代词指的是谁，必要时直接写姓名。", null);
                else if (genders.Count == 1 && persons.Length < 2 && !Regex.IsMatch(a, "和|与|以及|交给|带着|女儿的|儿子的|告诉|见到|看见|认识|邀请|提到|联系|介绍了"))
                {
                    string role = genders[0].Value;
                    string pronoun = Regex.IsMatch(role, "女士|小姐|母亲|奶奶|外婆|妈妈|女|姐姐|妹妹") ? "她" : "他";
                    if (pronoun != name.Groups["edit"].Value && genders[0].Index <= 3)
                        flag(prev, name.Groups["edit"], "代词呼应", "如果这里指前句的“" + role + "”，请检查代词是否一致。", pronoun);
                }
            }
            var oldDay = Day.Match(a);
            var newDay = Day.Match(b);
            if (oldDay.Success && newDay.Success)
            {
                int delta = Offset(newDay.Groups["when"].Value) - Offset(oldDay.Groups["when"].Value);
                int expected = (Array.IndexOf(Days, oldDay.Groups["day"].Value.Replace("天","日")) + delta + 7) % 7;
                if (Days[expected] != newDay.Groups["day"].Value.Replace("天","日"))
                    flag(prev, newDay.Groups["day"], "时间呼应", "按前一句推算，" + newDay.Groups["when"].Value + "应是星期" +
                        Days[expected] + "。请确认两句是否使用同一个时间基准。", null);
            }
            var priorEvent = Sequence.Match(a);
            var currentEvent = Sequence.Match(b);
            if (priorEvent.Success && currentEvent.Success && priorEvent.Groups["subject"].Value == currentEvent.Groups["subject"].Value &&
                Regex.IsMatch(priorEvent.Groups["time"].Value, "明|下") && Regex.IsMatch(currentEvent.Groups["time"].Value, "昨|上|去") &&
                Regex.IsMatch(currentEvent.Groups["verb"].Value, "结束|完成|落幕|闭幕"))
                flag(prev, currentEvent.Groups["time"], "事件时间", "前句把这件事安排在未来，后句却说它已经结束。请确认是否是同一次活动。", null);

            var declared = Total.Match(a);
            var list = ListItems.Match(b);
            if (declared.Success && list.Success && !Regex.IsMatch(b, "等等|等$|以及其他|包括但不限于|例如"))
            {
                int n = Count(declared.Groups["count"].Value);
                string[] items = Regex.Split(list.Groups["items"].Value, @"、|和|及|与");
                if (items.Length >= 2 && n != items.Length && items.All(i => i.Length > 0 && i.Length <= 15))
                    flag(prev, list.Groups["items"], "列举数量", "前文提到 " + n + " 项，这里可能列出了 " + items.Length +
                        " 项。请检查是否漏写、重复或有并列词组。", null);
            }

            var prior = Metric.Match(a);
            var later = Metric.Match(b);
            if (!prior.Success || !later.Success || !prior.Groups["subject"].Success ||
                (later.Groups["subject"].Success ? prior.Groups["subject"].Value != later.Groups["subject"].Value : !later.Groups["time"].Success) ||
                prior.Groups["unit"].Value.Replace('％','%') != later.Groups["unit"].Value.Replace('％','%') ||
                !Consecutive(prior.Groups["time"].Value,later.Groups["time"].Value)) return;
            var verb = later.Groups["verb"];
            bool up = Regex.IsMatch(verb.Value, "升|增|提高");
            bool down = Regex.IsMatch(verb.Value, "降|减");
            if (!up && !down) return;
            decimal oldValue, newValue;
            if (!Decimal.TryParse(prior.Groups["value"].Value.Normalize(System.Text.NormalizationForm.FormKC),
                    NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out oldValue) ||
                !Decimal.TryParse(later.Groups["value"].Value.Normalize(System.Text.NormalizationForm.FormKC),
                    NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out newValue)) return;
            if ((up && newValue <= oldValue) || (down && newValue >= oldValue))
                flag(prev, verb, "增减方向", "同一指标从 " + oldValue + " 变为 " + newValue +
                    "，与“" + verb.Value + "”不一致。请先确认两处数字和比较基准。", null);
        }
    }
}
