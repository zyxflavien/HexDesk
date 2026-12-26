using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace HexDesk
{
    internal enum ToolsPhase { Unknown, Accept, Result, Again, Room }

    // Only the four parsed numbers, their units and approximate locations survive a scan.
    internal sealed class ToolsReading
    {
        internal readonly string[] Values = new string[4];
        internal readonly string[] Sources = new string[4];
        internal ToolsPhase Phase;

        private static readonly string[][] Names = {
            new[] { "承受的伤害总量", "受到的伤害总量", "承受伤害总量", "受到伤害总量", "总承受伤害", "承受的伤害", "受到的伤害", "承受伤害", "受到伤害", "总承伤", "承伤", "TOTALDAMAGETAKEN", "DAMAGETAKEN" },
            new[] { "造成的治疗总量", "造成的治疗效果", "治疗总量", "总治疗量", "总治疗", "治疗量", "治疗", "TOTALHEALING", "HEALINGDONE" },
            new[] { "英雄造成伤害", "造成的伤害", "造成伤害", "输出伤害", "伤害输出", "英雄增伤", "增伤", "DAMAGEDEALT" },
            new[] { "英雄受到伤害", "受到的伤害", "承受的伤害", "所受伤害", "受到伤害", "承受伤害", "伤害承受", "英雄减伤", "减伤", "DAMAGETAKEN" }
        };
        private static readonly Regex Total = new Regex(@"^(?:[0-9]{1,9}|[0-9]{1,3}(?:,[0-9]{3}){1,2})$");
        private static readonly Regex Rate = new Regex(@"^[+-]?[0-9]{1,3}(?:\.[0-9]{1,2})?%$");
        private static readonly Regex Space = new Regex(@"\s+");
        private static readonly Regex TwoNumbers = new Regex(@"[0-9]\s+[0-9]");
        private static readonly Regex Pair = new Regex(
            @"^((?:造成的?伤害|英雄增伤|增伤|承受的?伤害|受到的?伤害|英雄减伤|减伤):?[+-]?[0-9]{1,3}(?:\.[0-9]{1,2})?%)[,、/|;；]?" +
            @"((?:造成的?伤害|英雄增伤|增伤|承受的?伤害|受到的?伤害|英雄减伤|减伤):?[+-]?[0-9]{1,3}(?:\.[0-9]{1,2})?%)$");

        internal static string ParseValue(int field, string input)
        {
            if (string.IsNullOrEmpty(input) || input.Length > 40 || TwoNumbers.IsMatch(input)) return null;
            string value = Space.Replace(input, "");
            if (field < 2)
            {
                if (!Total.IsMatch(value)) return null;
                return int.Parse(value.Replace(",", ""), CultureInfo.InvariantCulture).ToString("N0", CultureInfo.InvariantCulture);
            }
            if (!Rate.IsMatch(value)) return null;
            string sign = value[0] == '+' || value[0] == '-' ? value.Substring(0, 1) : "";
            decimal n = decimal.Parse(value.TrimStart('+', '-').TrimEnd('%'), CultureInfo.InvariantCulture);
            return sign + n.ToString("0.##", CultureInfo.InvariantCulture) + "%";
        }

        private sealed class Token
        {
            internal OcrLine Box;
            internal string Text;
        }

        private static string Clean(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 120) return "";
            string s = text.Trim().Replace('：', ':').Replace('％', '%').Replace('，', ',')
                .Replace('＋', '+').Replace('−', '-').Replace('－', '-').ToUpperInvariant();
            return TwoNumbers.IsMatch(s) ? "" : Space.Replace(s, "");
        }

        private static ToolsPhase Detect(HashSet<string> lines)
        {
            bool accept = lines.Overlaps(new[] { "接受对局", "接受比赛", "接受匹配", "接受对战", "ACCEPTMATCH", "接受拒绝", "ACCEPTDECLINE" })
                || (lines.Overlaps(new[] { "接受", "ACCEPT" }) && lines.Overlaps(new[] {
                    "拒绝", "DECLINE", "匹配成功", "已找到对局", "找到对局", "对局已找到", "MATCHFOUND" }));
            bool again = lines.Overlaps(new[] { "再来一局", "再玩一局", "PLAYAGAIN" });
            bool result = lines.Overlaps(new[] { "对局结算", "游戏结算", "比赛结算", "对局结束", "胜利", "失败", "VICTORY", "DEFEAT" });
            bool room = lines.Overlaps(new[] { "组队房间", "组队大厅", "对局房间", "房间设置", "创建房间", "LOBBY" })
                || (lines.Overlaps(new[] { "邀请好友", "邀请", "INVITE" }) && lines.Overlaps(new[] {
                    "寻找对局", "开始匹配", "寻找比赛", "取消匹配", "FINDMATCH" }));
            if (accept) return ToolsPhase.Accept;
            if (again) return ToolsPhase.Again;
            if (result) return ToolsPhase.Result;
            return room ? ToolsPhase.Room : ToolsPhase.Unknown;
        }

        // Separate OCR lines may form a label and a value. Never pick a player from a row of totals.
        private static List<Token> RightValues(Token label, List<Token> tokens)
        {
            var a = label.Box;
            var matches = new List<Token>();
            if (a.Width <= 0 || a.Height <= 0) return matches;
            foreach (var t in tokens)
            {
                var b = t.Box;
                if (b.Width <= 0 || b.Height <= 0 || b.X < (long)a.X + a.Width ||
                    Math.Abs((long)b.Y * 2 + b.Height - (long)a.Y * 2 - a.Height) > Math.Min(b.Height, a.Height)) continue;
                if (t.Text.Length == 0 || !char.IsDigit(t.Text[0]) && t.Text[0] != '+' && t.Text[0] != '-') continue;
                matches.Add(t);
                if (matches.Count == 2) break;
            }
            return matches;
        }

        internal static ToolsReading Read(ScanFrame frame)
        {
            var result = new ToolsReading();
            if (frame == null || !string.IsNullOrEmpty(frame.Error) || frame.Lines == null || frame.Lines.Count > 512) return result;
            var tokens = new List<Token>();
            foreach (var line in frame.Lines)
            {
                if (line == null) continue;
                string s = Clean(line.Text);
                if (s.Length == 0) continue;
                var pair = Pair.Match(s);
                if (pair.Success)
                {
                    tokens.Add(new Token { Box = line, Text = pair.Groups[1].Value });
                    tokens.Add(new Token { Box = line, Text = pair.Groups[2].Value });
                }
                else tokens.Add(new Token { Box = line, Text = s });
            }
            result.Phase = Detect(new HashSet<string>(tokens.Select(t => t.Text), StringComparer.Ordinal));
            for (int i = 0; i < Names.Length; i++)
            {
                foreach (var t in tokens)
                {
                    string key = Names[i].FirstOrDefault(k => t.Text.StartsWith(k, StringComparison.Ordinal));
                    if (key == null) continue;
                    string tail = t.Text.Substring(key.Length).TrimStart(':');
                    var right = RightValues(t, tokens);
                    if (tail == "")
                    {
                        if (right.Count != 1 || right[0].Box.X - (long)t.Box.X - t.Box.Width > 5L * t.Box.Height) continue;
                        tail = right[0].Text;
                    }
                    else if (right.Count != 0) continue;
                    if (i >= 2)
                    {
                        if (tail.StartsWith("提高") || tail.StartsWith("增加")) tail = "+" + tail.Substring(2);
                        if (tail.StartsWith("降低") || tail.StartsWith("减少")) tail = "-" + tail.Substring(2);
                        if (tail.StartsWith("修正")) tail = tail.Substring(2).TrimStart(':');
                    }
                    string value = ParseValue(i, tail);
                    if (value == null) continue;
                    if (result.Values[i] != null)
                    {
                        result.Values[i] = null;
                        result.Sources[i] = "多项数值，无法归属";
                        break;
                    }
                    result.Values[i] = value;
                    result.Sources[i] = key + (t.Box.Height > 0 ? " · Y " + t.Box.Y : "");
                }
            }
            return result;
        }
    }

    internal sealed class ToolsReminders
    {
        private ToolsPhase lastPhase;
        private long lastSeen;
        private readonly Dictionary<ToolsPhase, long> announced = new Dictionary<ToolsPhase, long>();

        internal bool Observe(ToolsPhase phase, long now)
        {
            if (phase == ToolsPhase.Unknown)
            {
                if (now - lastSeen >= 8000) lastPhase = ToolsPhase.Unknown;
                return false;
            }
            lastSeen = now;
            if (lastPhase == phase) return false;
            lastPhase = phase;
            long previous;
            if (announced.TryGetValue(phase, out previous) && now - previous < 12000) return false;
            announced[phase] = now;
            return true;
        }
    }
}
