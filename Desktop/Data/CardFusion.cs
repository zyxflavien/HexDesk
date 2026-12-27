using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace HexDesk
{
    // Called after the shop/draft/conflict checks in VisionService.Analyze.
    // No pixels, identities or observations from previous frames enter the scorer.
    internal static class CardFusion
    {
        private sealed class Brief
        {
            internal string Text = "";
            internal double[] Matches,Margins;
        }
        internal static double[] Metrics(ScanFrame frame,bool margins)
        {
            Brief report;
            if(frame==null || !Reports.TryGetValue(frame,out report))return null;
            return margins?report.Margins:report.Matches;
        }
        private static readonly ConditionalWeakTable<ScanFrame, Brief> Reports =
            new ConditionalWeakTable<ScanFrame, Brief>();

        internal static string Summary(ScanFrame frame)
        {
            Brief report;
            return frame != null && Reports.TryGetValue(frame, out report) ? report.Text : "";
        }

        private sealed class Entry
        {
            internal int Id, Family, Size;
            internal string Name, Key, Stem;
            internal bool Ambiguous;
            internal double Weight;
        }

        private sealed class Lexicon
        {
            internal readonly List<Aug> Source;
            internal readonly Dictionary<int, Entry> Cards = new Dictionary<int, Entry>();
            internal readonly Dictionary<string, List<Entry>> Terms = new Dictionary<string, List<Entry>>();
            internal readonly HashSet<string> Titles = new HashSet<string>();

            internal Lexicon(List<Aug> source)
            {
                Source = source;
                foreach (var a in source)
                {
                    string key = Normalize(a.Name);
                    Cards.Add(a.Id, new Entry { Id = a.Id, Family = a.Id, Name = a.Name,
                        Key = key, Stem = key.TrimEnd('!') });
                    Titles.Add(key);
                }
                foreach (var a in source) Add(a.Id, a.IconGroup, a.Terms);
                foreach (var group in Cards.Values.GroupBy(c => c.Stem))
                    if (group.Count() > 1) foreach (var c in group) c.Ambiguous = true;
                foreach (var group in Cards.Values.GroupBy(c => c.Family))
                    foreach (var c in group) c.Size = group.Count();
                foreach (var term in Terms.Values)
                    foreach (var c in term) c.Weight += Weight(term.Count);
            }

            private void Add(int id, int family, string pairs)
            {
                Entry card;
                if (!Cards.TryGetValue(id, out card)) return;
                card.Family = family;
                for (int i = 0; i < pairs.Length; i += 2)
                {
                    string pair = pairs.Substring(i, 2);
                    List<Entry> list;
                    if (!Terms.TryGetValue(pair, out list)) Terms[pair] = list = new List<Entry>();
                    list.Add(card);
                }
            }

        }

        private static readonly object Gate = new object();
        private static Lexicon lexicon;
        private static Lexicon Dictionary()
        {
            lock (Gate)
            {
                var source = Book.Augments;
                if (lexicon == null || !ReferenceEquals(lexicon.Source, source)) lexicon = new Lexicon(source);
                return lexicon;
            }
        }

        // Veto only. A clear changed title or a different strong icon is
        // enough to invalidate history, never enough to confirm a new row.
        internal static bool ContradictsRow(ScanFrame f,int[] row)
        {
            var db=Dictionary();
            foreach(var l in f.Lines)
            {
                if(!Valid(l,f))continue;
                double y=CenterY(l)/f.Height;
                if(y<.36 || y>.47)continue;
                string name=Normalize(l.Text);
                if(!db.Titles.Contains(name))continue;
                for(int i=0;i<row.Length;i++)
                {
                    double x=f.Width*.5+(i-(row.Length-1)*.5)*.34*f.Height;
                    if(Math.Abs(CenterX(l)-x)<=.055*f.Height && db.Cards[row[i]].Key!=name)return true;
                }
            }
            foreach(var line in f.IconScores)
            {
                int i=line.Key-10*row.Length;
                if(i<0 || i>=row.Length || line.Value==null)return true;
                int family=IconFamily(row[i]);
                float known=0,other=0;
                foreach(var icon in line.Value)
                    if(IconFamily(icon.Key)==family)known=Math.Max(known,icon.Value);
                    else other=Math.Max(other,icon.Value);
                if(other>=.82f && other>=known+.05f)return true;
            }
            return false;
        }

        internal static int IconFamily(int id)
        {
            Entry card;
            return Dictionary().Cards.TryGetValue(id,out card) ? card.Family : id;
        }

        private static string Normalize(string raw, bool description = false)
        {
            const string from = "槍裝龍俠師鎖場擇聖備體選門陣營對戰張敵術劍衛靈擊護獲傷處層發動標種飛彈將當變額間總與時轉殺為強惡";
            const string into = "枪装龙侠师锁场择圣备体选门阵营对战张敌术剑卫灵击护获伤处层发动标种飞弹将当变额间总与时转杀为强恶";
            var b = new StringBuilder();
            foreach (char c in raw.Normalize(NormalizationForm.FormKC))
            {
                if (char.IsWhiteSpace(c)) continue;
                if (description && !(c >= '\u3400' && c <= '\u9fff')) { b.Append(' '); continue; }
                if (!char.IsLetterOrDigit(c) && c != '!') continue;
                int p = from.IndexOf(c);
                b.Append(p < 0 ? char.ToUpperInvariant(c) : into[p]);
            }
            return b.ToString();
        }

        private static double Weight(int frequency) { return 1.0 / Math.Sqrt(frequency); }

        // At most one edit. A two-character title cannot be repaired by one glyph.
        private static bool OneEdit(string a, string b)
        {
            if (Math.Min(a.Length, b.Length) < 3 || Math.Abs(a.Length - b.Length) > 1) return false;
            if (a.Length > b.Length) return OneEdit(b, a);
            int i = 0, j = 0, errors = 0;
            while (i < a.Length && j < b.Length)
            {
                if (a[i] == b[j]) { i++; j++; continue; }
                if (++errors > 1) return false;
                if (a.Length == b.Length) i++;
                j++;
            }
            return true;
        }

        private sealed class Slot
        {
            internal double X, PanelX, Top, CenterY;
            internal string Key = "";
            internal bool OddEnding, Variant, OutsideBody;
            internal readonly HashSet<string> Pairs = new HashSet<string>();
        }

        private sealed class Score
        {
            internal Entry Card;
            internal double Title, Body, Icon, Match, Margin, Hit;
            internal int Count;
            internal bool Exact, Supported, Accept, Strong, BodyLead, UniqueIcon, IconConflict;
            internal bool ConflictingBody, ConfirmedPlain, Opposed;
        }

        private static double CenterX(OcrLine l) { return l.X + l.Width * .5; }
        private static double CenterY(OcrLine l) { return l.Y + l.Height * .5; }

        private static bool Valid(OcrLine line, ScanFrame f)
        {
            return line != null && line.Text != null && line.Text.Length <= 256 &&
                line.X >= 0 && line.Y >= 0 && line.Width > 0 && line.Height > 0 &&
                line.Width <= f.Width - line.X && line.Height <= f.Height - line.Y;
        }

        // Native description strips are centered on each panel, not on the
        // possibly clipped title. Allow integer rounding at the crop edges.
        private static bool InBody(OcrLine line, Slot slot, double h)
        {
            return Math.Abs(CenterX(line) - slot.PanelX) + line.Width * .5 <= .123 * h + 1 &&
                line.Y >= .441 * h - 2 && line.Y + line.Height <= .594 * h + 1 &&
                line.Height >= .006 * h && line.Height <= .024 * h;
        }

        // Only a native panel layout may stand in for absent title anchors.
        // Icon keys are not proof that the panels exist.
        private static Slot[] Locate(ScanFrame f, Lexicon db, int n)
        {
            double h = f.Height;
            var slots = Enumerable.Range(0, n).Select(i => new Slot {
                X = f.Width * .5 + (i - (n - 1) * .5) * .34 * h
            }).ToArray();
            foreach (var slot in slots) slot.PanelX = slot.X;
            bool skippedBody = false;
            int shopHits = 0;
            var seenShop = new HashSet<string>();
            foreach (var l in f.Lines)
            {
                if (!Valid(l, f)) return null;
                string key = Normalize(l.Text);
                if (key.Length == 0) continue;
                if (key == "装备商店" || key == "商店" || key == "物品商店" ||
                    key.Contains("备战席") || key.Contains("选择英雄") ||
                    key.Contains("锁定英雄") || key.Contains("再来一局") || key.Contains("游戏结束") ||
                    key.StartsWith("已选")) return null;
                if ((key == "道具商店" || key == "推荐装备" || key == "所有装备" || key == "购买" ||
                     key == "出售" || key == "撤销" || key == "可合成" || key == "合成所需") &&
                    seenShop.Add(key) && ++shopHits >= 2) return null;
                double y = CenterY(l), x = CenterX(l);
                var slot = slots.FirstOrDefault(c => Math.Abs(c.X - x) <= .035 * h);
                if (slot == null || y < .36 * h || y > .47 * h || l.Height < .011 * h ||
                    l.Height > .039 * h || l.Width > .28 * h || l.Width < .02 * h)
                {
                    // Lower HUD labels cannot be titles or body evidence.
                    if (y < .68 * h && db.Titles.Contains(key)) return null;
                    continue;
                }
                // Native OCR may emit the very same box in Lines and CardText.
                // Its first line can fall inside the broad title search band.
                if (f.CardLayout == n && InBody(l, slot, h) && !db.Titles.Contains(key) &&
                    f.CardText != null && f.CardText.Any(t => t != null && t.X == l.X && t.Y == l.Y &&
                        t.Width == l.Width && t.Height == l.Height && t.Text == l.Text))
                {
                    skippedBody = true;
                    continue;
                }
                if (slot.Key.Length != 0 && (slot.Key != key || Math.Abs(slot.CenterY - y) > .005 * h))
                    return null;
                slot.Key = key;
                slot.Variant = l.Text.Any(c => "獲傷處層發動標種飛彈將當變額間總與時轉殺為強惡".Contains(c));
                slot.OddEnding = l.Text.TrimEnd().TrimEnd('?', '？', '！', '!', '。', '.', '|', '丨') !=
                    l.Text.TrimEnd().TrimEnd('！', '!');
                slot.Top = l.Y;
                slot.CenterY = y;
                slot.X = x;
            }
            var anchors = slots.Where(s => db.Titles.Contains(s.Key)).ToArray();
            bool native = f.CardLayout == n;
            if ((!native && anchors.Length < n - 1) || anchors.Select(c => c.Key).Distinct().Count() != anchors.Length)
                return null;
            double cy = anchors.Length > 0 ? anchors.Average(c => c.CenterY) : .41 * h;
            if (skippedBody && (cy < .38 * h || cy > .435 * h || f.Bench == null ||
                !VisionService.SafeRefresh(f))) return null;
            double top = anchors.Length > 0 ? anchors.Average(c => c.Top) : .398 * h;
            bool sparse = anchors.Length < n - 1;
            if (sparse && (cy < .38 * h || cy > .44 * h)) return null;
            if (slots.Any(s => s.Key.Length > 0 && (Math.Abs(s.CenterY - cy) > .014 * h ||
                Math.Abs(s.Top - top) > .016 * h))) return null;
            foreach (var s in slots) if (s.Key.Length == 0) { s.Top = top; s.CenterY = cy; }

            if (f.CardText != null)
            foreach (var l in f.CardText)
            {
                if (!Valid(l, f)) return null;
                if (sparse && (l.Y < .425 * h || l.Y + l.Height > .62 * h ||
                    l.Height < .005 * h || l.Height > .027 * h || l.Width > .26 * h)) continue;
                if (CenterY(l) < cy + .022 * h || CenterY(l) > .68 * h ||
                    l.Height > .05 * h || l.Width > .31 * h) continue;
                var slot = slots.FirstOrDefault(s => Math.Abs(CenterX(l) - s.X) + l.Width * .5 <= .163 * h);
                if (slot == null) continue;
                if (!InBody(l, slot, h)) slot.OutsideBody = true;
                string line = Normalize(l.Text, true);
                for (int i = 1; i < line.Length; i++)
                    if (line[i-1] != ' ' && line[i] != ' ') slot.Pairs.Add(line.Substring(i-1, 2));
            }
            return slots;
        }

        private static Score Evaluate(Slot slot, Lexicon db, Dictionary<int, float> icons)
        {
            var scores = db.Cards.ToDictionary(p => p.Key, p => new Score { Card = p.Value });
            double observed = 0;
            foreach (var pair in slot.Pairs)
            {
                List<Entry> docs;
                if (!db.Terms.TryGetValue(pair, out docs)) continue;
                double weight = Weight(docs.Count);
                observed += weight;
                foreach (var doc in docs) { scores[doc.Id].Hit += weight; scores[doc.Id].Count++; }
            }

            // Collapse references to the same image even if a sparse detector
            // reports just one member. Ties within a family are not icon evidence
            // for any particular name.
            var families = new Dictionary<int, double>();
            if (icons != null)
            foreach (var p in icons)
            {
                Entry card;
                if (!db.Cards.TryGetValue(p.Key, out card) || !(p.Value >= 0 && p.Value <= 1)) continue;
                double previous;
                families.TryGetValue(card.Family, out previous);
                families[card.Family] = Math.Max(previous, p.Value);
            }
            string stem = slot.Key.TrimEnd('!');
            foreach (var s in scores.Values)
            {
                var c = s.Card;
                s.Exact = slot.Key == c.Key && !slot.Variant && !(c.Ambiguous && slot.OddEnding);
                if (s.Exact) s.Title = c.Ambiguous && !slot.Key.EndsWith("!") ? .88 : 1;
                else if (stem == c.Stem) s.Title = .72;
                else if (!c.Ambiguous && OneEdit(stem, c.Stem)) s.Title = .68;
                if (s.Hit > 0)
                {
                    double precision = s.Hit / observed;
                    double coverage = s.Hit / Math.Max(5, Math.Min(15, c.Weight));
                    s.Body = Math.Min(1, s.Hit / 5) * (.65 * precision + .35 * Math.Min(1, coverage));
                }
                families.TryGetValue(c.Family, out s.Icon);
                s.Match = .50 * s.Title + .32 * s.Body + .18 * s.Icon;
            }

            var ranking = scores.Values.OrderByDescending(s => s.Match).Take(2).ToArray();
            var best = ranking[0];
            best.Margin = best.Match - ranking[1].Match;
            double other = families.Where(p => p.Key != best.Card.Family)
                .Select(p => p.Value).DefaultIfEmpty().Max();
            bool icon = best.Icon >= .70 && best.Icon >= other + .025;
            bool body = best.Count >= 3 && best.Body >= .48;
            bool distinctive = best.Count >= 5 && best.Body >= .72;
            bool near = best.Title >= .68;
            bool absent = stem.Length == 0 || (stem.Length == 1 && best.Card.Stem.Contains(stem));
            bool plainTwin = best.Card.Ambiguous && !slot.Key.EndsWith("!");
            // Preserve the single-column check. Multiple missing titles need
            // independent image and text winners, even for unique templates.
            best.Supported = (near && body && best.Match >= .49) ||
                (near && icon && best.Card.Size == 1 && best.Match >= .49 && observed < 2) ||
                (absent && distinctive && icon && best.Match >= .38);
            if (plainTwin && !best.Exact) best.Supported &= distinctive && icon;
            if (other >= .70 && other > best.Icon + .10) best.Supported = false;
            best.Accept = best.Exact ? best.Margin >= .07 :
                best.Supported && best.Margin >= .10;
            double runnerBody = scores.Values.Where(s => s != best).Max(s => s.Body);
            best.BodyLead = distinctive && best.Body - runnerBody >= .25;
            best.UniqueIcon = best.Card.Size == 1 && best.Icon >= .90 && best.Icon - other >= .08;
            best.IconConflict = other >= .70 && other > best.Icon + .10;
            best.Strong = best.BodyLead &&
                best.Icon >= .78 && best.Icon - other >= .05 && best.Margin >= .14;
            best.ConflictingBody = scores.Values.Any(s => s != best && s.Count >= 5 &&
                s.Body >= .72 && s.Body >= best.Body + .25);
            if(db.Titles.Contains(slot.Key))
            {
                var literal=scores.Values.First(s=>s.Card.Key==slot.Key);
                best.Opposed=scores.Values.Any(s=>s.Card.Family!=literal.Card.Family &&
                    s.Icon>=.82 && s.Icon>=literal.Icon+.08 &&
                    ((s.Count>=5 && s.Body>=.72 && s.Body>=literal.Body+.25) ||
                     (literal.Card.Ambiguous && literal.Card.Stem==s.Card.Stem)));
            }
            // A plain title is not proof of missing punctuation. It can only
            // disambiguate a *different* image family with same-frame text.
            best.ConfirmedPlain = plainTwin && best.Exact && best.Count > 0 &&
                best.Icon >= .82 && best.Icon - other >= .08 && best.Margin >= .18 &&
                scores.Values.Where(s => s != best && s.Card.Stem == best.Card.Stem)
                    .All(t => t.Card.Family != best.Card.Family && t.Count == 0);
            return best;
        }

        internal sealed class Column
        {
            internal int Exact, Extra, HudAnchor, HudProof;
            internal bool Conflict, Alone, WeakTitle;
            internal float X,Y,Center;
        }

        // Only for the current partial overlay. Never reuse the diagnostics
        // cache as evidence: ScanFrame and its collections are mutable.
        internal static Column[] Columns(ScanFrame f)
        {
            int n=f.CardLayout;
            if ((n!=3 && n!=4) || f.CardText.Count==0 || f.IconScores==null ||
                f.IconScores.Any(p=>p.Key<10*n || p.Key>=11*n || p.Value==null || p.Value.Count>512 ||
                    p.Value.Any(v=>v.Key<=0 || !(v.Value>=0 && v.Value<=1)))) return null;
            var db=Dictionary();
            if(db.Cards.Count<2)return null;
            var slots=Locate(f,db,n);
            if(slots==null)return null;
            var columns=new Column[n];
            for(int i=0;i<n;i++)
            {
                var s=slots[i];
                Dictionary<int,float> icons;
                f.IconScores.TryGetValue(n*10+i,out icons);
                var r=Evaluate(s,db,icons);
                var c=columns[i]=new Column();
                c.Conflict=r.ConflictingBody || r.Opposed || (db.Titles.Contains(s.Key) && r.Card.Key!=s.Key);
                if(c.Conflict || s.OutsideBody || s.OddEnding || s.Variant ||
                    Math.Abs(s.X-s.PanelX)>.027*f.Height || s.CenterY<.382*f.Height ||
                    s.CenterY>.438*f.Height || !r.Accept) continue;
                // Separate from the overlay. A stable position can anchor a
                // row without granting its ID for a later shared HUD icon.
                if((!r.Card.Ambiguous || (r.Exact && s.Key.EndsWith("!"))) &&
                    !r.IconConflict && r.Title>=.68 && r.Match>=.65 && r.Margin>=.20)
                {
                    c.HudAnchor=r.Card.Id;
                    if(r.Exact && !r.Card.Ambiguous && (r.BodyLead || r.UniqueIcon))c.HudProof=r.Card.Id;
                }
                if(r.Exact)
                {
                    if(r.ConfirmedPlain) c.Exact=r.Card.Id;
                    if(!r.Card.Ambiguous && r.Strong && r.Match>=.86 && r.Icon>=.82)
                    {
                        c.Exact=r.Card.Id;
                        c.Alone=true;
                    }
                }
                else if(r.Strong && !r.Card.Ambiguous && !db.Titles.Contains(s.Key) &&
                    (s.Key.Length==0 || r.Title>=.68))
                {
                    c.Extra=r.Card.Id;
                    c.WeakTitle=s.Key.Length!=0;
                    c.X=(float)(s.PanelX/f.Width);
                    c.Y=(float)(s.Top/f.Height-.055);
                    c.Center=(float)(s.CenterY/f.Height);
                }
            }
            return columns;
        }

        // Do not award extra title points for a two-glyph OCR fragment. It
        // must independently win by the stricter body and icon margins, with
        // exact anchors everywhere else and no competing dictionary title.
        private static bool CorroboratedFragment(Score score, Slot slot, Lexicon db)
        {
            string key = slot.Key, name = score.Card.Stem;
            if (!score.Strong || score.Match < .38 || score.Title != 0 || score.Card.Ambiguous ||
                slot.OutsideBody || slot.OddEnding || key.Length != 2 || key.Contains("!") ||
                db.Titles.Contains(key)) return false;
            if (name.Length == 2) return (name[0] == key[0]) != (name[1] == key[1]);
            return name.Length > 2 && (name.StartsWith(key, StringComparison.Ordinal) ||
                name.EndsWith(key, StringComparison.Ordinal));
        }

        private static string Describe(Score s, int index)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0}列 {1:0.00} 差{2:0.00} 名{3:0.00} 文{4:0.00} 图{5:0.00}{6}{7}",
                index + 1, s.Match, s.Margin, s.Title, s.Body, s.Icon,
                s.Icon > 0 && s.Card.Size > 1 ? "同图" : "", s.Accept ? "" : "待核");
        }

        internal static void Apply(ScanFrame frame, Scene scene)
        {
            if (frame == null) return;
            var brief = Reports.GetValue(frame, ignored => new Brief());
            brief.Text = "";
            brief.Matches=brief.Margins=null;
            if (scene == null || frame.Lines == null || frame.Lines.Count > 1024 ||
                (frame.CardText != null && frame.CardText.Count > 256) || !string.IsNullOrEmpty(frame.Error) ||
                frame.Width < 320 || frame.Width > 32768 || frame.Height < 180 || frame.Height > 32768 ||
                frame.Width < 1.4 * frame.Height || (frame.Bench != null && frame.Bench.Count != 0) ||
                scene.Shop || scene.Heroes == null || scene.Heroes.Count != 0 ||
                scene.Owned == null || scene.Owned.Count != 0 || scene.Cards == null ||
                (scene.Cards.Count != 0 && scene.Cards.Count != 3 && scene.Cards.Count != 4) ||
                (scene.Status ?? "").Contains("冲突") || (scene.Status ?? "").Contains("演示")) return;
            var db = Dictionary();
            if (db.Cards.Count < 2) return;
            int n = scene.Cards.Count;
            if (frame.CardLayout != 0)
            {
                if ((frame.CardLayout != 3 && frame.CardLayout != 4) || (n != 0 && n != frame.CardLayout))
                    return;
                n = frame.CardLayout;
            }
            if (frame.IconScores != null)
            foreach (int key in frame.IconScores.Keys)
            {
                int count = key / 10;
                if ((count != 3 && count != 4) || key % 10 >= count || (n != 0 && n != count)) return;
                n = count;
            }
            try
            {
                Slot[] slots = n == 0 ? Locate(frame, db, 3) ?? Locate(frame, db, 4) : Locate(frame, db, n);
                if (slots == null) return;
                n = slots.Length;
                var results = new Score[n];
                for (int i = 0; i < n; i++)
                {
                    Dictionary<int, float> icons = null;
                    if (frame.IconScores != null) frame.IconScores.TryGetValue(n * 10 + i, out icons);
                    results[i] = Evaluate(slots[i], db, icons);
                }
                int uncertain = results.Count(r => !r.Exact);
                if (uncertain == 1 && scene.Cards.Count == 0 && frame.CardLayout == n &&
                    frame.Bench != null && results.All(r => !r.Exact || r.Accept))
                {
                    int i = Array.FindIndex(results, r => !r.Exact);
                    var fragment = results[i];
                    if (!fragment.Accept && CorroboratedFragment(fragment, slots[i], db) && VisionService.SafeRefresh(frame))
                        fragment.Accept = fragment.Supported = true;
                }
                if (uncertain > 1)
                    foreach (var r in results)
                        if (!r.Exact) r.Accept &= frame.CardLayout == n && r.Strong;
                brief.Matches=results.Select(r=>r.Match).ToArray();
                brief.Margins=results.Select(r=>r.Margin).ToArray();
                brief.Text = "匹配度 · " + string.Join(" / ", results.Select((s,i) => Describe(s,i)));
                bool existing = scene.Cards.Count == n;
                // A transition can leave a geometrically perfect old title
                // over a new description and icon. A single sparse or shared
                // icon cannot overrule the text. Do not silently substitute
                // another unrelated winner in the disagreement either.
                if(frame.CardLayout==n && frame.IconScores!=null && frame.IconScores.Count==n &&
                    frame.IconScores.Values.All(v=>v!=null && v.Count!=0))
                for(int i=0;i<n;i++)
                {
                    var slot=slots[i];
                    var r=results[i];
                    if(slot.OutsideBody)continue;
                    bool exactOther=db.Titles.Contains(slot.Key) && slot.Key!=r.Card.Key;
                    bool repair=exactOther && r.Card.Ambiguous && r.Card.Stem==slot.Key && r.Accept && r.Supported;
                    if(repair || (!r.Opposed && !(exactOther && r.Strong)))continue;
                    scene.Cards.Clear();
                    scene.Status="未确认场景，请手动核对";
                    return;
                }
                if (existing)
                {
                    // Preserve confirmed geometry and labels. Only a punctuation
                    // collision can replace an already accepted exact title.
                    for (int i = 0; i < n; i++)
                    {
                        var old = scene.Cards[i];
                        Entry prior;
                        if (old == null || !db.Cards.TryGetValue(old.Id, out prior) ||
                            Math.Abs(old.X * frame.Width - slots[i].X) > .035 * frame.Height) return;
                        var r = results[i];
                        // Vision drops question marks and damaged punctuation.
                        // A damaged twin is not an exact match to the plain name.
                        if (prior.Ambiguous && slots[i].OddEnding && prior.Stem == slots[i].Key.TrimEnd('!') &&
                            !(r.Accept && r.Supported && r.Card.Stem == prior.Stem))
                        {
                            scene.Cards = new List<SeenCard>();
                            scene.Status = "同名卡标点未确认，请手动核对";
                            return;
                        }
                        if (prior.Id == r.Card.Id) continue;
                        if (!prior.Ambiguous || prior.Stem != r.Card.Stem || !r.Supported ||
                            !r.Accept || slots[i].Key.EndsWith("!")) return;
                    }
                    if (scene.Cards.Select(c => c.Id).SequenceEqual(results.Select(r => r.Card.Id))) return;
                }
                if (results.Any(r => !r.Accept) || uncertain == 0 ||
                    results.Select(r => r.Card.Id).Distinct().Count() != n) return;
                // All columns are committed atomically. Never publish a subset or
                // fabricate a fresh exact scene for the partial-layout cache.
                var confirmed = new List<SeenCard>();
                for (int i = 0; i < n; i++)
                    confirmed.Add(new SeenCard { Id = results[i].Card.Id, Label = results[i].Card.Name,
                        X = (float)(slots[i].X / frame.Width), Y = (float)(slots[i].Top / frame.Height - .055) });
                scene.Cards = confirmed;
                scene.Status = "识别到 " + n + " 张候选 · 同帧融合近似匹配，请核对";
            }
            catch (ArgumentException) { brief.Text = ""; } // Malformed Unicode: leave the original scene alone.
        }
    }
}
