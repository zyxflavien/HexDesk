using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HexDesk
{
    // One instance per live match. Times are monotonic milliseconds from a single clock.
    internal sealed class AutoRound
    {
        internal int Round { get; private set; }
        internal string Hint { get; private set; }

        private const long MinRepeat = 350, MaxRepeat = 40000, MinGap = 60000;
        private const long ShortLoss = 15000, ResumeWindow = 20000, VerifyWindow = 6000;
        // Once a full foreground interval has elapsed, normal evidence rules take over.
        private const long MaxRenewLoss = 30000, RenewalLife = MinGap, FreshSpan = 12000;
        private const string Subject = @"(?:海克斯(?:强化)?|强化符文|强化|符文)";
        private const string Selection = @"(?:请?选择" + Subject + "|" + Subject + "选择|" + Subject + ")";
        private static readonly Regex Heading = new Regex(
            @"^(?:" + Selection + @"[·:：-]?)?第([1-4一二三四])(?:轮|次)(?:[·:：-]?(?:" + Selection + @"|选择))?$");
        private static readonly Regex PickCount = new Regex(
            @"^(?:已选(?:择|取)?|已获得|已拥有)(?:的?" + Subject +
            @")?[:：]?[(（]?([0-3零一二三])(?:/4|张|个|枚)[)）]?" + Subject + "?$");
        private static readonly Regex PickLabel = new Regex(
            @"^(?:已选(?:择|取)?|已获得|已拥有)(?:的?" + Subject + @")[:：]([0-3零一二三])$");
        private static readonly Regex NonPlay = new Regex(
            @"^(?:计分板|记分板|对战信息|双方战绩|对战面板|比分板|战绩面板|装备商店|物品商店|所有物品|推荐装备|重新随机|重随|刷新全部|选择强化符文|选择海克斯|请选择强化符文|SCOREBOARD|TAB)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Kda = new Regex(@"^[0-9]{1,3}/[0-9]{1,3}/[0-9]{1,3}$");
        private static readonly Regex Spaces = new Regex(@"\s+");

        private long observed, lastCards, firstCards, lastSample, firstSignal, firstPlay, lastPlay;
        // observed, lostAt, savedAt use the caller's clock. Play and deal times exclude interruptions.
        private long lostAt, paused, savedAt, restartAt, verifyStart;
        private long returnedAt;
        private bool rejectedOnce, singleAnchor;
        private int[] verifyIds;
        private int samples, signal;
        private readonly HashSet<int> marks = new HashSet<int>();
        private bool haveCards, settled, advance;
        private int[] previous, ownedSignal;
        private string reason;
        // Level is corroboration, never an assignment to Round. A lower, stable
        // anchor can cover several unlocks when offers are delayed until death.
        private int anchorLevel, peakLevel, voteLevel, stableLevel;
        private long voteStart, voteLast, trustedAt, shortFirst;
        private readonly HashSet<int> shortMarks = new HashSet<int>();
        private bool levelCheck, pickedCheck;
        private int[] pickedIds;
        private readonly Queue<int[]> recentDeals = new Queue<int[]>();
        private static readonly Regex Bonus = new Regex(
            @"^(?:额外(?:的|一张|一次)?(?:卡|选卡|选择|强化|海克斯|符文)|奖励(?:卡|选卡|强化|海克斯)|再选一次|额外获得(?:强化|海克斯))");

        internal AutoRound() { Reset(); }

        internal void Reset()
        {
            Round = 0;
            reason = "全轮 · 缺少轮次依据";
            Hint = reason;
            observed = lastCards = lostAt = restartAt = verifyStart = -1;
            paused = 0;
            haveCards = singleAnchor = false;
            previous = null;
            recentDeals.Clear();
            ResetLevels();
            ClearPending();
            ClearGap();
        }

        internal void Seed(int round)
        {
            Reset();
            if (round < 1 || round > 4) return;
            Round = round;
            Hint = reason = "第 " + Round + " 轮 · 指定起点";
        }

        private void ClearPending()
        {
            firstCards = firstSignal = -1;
            settled = advance = false;
            signal = 0;
            ownedSignal = null;
            verifyIds = null;
            levelCheck = pickedCheck = false;
            pickedIds = null;
        }

        private void ClearGap()
        {
            lastSample = firstPlay = lastPlay = savedAt = returnedAt = -1;
            rejectedOnce = false;
            samples = 0;
            marks.Clear();
            shortMarks.Clear();
            shortFirst = -1;
        }

        internal void LostFocus(long nowMs)
        {
            if (nowMs < 0 || nowMs < observed) return;
            observed = nowMs;
            if (lostAt >= 0) return; // Repeated notices cannot renew a short interruption.
            lostAt = nowMs;
            ResetLevels();
            long active = nowMs - paused;
            // Save only a completed, recent battle interval. Never carry a pending
            // offer, its OCR evidence or a partial count across a loss of focus.
            bool qualified = EnoughPlay(lastPlay) && active - lastPlay <= ResumeWindow;
            ClearPending();
            ClearGap();
            if (qualified) savedAt = nowMs;
            Hint = reason;
        }

        private bool EnoughPlay(long now)
        {
            return haveCards && Round > 0 && Round < 4 && now - Math.Max(lastCards, restartAt) >= MinGap &&
                samples >= 6 && marks.Count >= 4 && lastPlay - firstPlay >= 20000;
        }

        private bool CanRevalidate(long now)
        {
            if (savedAt < 0 || returnedAt < 0) return false;
            if (returnedAt - savedAt <= ShortLoss && observed - savedAt <= ResumeWindow) return true;
            // A longer interruption or an expired immediate return needs independent,
            // changing play observations AFTER focus returns. Neither clock alone suffices.
            return observed - returnedAt <= RenewalLife && samples >= 6 && marks.Count >= 4 &&
                lastPlay - firstPlay >= FreshSpan && now - lastPlay <= FreshSpan;
        }

        private static int Digit(string s)
        {
            int n = "零一二三四".IndexOf(s[0]);
            return n >= 0 ? n : s[0] - '0';
        }

        private static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 96) return "";
            return Spaces.Replace(text, "").Replace('０','0').Replace('１','1').Replace('２','2')
                .Replace('３','3').Replace('４','4').Replace('／','/');
        }

        private static bool HeaderArea(ScanFrame f, OcrLine line)
        {
            if (line.Width <= 0 || line.Height <= 0 || f.Width <= 0 || f.Height <= 0) return true;
            double x = (line.X + line.Width * .5) / f.Width, y = (line.Y + line.Height * .5) / f.Height;
            return x >= .18 && x <= .82 && y >= 0 && y <= .48;
        }

        // 1..4 = explicit round, 5..8 = explicit selected count + 1,
        // 9..11 = partial visual estimate for a late start. -1 means contradictory.
        private static int Evidence(ScanFrame f, Scene scene, int[] cards, out int[] owned)
        {
            owned = null;
            int title = 0, count = 0;
            foreach (var line in f.Lines)
            {
                if (line == null) continue;
                string t = Clean(line.Text);
                var h = Heading.Match(t);
                if (h.Success && HeaderArea(f, line))
                {
                    int n = Digit(h.Groups[1].Value);
                    if (title != 0 && title != n) return -1;
                    title = n;
                }
                var p = PickCount.Match(t);
                if (!p.Success) p = PickLabel.Match(t);
                if (!p.Success) continue;
                int next = Digit(p.Groups[1].Value) + 1;
                if (count != 0 && count != next) return -1;
                count = next;
            }
            if (title != 0 && count != 0 && title != count) return -1;
            if (title != 0) return title;
            if (count != 0) return count + 4;
            if (scene.Owned == null || scene.Owned.Count < 1 || scene.Owned.Count > 3) return 0;
            var ids = scene.Owned.Where(id => id > 0 && !cards.Contains(id)).Distinct().OrderBy(id => id).ToArray();
            if (ids.Length != scene.Owned.Count) return 0;
            owned = ids;
            return 8 + ids.Length;
        }

        private void SamplePlay(ScanFrame f, long now, int level)
        {
            // A card layout without a complete title row is not a battle observation.
            if (f.CardLayout != 0 || (f.CardText != null && f.CardText.Count != 0))
            {
                BreakVotes();
                return;
            }
            if (Round < 1 || Round >= 4) return;
            // A stable lower level can precede a delayed first offer, but that
            // pre-offer time must never count as a separator between batches.
            bool sample = haveCards && (lastSample < 0 || now - lastSample >= 2000);
            if (!sample && level == 0 && voteLevel == 0) return;
            int mark = 17, rows = 0, kda = 0;
            foreach (var line in f.Lines)
            {
                if (line == null) continue;
                string t = Clean(line.Text);
                if (t.Length == 0) continue;
                if (NonPlay.IsMatch(t) || Heading.IsMatch(t) || (Kda.IsMatch(t) && ++kda >= 2))
                {
                    BreakVotes();
                    return;
                }
                // Keep only a transient change marker. No text, coordinates or frames are retained.
                mark = unchecked(mark * 31 + t.GetHashCode());
                rows++;
            }
            ReadLevel(now, level);
            if (!sample) return;
            lastSample = now;
            samples++;
            if (rows == 0) return;
            if (firstPlay < 0) firstPlay = now;
            lastPlay = now;
            if (marks.Count < 4) marks.Add(mark);
            if (shortFirst < 0) shortFirst = now;
            if (shortMarks.Count < 3) shortMarks.Add(mark);
        }

        private bool NewDeal(int[] ids)
        {
            // A reorder, one replacement or a lost fourth slot can all be the same offer.
            return previous != null &&
                Math.Min(ids.Length, previous.Length) - ids.Intersect(previous).Count() >= 2;
        }

        // Only a new offer after a proven play interval can skip the second observation.
        // Require independent current-frame support in EVERY slot, using client-area coordinates.
        private bool StrongOffer(ScanFrame f, Scene scene, int evidence)
        {
            int n = scene.Cards.Count;
            string status = scene.Status ?? "";
            if (f.CardLayout != n || f.Width < 320 || f.Height < 180 || f.Width > 32768 || f.Height > 32768 ||
                status.Contains("近似") || status.Contains("冲突") || status.Contains("未确认") ||
                status.Contains("仅识别") || status.Contains("演示") || status.Contains("待核")) return false;
            if (evidence > 0 && evidence != Round + 1 && evidence != Round + 5 && evidence != Round + 8)
                return false;
            if (scene.Owned != null && scene.Owned.Count > 0 &&
                (scene.Owned.Count != Round || scene.Owned.Distinct().Count() != Round ||
                 scene.Owned.Any(id => id <= 0 || scene.Cards.Any(c => c.Id == id)))) return false;

            var cards = scene.Cards.OrderBy(c => c.X).ToArray();
            var han = new int[n];
            double pitch = .34 * f.Height;
            if (f.CardText != null)
            {
                if (f.CardText.Count > 256) return false;
                foreach (var line in f.CardText)
                {
                    if (line == null || string.IsNullOrEmpty(line.Text) || line.Text.Length > 256 ||
                        line.X < 0 || line.Width <= 0 || line.Width > f.Width - line.X || line.Height <= 0 ||
                        line.Y < .42 * f.Height || line.Y + (double)line.Height > .62 * f.Height) continue;
                    double pos = (line.X + line.Width * .5 - f.Width * .5) / pitch + (n - 1) * .5;
                    int slot = (int)Math.Round(pos);
                    if (slot < 0 || slot >= n || Math.Abs(pos - slot) > .41 ||
                        Math.Abs(pos - slot) * pitch + line.Width * .5 > .17 * f.Height) continue;
                    han[slot] += line.Text.Count(ch => ch >= 0x3400 && ch <= 0x9fff);
                }
            }
            if (f.IconScores != null && f.IconScores.Keys.Any(k => k < n * 10 || k >= n * 10 + n)) return false;
            for (int i = 0; i < n; i++)
            {
                double cx = f.Width * .5 + (i - (n - 1) * .5) * pitch;
                if (!(Math.Abs(cards[i].X * f.Width - cx) <= .045 * f.Height)) return false;
                bool icon = false;
                Dictionary<int, float> scores;
                if (f.IconScores != null && f.IconScores.TryGetValue(n * 10 + i, out scores))
                {
                    if (scores == null || scores.Any(p => !(p.Value >= 0 && p.Value <= 1))) return false;
                    float match;
                    scores.TryGetValue(cards[i].Id, out match);
                    // Shared icons may tie the title. A strong different winner vetoes the shortcut.
                    if (scores.Values.Any(s => s >= .80f && s > match)) return false;
                    icon = match >= .80f && !scores.Values.Any(s => s < match && match - s < .025f);
                }
                if (han[i] < 6 && !icon) return false;
            }
            return true;
        }

        private void ResetLevels()
        {
            anchorLevel = peakLevel = 0;
            BreakVotes();
        }

        private void BreakVotes()
        {
            stableLevel = voteLevel = 0;
            voteStart = voteLast = trustedAt = shortFirst = -1;
            shortMarks.Clear();
        }

        private void ReadLevel(long now, int level)
        {
            if (voteLast >= 0 && now - voteLast > VerifyWindow)
            {
                stableLevel = voteLevel = 0;
                voteLast = -1;
            }
            if (level < 1 || level > 18) return;
            if (level != voteLevel)
            {
                stableLevel = 0; // A contrary read invalidates the old vote immediately.
                voteLevel = level;
                voteStart = now;
            }
            voteLast = now;
            if (now - voteStart < MinRepeat || level < peakLevel) return;
            stableLevel = peakLevel = level;
            trustedAt = now;
            if (anchorLevel == 0 && Round > 0 && level >= 3)
                anchorLevel = level;
        }

        private int NextUnlock { get { return 3 + Round * 4; } }

        private bool NewLevelDeal(int[] ids)
        {
            return NewDeal(ids) && !recentDeals.Any(row =>
                Math.Min(ids.Length, row.Length) - ids.Intersect(row).Count() < 2);
        }

        private void RememberDeal(int[] ids)
        {
            if (previous != null && previous.SequenceEqual(ids)) return;
            previous = ids;
            if (recentDeals.Count == 24) recentDeals.Dequeue();
            recentDeals.Enqueue(ids);
        }

        // A visible selection from the preceding offer is the only fast boundary
        // accepted without intervening play. A counter or a refresh is insufficient.
        private bool PickedPrevious(int[] owned)
        {
            return owned != null && previous != null && owned.Length == Round &&
                owned.Count(id => previous.Contains(id)) == 1;
        }

        private bool ShortPlay(long now)
        {
            return shortMarks.Count >= 3 && lastPlay - shortFirst >= 4000 &&
                now - lastPlay <= FreshSpan && !rejectedOnce;
        }

        internal void Observe(ScanFrame f, Scene scene, long nowMs)
        {
            Observe(f, scene, nowMs, 0);
        }

        internal void Observe(ScanFrame f, Scene scene, long nowMs, int level)
        {
            if (nowMs < 0 || nowMs <= observed) return;
            observed = nowMs;
            if (f == null || f.Lines == null || f.Lines.Count > 1024 || !string.IsNullOrEmpty(f.Error)
                || scene == null || scene.Cards == null)
            {
                LostFocus(nowMs);
                savedAt = -1;
                return;
            }
            if (lostAt >= 0)
            {
                long away = nowMs - lostAt;
                paused += away;
                if (away > ShortLoss) restartAt = nowMs - paused;
                if (away > MaxRenewLoss) savedAt = -1;
                returnedAt = nowMs;
                lostAt = -1;
            }
            if (savedAt >= 0 && nowMs - returnedAt > RenewalLife) savedAt = -1;
            nowMs -= paused;
            if ((scene.Status ?? "").Contains("冲突") ||
                (scene.Cards.Count > 0 && f.CardLayout != 0 && f.CardLayout != scene.Cards.Count))
            {
                BreakVotes();
                ClearPending();
                // One empty scene rejection is not a deal. Preserve a mature interval
                // only for a fresh two-frame check. Never keep a mixed or partial row.
                if (!rejectedOnce && scene.Cards.Count == 0 && !scene.Shop &&
                    (scene.Heroes == null || scene.Heroes.Count == 0) &&
                    ((EnoughPlay(lastPlay) && nowMs - lastPlay <= ResumeWindow) || CanRevalidate(nowMs)))
                    rejectedOnce = true;
                else ClearGap();
                Hint = reason + " · 布局或场景冲突";
                return;
            }
            if (scene.Shop || (scene.Heroes != null && scene.Heroes.Count > 0))
            {
                if (!scene.Shop) ResetLevels();
                else BreakVotes();
                ClearPending();
                Hint = reason;
                return;
            }

            var cards = scene.Cards;
            bool ignoreLevel = scene.Partial != null || scene.PracticeSurface || scene.DraftContext;
            if (ignoreLevel)
                BreakVotes();
            bool resume = advance && !levelCheck && !settled && nowMs - lastCards <= 3500;
            bool interruptedCheck = resume && verifyIds != null;
            if (cards.Count == 0)
            {
                var verifying = verifyIds;
                ClearPending();
                // A short OCR dropout restarts the stability check, not the entire battle gap.
                advance = resume;
                if (interruptedCheck) verifyIds = verifying;
                Hint = reason;
                SamplePlay(f, nowMs, ignoreLevel ? 0 : level);
                return;
            }
            if ((cards.Count != 3 && cards.Count != 4) || cards.Any(c => c == null || c.Id <= 0)
                || cards.Select(c => c.Id).Distinct().Count() != cards.Count)
            {
                // Incomplete detections can be rerolls. Do not accumulate a battle interval across them.
                BreakVotes();
                ClearPending();
                ClearGap();
                Hint = reason;
                return;
            }

            var ids = cards.Select(c => c.Id).OrderBy(id => id).ToArray();
            int[] owned;
            int evidence = Evidence(f, scene, ids, out owned);
            if (!ignoreLevel && evidence >= 0) ReadLevel(nowMs, level);
            bool bonus = (voteLevel > 0 || levelCheck) && (Bonus.IsMatch(scene.Status ?? "") ||
                (scene.Status ?? "").Contains("额外卡") ||
                f.Lines.Any(line => line != null && Bonus.IsMatch(Clean(line.Text))));
            bool blocked = bonus || (stableLevel > 0 && stableLevel < NextUnlock);
            // One high outlier cannot remove a recent confirmed lower-bound veto
            // from the original single-frame shortcut. Two new votes may clear it.
            bool below = trustedAt >= 0 && nowMs - trustedAt <= VerifyWindow && peakLevel < NextUnlock;
            bool crossing = !blocked && Round > 0 && Round < 4 && anchorLevel >= 3 &&
                anchorLevel < NextUnlock && voteLevel >= NextUnlock && voteLevel >= peakLevel;
            bool picked = crossing && PickedPrevious(owned);
            bool shortDeal = crossing && !singleAnchor && (ShortPlay(nowMs) || picked) &&
                (evidence == 0 || evidence > 4) && NewLevelDeal(ids) && StrongOffer(f, scene, evidence);
            bool freshGap = false;
            if (firstCards < 0 || nowMs - lastCards > MaxRepeat || (shortDeal && picked && !levelCheck && (!advance || settled)))
            {
                ClearPending();
                firstCards = nowMs;
                bool enoughPlay = EnoughPlay(nowMs) && (!rejectedOnce || nowMs - lastPlay <= ResumeWindow);
                bool returning = CanRevalidate(nowMs);
                advance = !blocked && !below && haveCards && Round > 0 && Round < 4 &&
                    (resume || enoughPlay || returning) && NewDeal(ids);
                freshGap = advance && enoughPlay && !rejectedOnce && !singleAnchor;
                if (!advance && shortDeal)
                {
                    levelCheck = advance = true;
                    pickedCheck = picked;
                    pickedIds = owned;
                    verifyIds = ids;
                    verifyStart = nowMs;
                }
                else if (advance && !freshGap && (returning || interruptedCheck || rejectedOnce || singleAnchor))
                {
                    verifyIds = ids;
                    if (!interruptedCheck) verifyStart = nowMs;
                }
                ClearGap();
            }
            if (blocked || (levelCheck && (!crossing || !ids.SequenceEqual(verifyIds) ||
                nowMs - verifyStart > VerifyWindow || !StrongOffer(f, scene, evidence) ||
                (pickedCheck && !picked) || ((owned == null) != (pickedIds == null)) ||
                (owned != null && !owned.SequenceEqual(pickedIds)))))
            {
                advance = levelCheck = pickedCheck = false;
                verifyIds = pickedIds = null;
            }
            if (verifyIds != null && (!ids.SequenceEqual(verifyIds) || nowMs - verifyStart > VerifyWindow))
            {
                // A returning old layout cancels the bridge. A different new layout
                // must start its own two-frame check rather than complete another one.
                advance = advance && NewDeal(ids) && nowMs - verifyStart <= VerifyWindow;
                verifyIds = advance ? ids : null;
                firstCards = nowMs;
                signal = 0;
                ownedSignal = null;
            }
            lastCards = nowMs;
            if (evidence != signal || (owned != null && !owned.SequenceEqual(ownedSignal ?? new int[0])))
            {
                firstSignal = nowMs;
                signal = evidence;
                ownedSignal = owned;
            }
            if (evidence < 0)
            {
                BreakVotes();
                advance = false;
                Hint = reason + " · 画面依据冲突";
                return;
            }
            // A very short opening can have one exact observation only. It never
            // increments the round. Require two strong, matching new observations
            // after a full play interval before advancing from this weaker baseline.
            if (!haveCards && Round > 0 && evidence == 0 && StrongOffer(f, scene, evidence))
            {
                haveCards = singleAnchor = true;
                RememberDeal(ids);
            }
            if (singleAnchor && advance && !StrongOffer(f, scene, evidence)) advance = false;
            if (freshGap && StrongOffer(f, scene, evidence))
            {
                Round++;
                settled = true;
                advance = false;
                RememberDeal(ids);
                Hint = reason = "第 " + Round + " 轮 · 依间隔推测";
                return;
            }
            bool needsEvidence = evidence > 0 && (evidence <= 4 || Round == 0);
            if (nowMs - firstCards < MinRepeat || (needsEvidence && nowMs - firstSignal < MinRepeat))
            {
                Hint = reason + " · 待复核";
                return;
            }

            // Bonus picks and delayed manual entries need not correspond to rounds.
            // A count can help an unknown start but cannot move an established round.
            if (evidence > 0 && (evidence <= 4 || (Round == 0 && evidence <= 8)))
            {
                int indicated = evidence <= 4 ? evidence : evidence - 4;
                if (indicated >= Round)
                {
                    Round = indicated;
                    reason = "第 " + Round + " 轮 · " + (evidence <= 4 ? "画面轮次" : "画面已选数量推测");
                }
            }
            else if (evidence > 8 && Round == 0)
            {
                Round = evidence - 7;
                reason = "第 " + Round + " 轮 · 可见已选推测，可能漏读";
            }
            else if (!settled && advance && NewDeal(ids) && (!levelCheck || stableLevel >= NextUnlock))
            {
                Round++;
                reason = "第 " + Round + " 轮 · " +
                    (levelCheck ? "依等级和新选卡推测" : "依选卡间隔推测");
            }
            settled = haveCards = true;
            if (anchorLevel == 0 && Round > 0 && stableLevel >= 3) anchorLevel = stableLevel;
            singleAnchor = false;
            if (levelCheck) advance = false;
            levelCheck = pickedCheck = false;
            verifyIds = pickedIds = null;
            RememberDeal(ids);
            Hint = reason;
        }
    }
}
