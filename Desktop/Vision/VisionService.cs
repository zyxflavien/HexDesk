using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HexDesk
{
    public sealed class SeenCard
    {
        public int Id;
        public float X, Y;
        public string Label = "";
        internal float TitleCenter;
    }

    internal sealed class DraftLabel
    {
        internal int Id,Left,Top,Right,Bottom;
        internal int SidebarSlot=-1;
    }

    public sealed class Scene
    {
        public List<SeenCard> Cards = new List<SeenCard>();
        public List<int> Heroes = new List<int>();
        internal int[] BenchSlots = new int[10];
        internal int DraftWidth,DraftHeight;
        internal DraftLabel[] Choices = Array.Empty<DraftLabel>();
        internal int FocusHero;
        internal bool DraftEstimate;
        internal bool PresentationOnly,DraftContext,StrongDraft,Choosing,LockedDraft,Stabilized,PickButtonAndHeader,RecheckingChoices;
        internal DraftLabel[] CenterNames=Array.Empty<DraftLabel>();
        internal Scene WithChoices(DraftLabel[] rows)
        {
            var copy=(Scene)MemberwiseClone();
            copy.Heroes=Heroes.Union(rows.Select(x=>x.Id)).ToList();
            copy.PresentationOnly=true;
            copy.BenchSlots=(int[])BenchSlots.Clone();
            copy.Choices=rows;
            copy.FocusHero=0;
            return copy;
        }
        internal DraftLabel[] Sidebar=Array.Empty<DraftLabel>();
        // Presentation only. Never feed an earlier name to the identity or review panels.
        internal int[] RecentSidebar=Array.Empty<int>();
        internal DraftLabel[] Obstacles = Array.Empty<DraftLabel>();
        public List<int> Owned = new List<int>();
        public bool Shop;
        public string Status = "";
        internal PartialLayout Partial;
        internal bool PracticeSurface;
    }

    // Missing positions never carry an ID, label or statistic.
    internal sealed class PartialLayout
    {
        private readonly int width, height;
        private readonly SeenCard[] observed;
        internal readonly float Pitch;
        internal readonly int Columns;
        internal readonly bool Independent;
        internal readonly bool Isolated;
        private readonly WeakReference<ScanFrame> source;
        internal bool From(ScanFrame frame)
        {
            ScanFrame original;
            return source.TryGetTarget(out original) && original==frame;
        }
        internal PartialLayout(ScanFrame frame,float pitch,List<SeenCard> cards,int columns,bool independent)
            : this(frame,pitch,cards,columns,independent,false) {}
        internal PartialLayout(ScanFrame frame,float pitch,List<SeenCard> cards,int columns,bool independent,bool isolated)
        {
            Isolated=isolated;
            source=new WeakReference<ScanFrame>(frame);
            width = frame.Width;
            height = frame.Height;
            Pitch = pitch;
            Columns=columns;
            Independent=independent;
            observed = cards.Select(c => new SeenCard { Id = c.Id, X = c.X, Y = c.Y, Label = c.Label,
                TitleCenter=c.TitleCenter }).ToArray();
        }

        internal bool Valid(Scene scene, int w, int h)
        {
            return w == width && h == height && scene!=null && scene.Partial==this &&
                (Columns==3 || Columns==4) && Pitch>0 && Pitch<1 &&
                observed.Length>=(Independent && Isolated?1:2) && observed.Length<Columns && scene.Cards!=null &&
                scene.Cards.Count==observed.Length && scene.Owned!=null && scene.Owned.Count == 0 &&
                scene.Heroes!=null && scene.Heroes.Count==0 && !scene.Shop &&
                scene.Cards.Select((c, i) => c != null && c.Id == observed[i].Id && c.X == observed[i].X &&
                    c.Y == observed[i].Y && c.TitleCenter==observed[i].TitleCenter && c.Label == observed[i].Label).All(ok => ok);
        }
    }

    public static class VisionService
    {
        // Keep exclamation marks: the snapshot contains two different 罪恶快感 entries.
        private static string Key(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length);
            const string variants = "槍裝龍俠師鎖場擇聖備體選門陣營對戰張敵術劍衛靈擊護";
            const string normalized = "枪装龙侠师锁场择圣备体选门阵营对战张敌术剑卫灵击护";
            foreach (char c in value.Normalize(NormalizationForm.FormKC))
            {
                if (!char.IsLetterOrDigit(c) && c != '!') continue;
                int index = variants.IndexOf(c);
                sb.Append(index < 0 ? char.ToUpperInvariant(c) : normalized[index]);
            }
            return sb.ToString();
        }

        private sealed class Lexicon
        {
            internal readonly Dictionary<string, int> Heroes = new Dictionary<string, int>();
            internal readonly Dictionary<string, int> Canonical = new Dictionary<string, int>();
            internal readonly Dictionary<string, int> Cards = new Dictionary<string, int>();
            internal readonly Dictionary<int, string> Names = new Dictionary<int, string>();

            private static void Add(Dictionary<string, int> map, string value, int id)
            {
                string key = Key(value);
                if (key.Length == 0) return;
                int prior;
                map[key] = map.TryGetValue(key, out prior) && prior != id ? -1 : id;
            }

            internal Lexicon()
            {
                foreach (var aug in Book.Augments)
                {
                    Names[aug.Id] = aug.Name;
                    Add(Cards, aug.Name, aug.Id);
                }
                foreach (var hero in Book.Heroes)
                {
                    Add(Heroes, hero.Name, hero.Id);
                    Add(Canonical, hero.Name, hero.Id);
                    Add(Canonical, hero.Title, hero.Id);
                    Add(Heroes, hero.Title, hero.Id);
                    Add(Heroes, hero.Title + hero.Name, hero.Id);
                    Add(Heroes, hero.Name + hero.Title, hero.Id);
                    foreach (var alias in (hero.Alias ?? "").Split(' ', ',', '，', '|', '/', ';', '、'))
                        if (alias.Length >= 2) Add(Heroes, alias, hero.Id);
                }
            }

            // Only a single substitution in a long title, never repair punctuation
            // that distinguishes entries. Geometry and other exact cards must agree.
            internal int Match(string key, out bool repaired)
            {
                int id;
                repaired = false;
                if (Cards.TryGetValue(key, out id)) return id;
                if (key.Length < 4 || key.Length > 20 || key.Contains("!")) return -1;
                id = -1;
                foreach (var p in Cards)
                {
                    if (p.Key.Length != key.Length || p.Key.Contains("!") || p.Value <= 0) continue;
                    int errors = 0;
                    for (int i = 0; i < key.Length && errors < 2; i++)
                        if (p.Key[i] != key[i]) errors++;
                    if (errors != 1) continue;
                    if (id > 0 && p.Value != id) return -1;
                    id = p.Value;
                }
                repaired = id > 0;
                return id;
            }
        }

        private sealed class Box
        {
            internal string Text, Token;
            internal int Left, Top, Right, Bottom;
            internal int Height { get { return Bottom - Top; } }
            internal float X { get { return (Left + Right) * .5f; } }
            internal float Y { get { return (Top + Bottom) * .5f; } }
        }

        private static readonly string[] OwnedHeaders =
        {
            "已选择的强化符文", "已选强化符文", "已有强化符文", "已获得强化符文", "我的强化符文",
            "已选海克斯", "已有海克斯", "我的海克斯", "已选择", "已选", "已拥有", "已获得", "已有"
        };

        private static bool IsOwned(string token)
        {
            return OwnedHeaders.Any(h => token.StartsWith(h, StringComparison.Ordinal));
        }

        private static bool IsAligned(Box a, Box b)
        {
            return Math.Abs(a.Y - b.Y) <= Math.Max(2, Math.Min(a.Height, b.Height) * .48)
                && Math.Max(a.Height, b.Height) <= Math.Min(a.Height, b.Height) * 2;
        }

        // Join adjacent fragments on a baseline only if the resulting full
        // string exists in the dictionary. Never search inside a paragraph.
        private static List<Box> Join(List<Box> boxes, Lexicon lex)
        {
            var result = new List<Box>();
            var used = new HashSet<Box>();
            var sorted = boxes.OrderBy(b => b.Left).ToList();
            for (int i = 0; i < sorted.Count; i++)
            {
                Box first = sorted[i];
                if (used.Contains(first)) continue;
                Box best = first;
                if (first.Token.Length <= 12 && !IsOwned(first.Token))
                {
                    var path = new List<Box> { first };
                    string key = first.Token;
                    int take = 1;
                    for (int j = i + 1; j < sorted.Count && key.Length <= 12 && path.Count < 12; j++)
                    {
                        var b = sorted[j];
                        int gap = b.Left - path.Last().Right;
                        if (gap > first.Height * .85) break;
                        if (gap < -first.Height * .2 || used.Contains(b) || !IsAligned(first, b)) continue;
                        key += b.Token;
                        path.Add(b);
                        if (!lex.Cards.ContainsKey(key) && !lex.Heroes.ContainsKey(key)) continue;
                        best = new Box { Token = key, Text = key, Left = first.Left, Right = b.Right,
                            Top = path.Min(p => p.Top), Bottom = path.Max(p => p.Bottom) };
                        take = path.Count;
                    }
                    foreach (var part in path.Take(take)) used.Add(part);
                }
                result.Add(best);
            }
            return result.OrderBy(b => b.Top).ThenBy(b => b.Left).ToList();
        }

        private static List<Box> Boxes(ScanFrame f, Lexicon lex)
        {
            var boxes = new List<Box>();
            foreach (var l in f.Lines)
            {
                if (l == null || string.IsNullOrWhiteSpace(l.Text) || l.Text.Length > 256 ||
                    l.Width < 2 || l.Height < 3 || l.X < 0 || l.Y < 0 ||
                    l.Width > f.Width - l.X || l.Height > f.Height - l.Y) continue;
                string token = Key(l.Text);
                if (token.Length == 0) continue;
                var box = new Box { Text = l.Text, Token = token, Left = l.X, Right = l.X + l.Width,
                    Top = l.Y, Bottom = l.Y + l.Height };
                if (!boxes.Any(b => b.Token == token && Math.Abs(b.X - box.X) < box.Height * .4 && IsAligned(b, box)))
                    boxes.Add(box);
            }
            return Join(boxes, lex);
        }

        private static void ReadOwned(List<Box> boxes, Lexicon lex, Scene scene)
        {
            var marked = new HashSet<Box>();
            foreach (var header in boxes.Where(b => IsOwned(b.Token)))
            {
                marked.Add(header);
                var prefix = OwnedHeaders.First(h => header.Token.StartsWith(h, StringComparison.Ordinal));
                int id;
                string suffix = header.Token.Substring(prefix.Length);
                if (suffix.Length > 0)
                {
                    if (lex.Cards.TryGetValue(suffix, out id) && id > 0) scene.Owned.Add(id);
                    else
                    {
                        foreach (var item in header.Text.Split('：', ':', '、', ',', '，', '/', '|', ';', '；'))
                            if (lex.Cards.TryGetValue(Key(item), out id) && id > 0) scene.Owned.Add(id);
                    }
                    continue;
                }
                // Follow a short, contiguous row to the right, or a list below.
                Box last = header;
                foreach (var b in boxes.Where(b => b.Left >= header.Right && IsAligned(header, b)).OrderBy(b => b.Left))
                {
                    if (b.Left - last.Right > header.Height * 4 || !lex.Cards.TryGetValue(b.Token, out id) || id <= 0) break;
                    marked.Add(b);
                    scene.Owned.Add(id);
                    last = b;
                }
                if (last != header) continue;
                foreach (var b in boxes.Where(b => b.Top >= header.Bottom &&
                    Math.Abs(header.Left - b.Left) <= header.Height))
                {
                    if (b.Top - last.Bottom > header.Height * 1.6 || !lex.Cards.TryGetValue(b.Token, out id) || id <= 0) break;
                    marked.Add(b);
                    scene.Owned.Add(id);
                    last = b;
                }
            }
            boxes.RemoveAll(marked.Contains);
            scene.Owned = scene.Owned.Distinct().ToList();
            if (scene.Owned.Count>Book.MaxOwned) scene.Owned.Clear();
        }

        private sealed class Hit
        {
            internal Box Box;
            internal int Id;
            internal bool Repaired;
        }

        private static void ReadCards(ScanFrame f, List<Box> boxes, Lexicon lex, Scene scene)
        {
            // Three adjacent titles of a four-slot panel can look centered
            // on wide displays. The panel count wins over this sub-row.
            int columns=LayoutColumns(f);
            var hits = new List<Hit>();
            foreach (var b in boxes)
            {
                if (b.Y < .12 * f.Height || b.Y > .81 * f.Height || b.X < .055 * f.Width ||
                    b.X > .945 * f.Width || b.Height > .1 * f.Height || b.Right - b.Left > .33 * f.Width) continue;
                bool repaired;
                int id = lex.Match(b.Token, out repaired);
                if (id > 0) hits.Add(new Hit { Box = b, Id = id, Repaired = repaired });
            }

            // Evaluate entire rows. Do not select a convenient subset of a
            // five-column list or choose between two plausible rows.
            var rows = new List<List<Hit>>();
            foreach (var seed in hits)
            {
                float dy = Math.Min(.045f * f.Height, Math.Max(.018f * f.Height, seed.Box.Height * 1.35f));
                var row = hits.Where(h => Math.Abs(h.Box.Y - seed.Box.Y) <= dy).OrderBy(h => h.Box.X).ToList();
                if ((columns!=0 && row.Count!=columns) || row.Count < 3 || row.Count > 4 || row.Count(h => h.Repaired) > 1 ||
                    row.Select(h => h.Id).Distinct().Count() != row.Count ||
                    row.Max(h => h.Box.Height) > row.Min(h => h.Box.Height) * 2 ||
                    row.Any(h => scene.Owned.Contains(h.Id))) continue;
                float left = row.First().Box.X, right = row.Last().Box.X;
                float step = (right - left) / (row.Count - 1);
                // With no native marker, a missing edge of the standard
                // four-column row is still recognizable by its half-step
                // displacement. Do not record, compare or shortcut it as three.
                if (columns==0 && row.Count==3 && Math.Abs(step-.34*f.Height)<.025*f.Height &&
                    Math.Abs(Math.Abs(left+right-f.Width)-step)<.055*f.Height &&
                    row.All(t=>Math.Abs(t.Box.Y-.41*f.Height)<.03*f.Height)) continue;
                if (Math.Abs((left + right) * .5f - .5f * f.Width) > .085f * f.Width ||
                    step < .09 * f.Width || step > .36 * f.Width) continue;
                bool aligned = true;
                for (int j = 1; j < row.Count; j++)
                {
                    Box a = row[j - 1].Box, b = row[j].Box;
                    if (a.Right > b.Left || Math.Abs(b.X - a.X - step) > .25 * step) aligned = false;
                }
                if (aligned && !rows.Any(r => r.SequenceEqual(row))) rows.Add(row);
            }
            if (rows.Count != 1) return;
            foreach (var h in rows[0])
            {
                // Place each strip above the printed title, preserving its horizontal centre.
                scene.Cards.Add(new SeenCard { Id = h.Id, Label = lex.Names[h.Id],
                    TitleCenter = h.Box.Y / f.Height,
                    X = h.Box.X / f.Width, Y = Math.Max(.065f, (float)h.Box.Top / f.Height - .055f) });
            }
            scene.Status = "识别到 " + scene.Cards.Count + " 张候选" +
                (rows[0].Any(h => h.Repaired) ? " · 含一处近似匹配，请核对" : "");
        }

        private static Scene Closed(string message) { return new Scene { Status = message }; }

        // Some drafts display only player slots. A sparse numbered column
        // confirms the stage, but cannot supply hero identities on its own.
        private static bool OpponentColumn(List<Box> boxes, ScanFrame f)
        {
            var slots = boxes.Where(b => b.X > f.Width * .75 &&
                b.Token.Length == 3 && b.Token.StartsWith("对手", StringComparison.Ordinal) &&
                b.Token[2] >= '1' && b.Token[2] <= '5').OrderBy(b => b.Y).ToList();
            if (slots.Count < 3 || slots.Count > 5 || slots.Max(b => b.X) - slots.Min(b => b.X) > .05 * f.Width)
                return false;
            for (int i = 1; i < slots.Count; i++)
            {
                int gap = slots[i].Token[2] - slots[i - 1].Token[2];
                if (gap <= 0) return false;
                float step = (slots[i].Y - slots[i - 1].Y) / gap;
                if (step < .06 * f.Height || step > .2 * f.Height) return false;
            }
            return true;
        }

        private static string CentralName(Box b, ScanFrame f, Lexicon lex)
        {
            // A card border sometimes joins a title as a horizontal stroke.
            if (b.Token.Length >= 4 && b.Token[0] == '一' && b.X > f.Width * .2 && b.X < f.Width * .8 &&
                b.Height >= .02 * f.Height && b.Right - b.Left >= b.Height * b.Token.Length &&
                !lex.Heroes.ContainsKey(b.Token)) return b.Token.Substring(1);
            return b.Token;
        }

        // The large header can be lost when a badge overlaps it. Require a
        // coherent row of three *distinct* heroes plus game and draft cues.
        private static bool DraftRow(List<Box> boxes, ScanFrame f, Lexicon lex, out Box border,out Box[] candidates)
        {
            border = null;
            candidates=Array.Empty<Box>();
            Box[] first=null;
            var names = boxes.Where(b => b.Left >= f.Width * .222 && b.Right <= f.Width * .81 &&
                b.Y > f.Height * .2 && b.Y < f.Height * .75 &&
                b.Token.Length >= 2 && lex.Heroes.ContainsKey(CentralName(b, f, lex)) &&
                lex.Heroes[CentralName(b, f, lex)] > 0).ToList();
            foreach (var b in names)
            {
                var row = names.Where(n => Math.Abs(b.Y - n.Y) <= f.Height * .06).OrderBy(n => n.X).ToList();
                if (row.Count != 3 || row.Select(n => lex.Heroes[CentralName(n, f, lex)]).Distinct().Count() != 3 ||
                    row.Count(n => !lex.Heroes.ContainsKey(n.Token)) > 1) continue;
                float span = row[2].X - row[0].X;
                if (span >= f.Width * .23 && Math.Abs((row[0].X + row[2].X) / 2 - row[1].X) < span * .15)
                {
                    if(first!=null && !first.SequenceEqual(row)) return true; // ambiguous placement
                    first=row.ToArray();
                }
            }
            if(first==null) return false;
            candidates=first;
            border=first.FirstOrDefault(n=>!lex.Heroes.ContainsKey(n.Token));
            return true;
        }

        // A small sidebar label can be merged into the player's statistics.
        // Only accept one full, delimited hero title in a recognised stat row.
        private static int DraftHero(Box b, int width, Lexicon lex)
        {
            int id;
            if (lex.Heroes.TryGetValue(b.Token, out id)) return id;
            if (b.Right > width * .32 || !b.Token.StartsWith("个人近", StringComparison.Ordinal) ||
                b.Text.IndexOfAny(new[] { '%', '％', '|', '丨', '｜' }) < 0 || !b.Token.Any(char.IsDigit)) return -1;
            int candidate = -1;
            var separators = new[] { '%', '％', '|', '丨', '｜', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' };
            foreach (var part in b.Text.Normalize(NormalizationForm.FormKC).Split(separators))
            {
                string token = Key(part);
                if (token.Length < 3 || !lex.Heroes.TryGetValue(token, out id) || id <= 0) continue;
                if (candidate > 0 && id != candidate) return -1;
                candidate = id;
            }
            return candidate;
        }


        // The title line sits above a second, player-controlled line. Map the
        // observed title to the five physical rows, never its index among hits.
        // No alias, repaired title, embedded stat, portrait or previous frame
        // can establish an inline label.
        private static DraftLabel[] SidebarRows(List<Box> boxes,ScanFrame frame,Lexicon lex)
        {
            double w=frame.Width,h=frame.Height;
            var found=new List<DraftLabel>();
            var disputed=new HashSet<int>();
            foreach(var b in boxes)
            {
                if(b.Left<.077*w || b.Left>.128*w || b.Right>.241*w ||
                    b.Height<.012*h || b.Height>.039*h || b.Token.Length<2) continue;
                int slot=(int)Math.Round((b.Y/h-.175)/.1115);
                if(slot<0 || slot>4 || Math.Abs(b.Y/h-(.175+slot*.1115))>.0135) continue;
                if(b.Token.StartsWith("正在选") || b.Token=="选择中" || b.Token=="待选择")
                {
                    disputed.Add(slot);
                    continue;
                }
                int id;
                if(!lex.Canonical.TryGetValue(b.Token,out id) || id<=0 ||
                    b.Text.Trim().TrimEnd('.','．').Any(c=>!char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c) && c!='·' && c!='・')) continue;
                // Disallow a detached piece of a longer name or chat line.
                if(boxes.Any(x=>x!=b && IsAligned(x,b) &&
                    ((x.Left>=b.Right && x.Left-b.Right<.55*b.Height) ||
                     (x.Right<=b.Left && b.Left-x.Right<.55*b.Height)))) continue;
                found.Add(new DraftLabel{Id=id,SidebarSlot=slot,Left=b.Left,Top=b.Top,Right=b.Right,Bottom=b.Bottom});
            }
            return found.GroupBy(x=>x.SidebarSlot).Where(row=>!disputed.Contains(row.Key) &&
                row.Select(x=>x.Id).Distinct().Count()==1 &&
                !found.Any(x=>x.Id==row.First().Id && x.SidebarSlot!=row.Key))
                .Select(row=>row.OrderByDescending(x=>x.Right-x.Left).First()).OrderBy(x=>x.Top).ToArray();
        }

        // Practice reserves the ornament above the title. No image data or
        // OCR text is kept in the scene, only the panel placement decision.
        private static bool PracticeSurface(List<Box> boxes)
        {
            return boxes.Any(b => b.Token.Contains("模拟卡面") || b.Token.Contains("海斗助手") ||
                b.Token.Contains("已重随") || b.Token.Contains("逐卡重随") || b.Token.Contains("切换张数"));
        }

        // Empty primary OCR can proceed only with a complete native layout
        // and both evidence channels. CardFusion still validates every column.
        private static bool CanFuseWithoutLines(ScanFrame f)
        {
            int n=f.CardLayout;
            if ((n!=3 && n!=4) || f.CardText==null || f.CardText.Count<n || f.CardText.Count>256 ||
                f.IconScores==null || f.IconScores.Count!=n || f.Bench==null || f.Bench.Count!=0) return false;
            foreach (var line in f.CardText)
            {
                if (line==null || string.IsNullOrWhiteSpace(line.Text) || line.Text.Length>256 ||
                    line.X<0 || line.Y<0 || line.Width<=0 || line.Height<=0 ||
                    line.Width>f.Width-line.X || line.Height>f.Height-line.Y) return false;
                string text=line.Text.Replace(" ","");
                if (text=="装备商店" || text=="物品商店" || text=="选择英雄" ||
                    text=="备战席" || text=="锁定英雄" || text=="点击锁定") return false;
            }
            for (int i=0;i<n;i++)
            {
                Dictionary<int,float> scores;
                if (!f.IconScores.TryGetValue(n*10+i,out scores) || scores==null || scores.Count==0 ||
                    scores.Any(p=>p.Key<=0 || !(p.Value>=0 && p.Value<=1))) return false;
            }
            return true;
        }

        public static Scene Analyze(ScanFrame frame)
        {
            if (frame == null || !string.IsNullOrEmpty(frame.Error)) return Closed("未获取有效画面");
            if (frame.Width < 320 || frame.Height < 180 || frame.Width > 32768 || frame.Height > 32768 ||
                frame.Lines == null || frame.Lines.Count > 1024) return Closed("画面尺寸或识别结果异常");
            if (frame.Lines.Count == 0 && !CanFuseWithoutLines(frame)) return Closed("画面中未识别到文字");
            try
            {
                var scene = new Scene();
                var lex = new Lexicon();
                var boxes = Boxes(frame, lex);
                ReadOwned(boxes, lex, scene);
                ReadCards(frame, boxes, lex, scene);
                if (scene.Cards.Count > 0) scene.PracticeSurface = PracticeSurface(boxes);
                var tokens = new HashSet<string>(boxes.Select(b => b.Token));
                Box border;
                Box[] candidates;
                bool central = DraftRow(boxes, frame, lex, out border,out candidates) &&
                    tokens.Overlaps(new[] { "海克斯大乱斗", "极地大乱斗", "大乱斗" }) &&
                    tokens.Overlaps(new[] { "可用", "正在选用", "点击锁定", "蓝方阵营", "红方阵营" });
                bool draft = tokens.Overlaps(new[] { "选择英雄", "请选择英雄", "请选择你的英雄", "选择你的英雄",
                    "英雄选择", "锁定英雄", "点击锁定", "备战席", "交换英雄", "重新随机", "重新随机选择", "待选英雄" })
                    || central || OpponentColumn(boxes, frame);
                // The portrait detector requires multiple independent selection cues.
                // Keep its sparse positions separate from OCR-only identifications.
                var bench=(frame.Bench ?? new List<int>()).Where(id=>Book.Heroes.Any(h=>h.Id==id)).Distinct().Take(10).ToArray();
                bool skin=boxes.Any(b=>b.X>.29*frame.Width && b.X<.71*frame.Width && b.Y<.31*frame.Height &&
                    (b.Token=="选择皮肤" || b.Token=="请选择皮肤" || b.Token=="皮肤选择" || b.Token=="选择你的皮肤" ||
                     b.Token=="更换皮肤" || b.Token=="已锁定"));
                bool pick=boxes.Any(b=>b.X>.29*frame.Width && b.X<.71*frame.Width && b.Y<.31*frame.Height &&
                    (b.Token=="选择英雄" || b.Token=="请选择英雄" || b.Token=="选择你的英雄" || b.Token=="请选择你的英雄"));
                bool mode=boxes.Any(b=>b.X>.73*frame.Width && b.Y>.87*frame.Height && b.Token.EndsWith("大乱斗",StringComparison.Ordinal));
                bool skills=boxes.Any(b=>b.X>.41*frame.Width && b.X<.59*frame.Width && b.Y>.78*frame.Height &&
                    (b.Token=="浏览技能" || b.Token=="查看技能" || b.Token=="阅读技能"));
                var side=draft || bench.Length>0 || skin || mode || skills ? SidebarRows(boxes,frame,lex) : Array.Empty<DraftLabel>();
                bool team=side.Length>0 && (skin || pick || (mode && skills) || (side.Length>=2 && (mode || skills)));
                draft |= bench.Length>0 || team;
                // A lone 道具商店 may be a tooltip outside the shop panel.
                // Require a second distinct control, not a duplicate OCR box.
                bool shop = tokens.Overlaps(new[] { "装备商店", "商店", "物品商店" }) ||
                    tokens.Intersect(new[] { "道具商店", "推荐装备", "所有装备", "全部物品", "所有物品", "装备方案",
                        "配装方案", "可合成为", "选择一件装备以合成", "常规配装", "装备不可用",
                        "物品套装", "购买", "出售", "撤销", "可合成", "合成所需" }).Count() >= 2;
                if ((draft && (shop || frame.CardLayout!=0 || scene.Owned.Count!=0)) || ((draft || shop) && scene.Cards.Count > 0))
                    return Closed("场景信号冲突，已隐藏提示");
                if (draft)
                {
                    scene.Sidebar=side.Where(x=>!bench.Contains(x.Id) &&
                        !candidates.Any(c=>lex.Heroes[CentralName(c,frame,lex)]==x.Id)).ToArray();
                    scene.Heroes.AddRange(scene.Sidebar.Select(x=>x.Id));
                    foreach (var b in boxes)
                    {
                        // Keep player names, chat, the opposing column and
                        // stat fragments out of the roster as well.
                        if(b.Left<.222*frame.Width || b.Right>.81*frame.Width ||
                            b.Y<.17*frame.Height || b.Y>.76*frame.Height) continue;
                        int id = DraftHero(b, frame.Width, lex);
                        if (id <= 0 && b == border)
                            lex.Heroes.TryGetValue(CentralName(b, frame, lex), out id);
                        if (id > 0 && !scene.Heroes.Contains(id))
                            scene.Heroes.Add(id);
                    }
                    bool repaired = false;
                    scene.Heroes=bench.Union(scene.Heroes).ToList();
                    scene.DraftContext=true;
                    scene.StrongDraft=OpponentColumn(boxes,frame) || (central && candidates.Length==3) ||
                        (team && scene.Sidebar.Length>0) ||
                        (tokens.Contains("点击锁定") && tokens.Any(t=>t.Contains("选择") && t.Contains("英雄")));
                    if (scene.Heroes.Count == 0)
                    {
                        scene.Status="选人画面未确认英雄";
                        return scene;
                    }
                    scene.DraftWidth=frame.Width;
                    scene.DraftHeight=frame.Height;
                    for(int i=0;i<10;i++)
                    {
                        int id=frame.BenchSlots[i];
                        if(id>0 && bench.Contains(id) && frame.BenchSlots.Count(x=>x==id)==1) scene.BenchSlots[i]=id;
                    }
                    // Store only validated coordinates and catalogue IDs, never the OCR strings.
                    scene.Obstacles=boxes.Select(b=>new DraftLabel{Left=b.Left,Top=b.Top,Right=b.Right,Bottom=b.Bottom}).ToArray();
                    bool locked=tokens.Overlaps(new[]{"选择皮肤","请选择皮肤","皮肤选择","选择你的皮肤","已锁定","更换皮肤","调整符文"});
                    scene.LockedDraft=locked;
                    scene.Choosing=!locked && boxes.Any(b=>b.X>.3*frame.Width && b.X<.7*frame.Width &&
                        ((b.Y<.31*frame.Height && b.Token.Contains("选择") && b.Token.Contains("英雄")) ||
                         (b.Y>.5*frame.Height && b.Y<.85*frame.Height && b.Token=="点击锁定")));
                    scene.PickButtonAndHeader=scene.Choosing &&
                        boxes.Any(b=>b.X>.3*frame.Width && b.X<.7*frame.Width && b.Y<.31*frame.Height &&
                            b.Token.Contains("选择") && b.Token.Contains("英雄")) &&
                        boxes.Any(b=>b.X>.3*frame.Width && b.X<.7*frame.Width && b.Y>.5*frame.Height &&
                            b.Y<.85*frame.Height && b.Token=="点击锁定");
                    scene.CenterNames=boxes.Where(b=>b.Left>=.222*frame.Width && b.Right<=.81*frame.Width &&
                        b.Y>.2*frame.Height && b.Y<.75*frame.Height && lex.Heroes.ContainsKey(b.Token) && lex.Heroes[b.Token]>0)
                        .Select(b=>new DraftLabel{Id=lex.Heroes[b.Token],Left=b.Left,Right=b.Right,Top=b.Top,Bottom=b.Bottom}).ToArray();
                    if(candidates.Length==3 && !locked && (central || tokens.Overlaps(new[] {
                        "选择英雄","请选择英雄","请选择你的英雄","选择你的英雄","锁定英雄","点击锁定","待选英雄"})))
                    {
                        scene.Choices=candidates.Select(b=>new DraftLabel {
                            Id=lex.Heroes[CentralName(b,frame,lex)],Left=b.Left,Top=b.Top,Right=b.Right,Bottom=b.Bottom
                        }).ToArray();
                        if(border!=null) repaired=true;
                    }
                    else
                    {
                        // A single, large and centered exact name can be highlighted in
                        // the list. It never sets the player's identity or the chosen hero.
                        var exact=boxes.Where(b=>b.X>=.25f*frame.Width && b.X<=.75f*frame.Width &&
                            b.Y>.20f*frame.Height && b.Y<.75f*frame.Height &&
                            lex.Heroes.ContainsKey(b.Token) && lex.Heroes[b.Token]>0).ToArray();
                        if(exact.Length==1 && Math.Abs(exact[0].X-.5f*frame.Width)<.06f*frame.Width &&
                            exact[0].Height>=.025f*frame.Height && Book.Heroes.Any(h=>h.Id==lex.Heroes[exact[0].Token] &&
                                (Key(h.Name)==exact[0].Token || Key(h.Title)==exact[0].Token)))
                            scene.FocusHero=lex.Heroes[exact[0].Token];
                    }
                    scene.Status = "选人 · 识别到 " + scene.Heroes.Count + " 位可见英雄" +
                        (repaired ? " · 称号有近似匹配，请核对" : "");
                }
                else if (shop)
                {
                    scene.Shop = true;
                    scene.Status = "识别到装备商店";
                }
                else
                {
                    CardFusion.Apply(frame, scene);
                    if (scene.Cards.Count > 0) scene.PracticeSurface = PracticeSurface(boxes);
                }
                if (scene.Owned.Count > 0) scene.Status += (scene.Status.Length > 0 ? " · " : "") + "已选 " + scene.Owned.Count + " 张";
                if (scene.Status.Length == 0) scene.Status = "未确认场景，请手动核对";
                return scene;
            }
            catch (ArgumentException) { return Closed("识别文字异常，已隐藏提示"); }
        }

        // This path is deliberately stricter than Analyze. The caller must
        // independently verify window identity, pixel size, age and foreground.
        private static readonly string[] ShopHeaders = { "装备商店", "商店", "物品商店" };
        private static readonly string[] ShopControls = {
            "道具商店", "推荐装备", "所有装备", "全部物品", "所有物品", "装备方案",
            "配装方案", "可合成为", "选择一件装备以合成", "常规配装", "装备不可用",
            "物品套装", "购买", "出售", "撤销", "可合成", "合成所需", "装备以合成"
        };
        private static readonly string[] PartialConflicts = {
            "选择英雄", "选择你的英雄", "英雄选择", "锁定英雄", "点击锁定", "备战席", "交换英雄",
            "重新随机", "待选英雄", "正在选用", "对手", "结算", "再来一局", "游戏结束",
            "选择皮肤", "皮肤选择", "选择你的皮肤", "更换皮肤", "调整符文", "返回大厅",
            "ITEMSHOP", "SCOREBOARD", "CHAMPIONSELECT", "RETURNTOLOBBY"
        };

        private static bool HasShopSignal(IEnumerable<string> tokens)
        {
            var matched = new HashSet<string>();
            foreach (string text in tokens)
            {
                if (ShopHeaders.Contains(text)) return true;
                foreach (string word in ShopControls)
                    if (text.Contains(word)) matched.Add(word);
                if (matched.Count >= 2) return true;
            }
            return false;
        }

        // A short-lived refresh hint is meaningful only on a continuing offer.
        // The caller separately verifies the same foreground client and bounds.
        internal static bool SafeRefresh(ScanFrame frame,bool allowOwned=false)
        {
            if (frame==null || !string.IsNullOrEmpty(frame.Error) || frame.Bench==null || frame.Bench.Count!=0 ||
                frame.SkinText.Count!=0 || Array.Exists(frame.BenchSlots,id=>id!=0) ||
                frame.Width<320 || frame.Width>32768 || frame.Height<180 || frame.Height>32768 ||
                frame.Lines==null || frame.Lines.Count>1024 || frame.CardText==null || frame.CardText.Count>256) return false;
            var shopControls = new HashSet<string>();
            foreach (var line in frame.Lines.Concat(frame.CardText))
            {
                if (line==null || line.Text==null || line.Text.Length>256 || line.X<0 || line.Y<0 ||
                    line.Width<=0 || line.Height<=0 || line.Width>frame.Width-line.X || line.Height>frame.Height-line.Y) return false;
                string text;
                try { text=Key(line.Text); }
                catch(ArgumentException) { return false; }
                if (ShopHeaders.Contains(text)) return false;
                foreach (string word in ShopControls)
                    if (text.Contains(word)) shopControls.Add(word);
                if (shopControls.Count>=2) return false;
                if (text=="胜利" || text=="失败" || text=="继续" || text=="退出游戏" ||
                    text=="已锁定" || text=="SHOP" || text=="VICTORY" || text=="DEFEAT" ||
                    text=="CONTINUE" || text=="EXITGAME" ||
                    text.Contains("接受对局") || text.Contains("寻找对局") || text.Contains("计分板") ||
                    text.Contains("记分板") || text.Contains("组队大厅") || text.Contains("开始游戏") ||
                    text.Contains("模拟卡面") || text.Contains("进入队列") || text.Contains("房间设置") ||
                    text.Contains("准备就绪") || text.Contains("对战面板") ||
                    (!allowOwned && IsOwned(text)) ||
                    PartialConflicts.Any(text.Contains)) return false;
            }
            return true;
        }

        // Icon keys can veto a different grid, but cannot independently
        // establish that a choice panel is open.
        private static int LayoutColumns(ScanFrame f)
        {
            int n=f.CardLayout;
            if(n!=0 && n!=3 && n!=4) return -1;
            if(f.IconScores!=null)
            foreach(int k in f.IconScores.Keys)
            {
                int count=k/10;
                if((count!=3 && count!=4) || k%10>=count || (n!=0 && n!=count))return -1;
                n=count;
            }
            return n;
        }

        internal static Scene CurrentPartial(ScanFrame current)
        {
            if(current==null || (current.CardLayout!=3 && current.CardLayout!=4) ||
                current.Height<640 || current.Width<1.5*current.Height || current.Width>2.5*current.Height) return null;
            return Recover(current,null);
        }

        public static Scene PartialCards(ScanFrame current, Scene previous)
        {
            if(previous==null || previous.Partial!=null || previous.Shop || previous.PracticeSurface ||
                previous.Cards==null || (previous.Cards.Count!=3 && previous.Cards.Count!=4) ||
                previous.Heroes==null || previous.Heroes.Count!=0 || previous.Owned==null || previous.Owned.Count!=0 ||
                (previous.Status??"").Contains("近似") || (previous.Status??"").Contains("演示") ||
                (previous.Status??"").Contains("冲突")) return null;
            return Recover(current,previous);
        }

        private static bool CurrentTitle(ScanFrame frame,Lexicon lex,Hit hit,int key,CardFusion.Column evidence)
        {
            // A plain title whose twin differs by "!" is not trustworthy
            // during a transition. A broken final glyph is not punctuation evidence.
            if(hit.Repaired ||
                (lex.Cards.ContainsKey(hit.Box.Token+"!") && (evidence==null || evidence.Exact!=hit.Id)) ||
                hit.Box.Text.TrimEnd().TrimEnd('?','？','|','丨')!=hit.Box.Text.TrimEnd())return false;
            Dictionary<int,float> scores;
            if(frame.IconScores==null || !frame.IconScores.TryGetValue(key,out scores))return true;
            if(scores==null || scores.Count>512 ||
                scores.Any(p=>p.Key<=0 || !(p.Value>=0 && p.Value<=1)))return false;
            int family=CardFusion.IconFamily(hit.Id);
            float own=scores.Where(p=>CardFusion.IconFamily(p.Key)==family)
                .Select(p=>p.Value).DefaultIfEmpty().Max();
            return !scores.Any(p=>p.Value>=.70f && p.Value>own+.08f && CardFusion.IconFamily(p.Key)!=family);
        }

        // A layout-only observation or a prior ID never contributes a title.
        // Geometry comes either from a fresh native panel or a vetted full row.
        private static Scene Recover(ScanFrame f,Scene previous)
        {
            if(f==null || f.Width<320 || f.Height<180 || f.Width>32768 || f.Height>32768 ||
                f.Lines==null || f.Lines.Count<(previous==null?1:2) || !SafeRefresh(f))return null;
            bool independent=previous==null;
            int w=f.Width,h=f.Height,n=independent?f.CardLayout:previous.Cards.Count;
            int detected=LayoutColumns(f);
            if(detected!=0 && detected!=n)return null;
            try
            {
                var lex=new Lexicon();
                var old=independent?null:previous.Cards;
                float pitch=.34f*h/w;
                float[] xs;
                if(independent)
                    xs=Enumerable.Range(0,n).Select(i=>.5f+(i-(n-1)*.5f)*pitch).ToArray();
                else
                {
                    if(old.Any(c=>c==null || !(c.X>=.055f && c.X<=.945f && c.Y>=.065f && c.Y<=.755f) ||
                        !lex.Names.ContainsKey(c.Id) || lex.Names[c.Id]!=c.Label) ||
                        old.Select(c=>c.Id).Distinct().Count()!=n)return null;
                    old=old.OrderBy(c=>c.X).ToList();
                    xs=old.Select(c=>c.X).ToArray();
                    float step=(xs[n-1]-xs[0])/(n-1);
                    if(step<.09f || step>.36f || Math.Abs((xs[0]+xs[n-1])*.5f-.5f)>.085f ||
                        old.Max(c=>c.Y)-old.Min(c=>c.Y)>.027f)return null;
                    pitch=step;
                    for(int i=1;i<n;i++)
                    {
                        float gap=xs[i]-xs[i-1];
                        if(Math.Abs(gap-step)>.20f*step)return null;
                        pitch=Math.Min(pitch,gap);
                    }
                }
                if(f.Lines.Any(l=>lex.Heroes.ContainsKey(Key(l.Text))))return null;
                var boxes=Boxes(f,lex);
                if(PracticeSurface(boxes) || HasShopSignal(boxes.Select(b=>b.Token)))return null;
                var slots=new Hit[n];
                var blocked=new bool[n];
                var contested=new bool[n];
                var ids=new HashSet<int>();
                var unreadable=new int[n];
                bool same=false;
                foreach(var b in boxes)
                {
                    if(IsOwned(b.Token) || PartialConflicts.Any(b.Token.Contains) || DraftHero(b,w,lex)>0)return null;
                    bool fuzzy;
                    int id=lex.Match(b.Token,out fuzzy);
                    float x=b.X/w, top=(float)b.Top/h, y=b.Y/h;
                    int slot=Array.FindIndex(xs,pos=>Math.Abs(x-pos)<=(independent?.027f*h/w:Math.Min(.018f,pitch*.10f)));
                    if(id<=0)
                    {
                        // Two OCR alternatives in one title position cannot
                        // be resolved by preferring the previously known word.
                        if(slot>=0 && b.Height>=.011*h && b.Height<=.043*h &&
                            (independent?Math.Abs(y-.41f)<.024f:Math.Abs(old[slot].Y+.055f-top)<.012f))
                        {
                            blocked[slot]=true;
                            unreadable[slot]++;
                        }
                        continue;
                    }
                    if(!ids.Add(id) || slot<0 || b.Y<.12*h || b.Y>.81*h ||
                        b.X<.055*w || b.X>.945*w || b.Height>.1*h || b.Right-b.Left>.33*w)return null;
                    if(independent)
                    {
                        // Same physical coordinate model as locatePanels in HexCapture.
                        if(y<.382f || y>.438f || b.Height<.011*h || b.Height>.039*h ||
                            b.Right-b.Left<.02*h || b.Right-b.Left>.28*h)return null;
                    }
                    else if(Math.Abs(old[slot].Y+.055f-top)>.012f ||
                        (id!=old[slot].Id && old.Any(c=>c.Id==id)))return null;
                    if(slots[slot]!=null)
                    {
                        // Conflicting titles during a native slot refresh. Never
                        // choose either alternative or weaken the gridless path.
                        var other=slots[slot].Box;
                        if(!independent || blocked[slot] || Math.Abs(other.Y-b.Y)>.014*h ||
                            Math.Abs(other.X-b.X)>.027*h || other.Left>=b.Right || b.Left>=other.Right)
                            return null;
                        contested[slot]=blocked[slot]=true;
                        continue;
                    }
                    slots[slot]=new Hit{Id=id,Box=b,Repaired=fuzzy};
                }

                // Overlapping old/new titles in one native panel are not a
                // baseline or font-size reference for the unaffected columns.
                var found=slots.Where((t,i)=>t!=null && !contested[i]).ToArray();
                if(found.Length<(independent?1:2) ||
                    found.Max(t=>t.Box.Height)>1.6f*found.Min(t=>t.Box.Height) ||
                    found.Max(t=>t.Box.Top)-found.Min(t=>t.Box.Top)>.027*h ||
                    (independent && found.Max(t=>t.Box.Y)-found.Min(t=>t.Box.Y)>.014*h))return null;
                for(int i=1;i<found.Length;i++)if(found[i-1].Box.Right>=found[i].Box.Left)return null;
                var result=new Scene();
                var evidence=CardFusion.Columns(f);
                bool restricted=evidence==null && independent && contested.Count(v=>v)==1;
                if(restricted)
                {
                    // The fusion pass rejects the entire row on a double title.
                    // Discard only that column's title band, never a competing
                    // icon or description. Only exact, corroborated hits may
                    // benefit from the second pass. No completion or extra IDs.
                    float x=xs[Array.IndexOf(contested,true)]*w;
                    var local=new ScanFrame { Width=w,Height=h,CardLayout=n,
                        CardText=f.CardText, IconScores=f.IconScores,
                        Lines=f.Lines.Where(l=>Math.Abs(l.X+.5*l.Width-x)>.027*h ||
                            Math.Abs(l.Y+.5*l.Height-.41*h)>.028*h).ToList() };
                    evidence=CardFusion.Columns(local);
                }
                bool alone=false,isolated=false;
                for(int i=0;i<n;i++)
                {
                    var hit=slots[i];
                    var column=evidence==null?null:evidence[i];
                    if(hit==null || blocked[i] || !CurrentTitle(f,lex,hit,n*10+i,independent && !restricted?column:null) ||
                        (column!=null && column.Conflict))continue;
                    if(column!=null && column.Exact==hit.Id && column.Alone)alone=true;
                    if(lex.Cards.ContainsKey(hit.Box.Token+"!"))isolated=true;
                    if(!independent && old[i].Id==hit.Id)same=true;
                    result.Cards.Add(new SeenCard{Id=hit.Id,Label=lex.Names[hit.Id],X=hit.Box.X/w,
                        Y=Math.Max(.065f,(float)hit.Box.Top/h-.055f),TitleCenter=hit.Box.Y/h});
                }
                // Require a literal title anchor. Never promote this overlay
                // to a full result, even if all the remaining columns agree.
                bool near=false;
                if(independent && !restricted && evidence!=null && result.Cards.Count>0)
                {
                    var more=new List<SeenCard>();
                    for(int i=0;i<n;i++)
                    {
                        var c=evidence[i];
                        bool weak=c.WeakTitle && slots[i]==null && unreadable[i]==1;
                        if(c.Extra==0 || (blocked[i] && !weak) || (slots[i]!=null &&
                            (!slots[i].Repaired || slots[i].Id!=c.Extra)))continue;
                        if(result.Cards.Any(t=>t.Id==c.Extra) || more.Any(t=>t.Id==c.Extra))return null;
                        more.Add(new SeenCard{Id=c.Extra,Label=lex.Names[c.Extra],X=c.X,Y=c.Y,TitleCenter=c.Center});
                    }
                    if(more.Count!=0 && result.Cards.Count+more.Count<n)
                    {
                        result.Cards.AddRange(more);
                        result.Cards.Sort((a,b)=>a.X.CompareTo(b.X));
                        isolated=near=true;
                    }
                }
                int count=result.Cards.Count;
                if(count==1 && independent && alone)isolated=true;
                else if(count<2 || count>=n || (!independent && !same))return null;
                result.Status=(count==1?"仅识别一张":count==2?"仅识别两张":"仅识别三张")+
                    (near?" · 含近似，请核对":"")+" · 其余位置未确认";
                result.Partial=new PartialLayout(f,pitch,result.Cards,n,independent,isolated);
                return result;
            }
            catch(ArgumentException){return null;}
        }

        public static Scene Demo(int heroId)
        {
            var scene = Closed("演示 · 暂无可用样本");
            if (!Book.Heroes.Any(h => h.Id == heroId)) return scene;
            var names = Book.Augments.ToDictionary(a => a.Id, a => a.Name);
            var ids = Book.Stats(heroId, 0, new int[0]).Where(s => s.Count > 0 && names.ContainsKey(s.Id))
                .OrderByDescending(s => s.Count).Select(s => s.Id).Distinct().Take(3).ToArray();
            if (ids.Length != 3) return scene;
            for (int i = 0; i < ids.Length; i++)
                scene.Cards.Add(new SeenCard { Id = ids[i], Label = names[ids[i]], X = .26f + .24f * i, Y = .34f });
            scene.Status = "演示 · 三张候选来自当前英雄的全轮次统计";
            return scene;
        }
    }
}
