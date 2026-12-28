using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HexDesk
{
    internal sealed class Strip
    {
        internal Rectangle Area;
        internal string[] Lines;
        internal float Scale;
        internal bool Featured;
        internal int WarningLine = -1;
        internal int LinkLine = -1;
        internal string Notice = "";
        internal Rectangle Corners, Badge;
        internal string Name, Source, Hint;
        internal string RankText = "";
        internal int RankRarity;
        internal Stat Row;
        internal HeroComparison Comparison;
        internal bool Docked, Approximate;
        internal ShopHud Shop;
        internal int DraftHero, BenchSlot=-1, SidebarSlot=-1;
        internal Hero[] Roster;
        internal int PriorityCount, Columns;
        // Roster order remains the logical order for telemetry. Cells only map
        // the current entries to their display positions.
        internal int[] Cells;
        internal int Rows;
        internal int[] Recent=Array.Empty<int>();
    }

    // Layout and painting use native client pixels.
    internal static partial class OverlayLayout
    {
        private const int SmallSample = 1000;

        private static string Percent(double value)
        {
            if (!(value >= 0 && value <= 1)) return "—";
            if (value > 0 && value < .001) return "<0.1%";
            return value.ToString("P1", CultureInfo.InvariantCulture).Replace(" ", "");
        }

        // Pair and equipment statistics are not conditional on the selected
        // round. Only show the observed association, separate from card rates.
        internal static string Link(Stat stat, List<Combo> pairs, int[] held)
        {
            foreach (var pair in pairs)
            {
                if (pair.Count <= 0 || (pair.First != stat.Id && pair.Second != stat.Id)) continue;
                int partner = pair.First == stat.Id ? pair.Second : pair.First;
                if (!held.Contains(partner)) continue;
                var name = Book.Augments.FirstOrDefault(a => a.Id == partner);
                if (name != null) return "双卡  " + name.Name + (pair.Count < SmallSample ? " · 小样本" : "");
            }
            // Book formats observations as “配装 名称 胜率%（样本场）”.
            foreach (var part in (stat.Hint ?? "").Split(new[] { " · " }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!part.StartsWith("配装 ", StringComparison.Ordinal)) continue;
                int cut = part.LastIndexOf(' ');
                if (cut <= 3 || !part.EndsWith("场）", StringComparison.Ordinal)) continue;
                int start = part.LastIndexOf('（');
                int count;
                if (start <= cut || !int.TryParse(part.Substring(start + 1, part.Length - start - 3),
                    NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1) continue;
                return "配装  " + part.Substring(3, cut - 3) + (count < SmallSample ? " · 小样本" : "");
            }
            return "";
        }

        private static string Sample(double rate, int count)
        {
            if (count < 1 || !(rate >= 0 && rate <= 1)) return "暂无样本";
            return rate.ToString("P1", CultureInfo.InvariantCulture).Replace(" ", "") +
                "  ·  " + count.ToString("N0", CultureInfo.InvariantCulture) + " 局";
        }

        // Historical comparisons within one selected round (0 = all).
        // Neither the value nor the outcome of a reroll is estimated.
        internal static Dictionary<int, string> References(SeenCard[] cards, Dictionary<int, Stat> stats, bool approximate)
        {
            var labels = new Dictionary<int, string>();
            if (approximate || (cards.Length != 3 && cards.Length != 4) ||
                cards.Select(c => c.Id).Distinct().Count() != cards.Length) return labels;
            var rows = new List<Stat>();
            foreach (var card in cards)
            {
                Stat s;
                if (!stats.TryGetValue(card.Id, out s) || s.Count < SmallSample ||
                    !(s.Win >= 0 && s.Win <= 1)) return labels;
                rows.Add(s);
            }
            decimal best = rows.Max(s => (decimal)s.Win);
            foreach (var s in rows)
                if ((s.Tier == "C" || s.Tier == "D") && best - (decimal)s.Win >= .05m)
                    labels[s.Id] = "重随参考";
            var leaders = rows.Where(s => (decimal)s.Win == best).ToArray();
            if (labels.Count != 0 && leaders.Length == 1) labels[leaders[0].Id] = "本组高胜率";
            return labels;
        }

        internal static List<Strip> Plan(Size size, uint dpi, Scene scene, int heroId, int round, int[] owned)
        {
            return Plan(size,dpi,scene,heroId,round,owned,null);
        }

        internal static List<Strip> Plan(Size size, uint dpi, Scene scene, int heroId, int round, int[] owned, ShopFeed feed)
        {
            var result = new List<Strip>();
            int w = size.Width, h = size.Height;
            if (w < 480 || h < 270 || w > 32768 || h > 32768 || scene == null ||
                scene.Cards == null || scene.Heroes == null || scene.Owned == null || round < 0 || round > 4)
                return result;
            if ((scene.Cards.Count > 0 ? 1 : 0) + (scene.Shop ? 1 : 0) + (scene.Heroes.Count > 0 ? 1 : 0) != 1)
                return result;
            float scale = Math.Min(3f, Math.Max(.88f, Math.Max(dpi / 96f, h / 1200f)));
            scale = Math.Min(scale, Math.Min(w / 640f, h / 360f));
            var hero = Book.Heroes.FirstOrDefault(b => b.Id == heroId);
            var held = (owned ?? scene.Owned.ToArray()).Distinct().ToArray();
            if (feed != null && !feed.Bind(heroId,held)) feed=null;
            if (scene.Cards.Count > 0)
            {
                bool partial = scene.Partial != null;
                if (partial && !scene.Partial.Valid(scene, w, h)) return result;
                if (hero == null || (!partial && scene.Cards.Count != 3 && scene.Cards.Count != 4) ||
                    scene.Cards.Any(c => c == null || !(c.X >= 0 && c.X <= 1 && c.Y >= 0 && c.Y <= 1) ||
                        held.Contains(c.Id) || !Book.Augments.Any(a => a.Id == c.Id)) ||
                    scene.Cards.Select(c => c.Id).Distinct().Count() != scene.Cards.Count) return result;
                var cards = scene.Cards.OrderBy(c => c.X).ToArray();
                var stats = Book.Stats(heroId, round, held).Where(s => s.Count > 0).ToDictionary(s => s.Id);
                var pairs = held.Length == 0 ? new List<Combo>() : Book.Pairs(heroId);
                float spacing = partial ? w * scene.Partial.Pitch : w;
                for (int i = 1; i < cards.Length; i++)
                    spacing = Math.Min(spacing, (cards[i].X - cards[i-1].X) * w);
                // Use true OCR title centres, retaining support for older
                // anchor-only callers (top of title minus 5.5% of height).
                var centers = cards.Select(c => c.TitleCenter > 0 ? c.TitleCenter * h :
                    (c.Y + .055f) * h + .028f * spacing).OrderBy(n => n).ToArray();
                float cy = (centers[(centers.Length-1)/2] + centers[centers.Length/2]) * .5f;
                float pitch = partial ? spacing : (cards.Last().X - cards.First().X)*w/(cards.Length-1);
                float margin = w * Math.Min(cards[0].X, 1-cards.Last().X);
                bool regular = spacing >= pitch * .91f && pitch > .255f*h && pitch < .70f*h &&
                    centers.Last() - centers.First() <= .055f * pitch && cy > .25f*h && cy < .68f*h &&
                    margin > .396f * pitch && cy + .70f*pitch < h-2;
                bool dock = regular && pitch >= 174 && !scene.PracticeSurface;
                // Below the description but above the reroll control. Keep
                // a single baseline, even if OCR text boxes differ by a pixel.
                int bottom = dock ? (int)Math.Round(cy + .671f*pitch) :
                    (int)Math.Floor((cards.Min(c => c.Y)+.038f)*h);
                float ratio = Math.Min(1, Math.Max(0, (dpi-96f)/96));
                // High-DPI on a small viewport: use available horizontal space
                // without raising the strip into the description or reroll area.
                float compact = Math.Max(0, Math.Min(1, (330-pitch)/90f));
                float targetWidth = Math.Min(spacing*.846f, pitch*(.755f+(.03f+.027f*compact)*ratio));
                float available = Math.Min(2*margin-6, Math.Min(spacing-12, (bottom-4)*3.35f));
                int width = (int)Math.Floor(Math.Min(available, Math.Max(140,targetWidth)));
                if (width < 135) return result;
                int height = (int)Math.Round(width*.292);
                if (dock && bottom-height < cy+.427*pitch) return result;
                bool corners = regular && margin > .455f*pitch && cy-.695f*pitch >= 2 && cy+.76f*pitch < h-2;
                bool approximate = (scene.Status ?? "").Contains("近似");
                var notices = partial ? new Dictionary<int,string>() : References(cards, stats, approximate);
                if (partial)
                    foreach (var card in cards) notices[card.Id] =
                        cards.Length==3 ? "仅识别三张" : cards.Length==2 ? "仅识别两张" : "仅识别一张";
                bool showLink = regular && pitch >= 230 && cy-.625f*pitch >= 2;
                var links = new Dictionary<int, string>();
                if (showLink)
                    foreach (var card in cards)
                    {
                        Stat row;
                        stats.TryGetValue(card.Id, out row);
                        string hint = feed==null || approximate ? "" : feed.Partner(card.Id,held);
                        if (hint.Length==0 && row!=null) hint=Link(row,pairs,held);
                        if (hint.Length != 0) links.Add(card.Id, hint);
                    }
                bool demo = (scene.Status ?? "").StartsWith("演示", StringComparison.Ordinal);
                string source = hero.Name + (round == 0 ? " · 全轮" : " · 第" + round + "轮") +
                    (demo ? " · 演示" : approximate ? " · 近似" : "");
                if(scene.DraftEstimate)source=hero.Name+" · 选人待核"+(approximate?" · 近似":"");
                foreach (var c in cards)
                {
                    Stat stat;
                    stats.TryGetValue(c.Id, out stat);
                    var aug = Book.Augments.First(a => a.Id == c.Id);
                    string name = aug.Name;
                    // This is the book's complete hero/round/rarity list. The
                    // offer, its display order and the pair badge never rank it.
                    string rank = !scene.DraftEstimate && stat!=null && stat.SameColorRank>0 &&
                        stat.SameColorRank<=stat.SameColorTotal && aug.Rarity>=1 && aug.Rarity<=3
                        ? stat.SameColorText : "";
                    var comparison=HeroComparison.For(hero,stat);
                    string first = stat == null || string.IsNullOrEmpty(stat.Tier) ? name : stat.Tier + "   " + name;
                    var content = new List<string> { first };
                    int warning = -1, link = -1;
                    if (stat == null) content.Add("暂无样本");
                    else
                    {
                        content.Add("胜率 " + Percent(stat.Win) + "     选取率 " + Percent(stat.Pick));
                        if(comparison!=null) content.Add(comparison.Detail);
                        if (stat.Count < SmallSample) warning = content.Count;
                        content.Add(stat.Count.ToString("N0", CultureInfo.InvariantCulture) + " 局" +
                            (warning >= 0 ? "  ·  小样本" : ""));
                    }
                    string hint;
                    if (links.TryGetValue(c.Id, out hint))
                    {
                        link = content.Count;
                        content.Add(hint);
                    }
                    else if (links.Count > 0) content.Add("联动  —");
                    content.Add(source);
                    string notice;
                    if (!notices.TryGetValue(c.Id, out notice)) notice = "";
                    int x = Math.Max(2, Math.Min(w - width - 2, (int)Math.Round(c.X * w - width * .5)));
                    int y = bottom-height;
                    if (y < 2 || y + height > h - 2) return new List<Strip>();
                    var bounds = new Rectangle(x, y, width, height);
                    if (result.Any(s => bounds.IntersectsWith(s.Area))) return new List<Strip>();
                    int cx = (int)Math.Round(c.X*w);
                    Rectangle frame = Rectangle.Empty, badge = Rectangle.Empty;
                    if (corners && dock && !demo)
                    {
                        int side = (int)Math.Round(.438f * pitch);
                        int cut = (int)Math.Round(.665f * pitch);
                        frame = new Rectangle(cx-side, (int)cy-cut, side*2, cut+(int)(.744f*pitch));
                    }
                    string hintText = link < 0 ? "" : content[link];
                    if (hintText.Length > 0)
                    {
                        badge = new Rectangle(cx-(int)(pitch*.372f), (int)(cy-pitch*.602f),
                            (int)(pitch*.313f), (int)(pitch*.144f));
                        if (badge.Bottom >= y-3 && !dock) badge = Rectangle.Empty;
                    }
                    result.Add(new Strip { Area = bounds, Scale = width/264f, Corners = frame, Badge = badge,
                        RankText = rank, RankRarity = rank.Length==0 ? 0 : aug.Rarity,
                        Name = name, Source = source, Hint = hintText, Row = stat, Comparison = comparison, Docked = dock, Approximate = approximate,
                        Featured = notice == "本组高胜率", WarningLine = warning, LinkLine = link,
                        Lines = content.ToArray(), Notice = notice });
                }
                return result;
            }

            var lines = new List<string>();
            if (scene.Shop)
            {
                if (hero == null) return result;
                if (feed!=null)
                {
                    var hud=ShopHud.Create(size,dpi,hero,held,feed);
                    if (hud!=null) { result.Add(hud); return result; }
                }
                var routes = ShopRoutes(Book.Builds(heroId, held));
                lines.Add(hero.Name + (held.Length==0?"  /  未记卡 · 仅基础路线":"  /  装备统计 · 胜率与样本"));
                foreach (var route in routes)
                {
                    lines.Add((route.AugmentId != 0 ? "单卡配单件   " : "核心路线   ") + route.Items);
                    lines.Add(route.Name + "  ·  " + Sample(route.Win, route.Count) +
                        (route.Count < SmallSample ? "  ·  小样本" : ""));
                }
            }
            else return DraftRates(size,scene);
            if (lines.Count < 2) return result;
            int inset = (int)Math.Round(16 * scale);
            int panelWidth = (int)Math.Min(w * .52, (scene.Shop ? 410 : 306) * scale);
            int panelHeight = (int)Math.Ceiling((lines.Count * 24 + 14) * scale);
            result.Add(new Strip { Area = new Rectangle(w - inset - panelWidth, inset, panelWidth, panelHeight),
                Scale = scale, Lines = lines.ToArray() });
            return result;
        }

        internal static bool SupportsBench(int w,int h)
        {
            return w>=960 && h>=540 && w<=10000 && h<=10000 && Math.Abs(w*9-h*16)<=h*.65;
        }
        private static List<Strip> DraftRates(Size size,Scene scene)
        {
            var result=new List<Strip>();
            int w=size.Width,h=size.Height;
            if(scene.DraftWidth!=0 && (scene.DraftWidth!=w || scene.DraftHeight!=h)) return result;
            var known=Book.Heroes.Where(hero=>hero.Count>0 && hero.Win>=0 && hero.Win<=1 &&
                (scene.Heroes.Contains(hero.Id) || scene.RecentSidebar.Contains(hero.Id))).ToDictionary(hero=>hero.Id);
            if(!scene.Heroes.Any(known.ContainsKey)) return result;
            var priority=scene.Choices.Select(a=>a.Id).Concat(new[]{scene.FocusHero})
                .Where(known.ContainsKey).Distinct().ToArray();
            // Slot order remains independent of OCR enumeration and of team names.
            var roster=priority.Concat(scene.BenchSlots.Where(scene.Heroes.Contains))
                .Concat(scene.Heroes.Concat(scene.RecentSidebar).OrderBy(id=>id))
                .Distinct().Where(known.ContainsKey).Select(id=>known[id]).ToArray();
            // The upper right area sits outside the ten-slot bench and the
            // central choice controls. Keep the top window controls clear.
            float scale=Math.Min(3.5f,Math.Max(.74f,Math.Min(w/1280f,h/720f)));
            int cols=w>=850 ? 2 : 1;
            int panelW=Math.Min((int)(w*.201f),(int)Math.Round((cols==2?256:179)*scale));
            if(w<850) panelW=Math.Max(panelW,Math.Min(w/3,136));
            int lineH=(int)Math.Round(21*scale),headH=(int)Math.Round(23*scale);
            // Fixed grid for ten slots, three choices and five sidebar names.
            // Empty cells stay transparent. Short clients retain the old height limit.
            int capacity=Math.Min(18/cols,(int)((.73*h-headH)/Math.Max(11,Math.Round(15*scale))));
            int rows=Math.Max(capacity,(roster.Length+cols-1)/cols);
            if(rows*lineH+headH>.73*h) lineH=(int)((.73*h-headH)/rows);
            if(lineH<11) return result;
            var panel=new Rectangle((int)(w*.945f)-panelW,(int)(h*.083f),panelW,headH+rows*lineH);
            string header=(roster.Any(HeroStanding.Has)?"英雄榜 · 评级  胜率  #排名":"英雄胜率")+(scene.Status.Contains("近似")?" · 请核对":"")+
                (scene.RecentSidebar.Length!=0?" · 灰色为刚才":"");
            result.Add(new Strip{Area=panel,Scale=scale,Roster=roster,PriorityCount=priority.Length,Columns=cols,
                Rows=rows,Cells=Enumerable.Range(0,roster.Length).ToArray(),Recent=scene.RecentSidebar.ToArray(),
                Lines=new[]{header}.Concat(roster.Select(a=>a.Name+"  "+HeroStanding.Label(a,Percent(a.Win)))).ToArray()});
            if(scene.DraftWidth!=w || scene.DraftHeight!=h) return result;
            var bounds=new Rectangle(Point.Empty,size);
            Func<Rectangle,bool> clear=r=>bounds.Contains(r) && !result.Any(x=>r.IntersectsWith(x.Area)) &&
                !scene.Obstacles.Any(o=>r.IntersectsWith(Rectangle.FromLTRB(o.Left,o.Top,o.Right,o.Bottom)));
            if(SupportsBench(w,h))
            {
                // Reserve the area below the two middle portraits for the
                // countdown even when its digits drop out of OCR. Probe compact
                // lanes within this column only, never on a portrait or title.
                for(int slot=0;slot<10;slot++)
                {
                    int id=scene.BenchSlots[slot];
                    if(!scene.Heroes.Contains(id) || !known.ContainsKey(id) || scene.BenchSlots.Count(v=>v==id)!=1) continue;
                    int x=(int)Math.Round((640.5+(slot-4.5)*58.6)*w/1280.0);
                    bool middle=slot==4 || slot==5;
                    foreach(int y in middle ? new[]{96,95,97,98,99,81,79,77,75} :
                        new[]{81,83,79,85,77,87,75,89,91,93,95,73,71,69,67,65,63,61})
                    {
                        // If the header reaches the normal lane, the outer edge
                        // of each centre slot is still outside the countdown.
                        bool edge=middle && y<95;
                        int dw=(int)Math.Round(w*(edge ? 36 : y==81 ? 52 : 46)/1280.0);
                        int dh=(int)Math.Round(w*(edge ? 16 : y==81 ? 19 : middle ? 13 : 15)/1280.0);
                        int dx=edge ? (int)Math.Round(w*(slot==4 ? -10 : 10)/1280.0) : 0;
                        var r=new Rectangle(x+dx-dw/2,(int)Math.Round(y*w/1280.0),dw,dh);
                        if(!clear(r)) continue;
                        if(HeroStanding.Has(known[id]) && !edge)
                        {
                            var taller=new Rectangle(r.X,r.Y,r.Width,(int)Math.Round(w*27/1280.0));
                            if(clear(taller))r=taller;
                        }
                        result.Add(new Strip{Area=r,Scale=scale,DraftHero=id,BenchSlot=slot,
                            Lines=new[]{HeroStanding.Label(known[id],Percent(known[id].Win))}});
                        break;
                    }
                }
            }
            if(w>=850 && h>=480)
            {
                foreach(var a in scene.Sidebar)
                {
                    if(a.SidebarSlot<0 || a.SidebarSlot>=5 || !scene.Heroes.Contains(a.Id) ||
                        !known.ContainsKey(a.Id) || scene.BenchSlots.Contains(a.Id) ||
                        scene.Choices.Any(c=>c.Id==a.Id) ||
                        scene.Sidebar.Count(b=>b.Id==a.Id || b.SidebarSlot==a.SidebarSlot)!=1) continue;
                    int mid=(a.Top+a.Bottom)/2;
                    int gap=Math.Max(2,(int)Math.Round(5*scale));
                    // Fixed right alignment in the same title line, bounded
                    // before the central selection controls. Never use the
                    // player name or the statistics line as overflow space.
                    int edge=(int)Math.Round(w*.242);
                    foreach(int units in new[]{92,74,56})
                    {
                        int width=(int)Math.Round(units*scale);
                        int height=(int)Math.Round(19*scale);
                        int left=Math.Max(a.Right+gap,Math.Min((int)Math.Round(w*.16),edge-width));
                        if(left+width>edge) continue;
                        var area=new Rectangle(left,mid-height/2,width,height);
                        if(!clear(area)) continue;
                        result.Add(new Strip{Area=area,Scale=scale,DraftHero=a.Id,SidebarSlot=a.SidebarSlot,
                            Lines=new[]{(units==92 && !HeroStanding.Has(known[a.Id])?"胜率 ":"")+HeroStanding.Label(known[a.Id],Percent(known[a.Id].Win))}});
                        break;
                    }
                }
            }
            // Only a coherent row has per-choice anchoring. Never use a roster
            // index, the user's previous hero, or a guessed card centre as an ID.
            if(scene.Choices.Length!=3 || priority.Length!=3 || h<480) return result;
            var choices=new List<Strip>();
            foreach(var a in scene.Choices)
            {
                if(!known.ContainsKey(a.Id) || a.Bottom-a.Top<.012*h || a.Bottom-a.Top>.082*h ||
                    a.Right-a.Left>.195*w || a.Left<.15*w || a.Right>.85*w ||
                    a.Top<.16*h || a.Bottom>.77*h) return result;
                int width=(int)Math.Round(98*scale),height=(int)Math.Round(23*scale);
                int gap=Math.Max(2,(int)Math.Round(3*scale));
                var under=new Rectangle(Math.Max(a.Left,(a.Left+a.Right-width)/2),a.Bottom+gap,width,height);
                var beside=new Rectangle(a.Right+gap,(a.Top+a.Bottom-height)/2,width,height);
                var r=clear(under)?under:beside;
                if(!clear(r) || choices.Any(other=>r.IntersectsWith(other.Area))) return result;
                choices.Add(new Strip{Area=r,Scale=scale,DraftHero=a.Id,
                    Lines=new[]{(HeroStanding.Has(known[a.Id])?"":"胜率 ")+HeroStanding.Label(known[a.Id],Percent(known[a.Id].Win))}});
            }
            result.AddRange(choices);
            return result;
        }

        private static void DraftText(Graphics g,string value,RectangleF box,float size,Color color,
            bool bold,StringAlignment align)
        {
            using(var font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            {
                var measure=g.MeasureString(value,font);
                float factor=Math.Min(1,Math.Min(box.Width/(measure.Width+1),box.Height/(measure.Height+1)));
                Caption(g,value,box.X,box.Y,box.Width,box.Height,size*factor,color,bold,align);
            }
        }
        internal static Rectangle DraftCell(Strip s,int cell)
        {
            var r=s.Area;
            int head=(int)Math.Round(23*s.Scale);
            if(cell<0) return new Rectangle(r.X,r.Y,r.Width,head);
            int col=cell%s.Columns,row=cell/s.Columns;
            int w=r.Width,h=r.Height-head;
            return Rectangle.FromLTRB(r.Left+col*w/s.Columns,r.Top+head+row*h/s.Rows,
                r.Left+(col+1)*w/s.Columns,r.Top+head+(row+1)*h/s.Rows);
        }

        private static void DrawDraft(Graphics g,Strip s)
        {
            var r=s.Area;
            float u=s.Scale;
            using(var panel=new SolidBrush(Color.FromArgb(8,24,36)))
            using(var line=new SolidBrush(Color.FromArgb(36,80,91)))
            using(var emphasis=new SolidBrush(Color.FromArgb(16,54,62)))
            {
                if(s.Roster==null)
                {
                    bool choice=s.BenchSlot<0 && s.SidebarSlot<0;
                    g.FillRectangle(choice?emphasis:panel,r);
                    using(var pen=new Pen(choice?Jade:Color.FromArgb(71,142,147),Math.Max(1,u)){Alignment=PenAlignment.Inset})
                        g.DrawRectangle(pen,r.X,r.Y,r.Width-1,r.Height-1);
                    var h=Book.Heroes.FirstOrDefault(x=>x.Id==s.DraftHero);
                    if(HeroStanding.Has(h))
                    {
                        bool bench=s.BenchSlot>=0;
                        float pad=Math.Max(1,u);
                        float inset=bench?pad:3*pad;
                        var box=new RectangleF(r.X+inset,r.Y+pad,r.Width-2*inset,r.Height-2*pad);
                        HeroStanding.Draw(g,h,Percent(h.Win),box,(bench?13:choice?17:16)*u,
                            choice?Paper:Jade,Silver,bench && r.Height>=19*u);
                    }
                    else if(s.BenchSlot>=0)
                    {
                        // Numeric rates have no descenders. Fit the glyphs to
                        // the narrow lane without charging full CJK line spacing.
                        var saved=g.Save();
                        g.SetClip(r,CombineMode.Intersect);
                        float px=Math.Min(r.Height*.84f,r.Width/(s.Lines[0].Length>5 ? 4.65f : 3.95f));
                        Caption(g,s.Lines[0],r.X,r.Y-r.Height*.22f,r.Width,r.Height*1.4f,px,Jade,true,StringAlignment.Center);
                        g.Restore(saved);
                    }
                    else DraftText(g,s.Lines[0],r,(choice?16:15.5f)*u,choice?Paper:Jade,true,StringAlignment.Center);
                    return;
                }
                var header=DraftCell(s,-1);
                if(g.IsVisible(header))
                {
                    g.FillRectangle(emphasis,header);
                    DraftText(g,s.Lines[0],new RectangleF(r.X+7*u,r.Y,r.Width-14*u,header.Height),14*u,Paper,true,StringAlignment.Near);
                }
                for(int i=0;i<s.Roster.Length;i++)
                {
                    var box=DraftCell(s,s.Cells[i]);
                    if(!g.IsVisible(box)) continue;
                    var hero=s.Roster[i];
                    bool priority=i<s.PriorityCount;
                    bool recent=s.Recent.Contains(hero.Id);
                    float left=box.Left,top=box.Top,colW=box.Width,rowH=box.Height;
                    float rateW=HeroStanding.Has(hero)?Math.Min(colW*.54f,(hero.Name.Length>4?63:69)*u):Math.Min(colW*.44f,56*u);
                    g.FillRectangle(priority?emphasis:panel,box);
                    g.FillRectangle(line,left,top,colW,Math.Max(1,u*.65f));
                    DraftText(g,hero.Name,new RectangleF(left+5*u,top,colW-rateW-6*u,rowH),13*u,
                        recent?Color.FromArgb(156,169,181):priority?Amber:Paper,priority,StringAlignment.Near);
                    var metric=new RectangleF(left+colW-rateW,top,rateW-4*u,rowH);
                    var ink=recent?Color.FromArgb(156,169,181):Jade;
                    if(HeroStanding.Has(hero))
                        HeroStanding.Draw(g,hero,Percent(hero.Win),metric,13.5f*u,ink,recent?ink:Silver,false,recent);
                    else DraftText(g,Percent(hero.Win),metric,13.5f*u,ink,true,StringAlignment.Far);
                }
            }
        }

        internal static List<Route> ShopRoutes(IEnumerable<Route> raw)
        {
            var rows = raw.Where(r => r.Count > 0 && !string.IsNullOrWhiteSpace(r.Items)).ToList();
            var result = rows.Where(r => r.AugmentId != 0).Take(1).ToList();
            result.AddRange(rows.Where(r => r.AugmentId == 0).Take(2-result.Count));
            if (result.Count < 2) result.AddRange(rows.Except(result).Take(2-result.Count));
            return result;
        }

        private static readonly Color Jade = Color.FromArgb(86,239,210);
        private static readonly Color Amber = Color.FromArgb(255,208,126);
        private static readonly Color Silver = Color.FromArgb(156,183,206);
        private static readonly Color Paper = Color.FromArgb(239,246,255);
        private static Color Hue(Color c, int alpha) { return Color.FromArgb(alpha,c); }

        private static GraphicsPath Cut(float width, float height, float a, float b)
        {
            var path = new GraphicsPath();
            path.AddPolygon(new[] { new PointF(a,0), new PointF(width-a,0), new PointF(width,a),
                new PointF(width,height-b), new PointF(width-b,height), new PointF(b,height),
                new PointF(0,height-b), new PointF(0,a) });
            return path;
        }

        private static void Caption(Graphics g, string value, float x, float y, float w, float h,
            float px, Color color, bool bold = false, StringAlignment align = StringAlignment.Near)
        {
            using (var f = new Font("Microsoft YaHei UI",px,bold ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel))
            using (var pen = new SolidBrush(color))
            using (var fmt = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter, Alignment = align })
                g.DrawString(value, f, pen, new RectangleF(x,y,w,h), fmt);
        }

        // Measure the actual typeface under the same world transform as painting.
        // Share the top row between the two labels instead of truncating the right label.
        internal static float[] HeaderFit(Graphics g, Strip s)
        {
            bool marked=s.Notice.Length!=0;
            using (var left=new Font("Microsoft YaHei UI",13.3f,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var right=new Font("Microsoft YaHei UI",12.5f,GraphicsUnit.Pixel))
            {
                float a=g.MeasureString(marked?s.Notice:s.Name,left).Width+5;
                float b=g.MeasureString(s.Source,right).Width+5;
                float width=marked?151:Math.Max(106,Math.Min(171,Math.Min(b,244-a)));
                if (!marked && a+b>244) width=Math.Min(171,Math.Max(106,244*b/(a+b)));
                float other=marked?82:244-width;
                return new[]{other, width, 13.3f*Math.Min(1,other/a),12.5f*Math.Min(1,width/b)};
            }
        }

        private static void Edge(Graphics g, Color c, float width, params PointF[] points)
        {
            using (var p = new Pen(c,width)) g.DrawLines(p,points);
        }

        private static void Corners(Graphics g, Rectangle r, Color ink, bool major)
        {
            if (r.IsEmpty) return;
            float u = r.Width/320f;
            // Sparse chevrons, no painted side or fill over the card interior.
            foreach (int i in new[] { -1, 1 })
            foreach (int j in new[] { -1, 1 })
            {
                var s = g.Save();
                g.TranslateTransform(i==1 ? r.Left : r.Right, j==1 ? r.Top : r.Bottom);
                g.ScaleTransform(u*i,u*j);
                var path = new[] { new PointF(0,major ? 48:29), new PointF(0,17), new PointF(17,0),
                    new PointF(major ? 57:36,0) };
                Edge(g,Color.FromArgb(10,21,34),major?4:3,path);
                Edge(g,ink,major?2.45f:1.55f,path);
                if (major) Edge(g,Paper,1.3f,new PointF(4,17),new PointF(17,4));
                g.Restore(s);
            }
        }

        private static void Association(Graphics g, Strip s, Color ink)
        {
            var r = s.Badge;
            if (r.IsEmpty) return;
            var state = g.Save();
            g.TranslateTransform(r.X,r.Y);
            g.ScaleTransform(r.Width/112f,r.Height/52f);
            bool small = s.Hint.EndsWith(" · 小样本",StringComparison.Ordinal);
            bool rare = s.Hint.EndsWith(" · 极少",StringComparison.Ordinal);
            bool style = s.Hint.EndsWith(" · 流派",StringComparison.Ordinal);
            string item = s.Hint.Substring(2).Replace(" · 小样本","").Replace(" · 极少","").Replace(" · 流派","").Trim();
            if (s.Hint.StartsWith("可配",StringComparison.Ordinal)) ink=Jade;
            using (var cut = Cut(111,51,6,9))
            using (var brush = new LinearGradientBrush(new Point(0,0),new Point(95,55),
                Color.FromArgb(22,43,59),Color.FromArgb(6,16,28)))
            using (var edge = new Pen(ink,1.3f))
            {
                g.FillPath(brush,cut);
                g.DrawPath(edge,cut);
            }
            Caption(g,s.Hint.Substring(0,2)+(small?" · 小样本":rare?" · 极少":style?" · 流派":""),6,1,100,23,14,small || rare ? Amber : ink,true);
            Caption(g,item,6,21,100,26,item.Length>6 ? 12 : 15,Paper,true);
            g.Restore(state);
        }

        private static PointF[] Hexagon(float x, float y, float radius)
        {
            var p = new PointF[6];
            for (int i=0; i<6; i++)
            {
                double a = Math.PI*(i/3.0-.5);
                p[i] = new PointF(x+radius*(float)Math.Cos(a),y+radius*(float)Math.Sin(a));
            }
            return p;
        }

        // The rarity chip shares the tier column. It never uses the colour
        // of a recommendation or covers the header, rates or sample warning.
        private static void RankChip(Graphics g,Strip s)
        {
            Color start=s.RankRarity==1 ? Color.FromArgb(230,242,255) :
                s.RankRarity==2 ? Color.FromArgb(255,235,154) : Color.FromArgb(135,242,255);
            Color end=s.RankRarity==1 ? Color.FromArgb(151,187,224) :
                s.RankRarity==2 ? Color.FromArgb(255,177,73) : Color.FromArgb(245,158,255);
            using(var tint=new LinearGradientBrush(new Point(4,51),new Point(51,69),start,end))
            using(var cut=Cut(48,21,3,4))
            using(var ink=new SolidBrush(Color.FromArgb(8,21,37)))
            using(var face=new Font("Arial",18,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var digits=new GraphicsPath())
            {
                var state=g.Save();
                g.TranslateTransform(4,50);
                g.FillPath(tint,cut);
                // Fit the actual ink instead of trimming the denominator, even
                // on low DPI displays and for three-digit population sizes.
                digits.AddString(s.RankText,face.FontFamily,(int)face.Style,18,PointF.Empty,StringFormat.GenericTypographic);
                var bounds=digits.GetBounds();
                if(bounds.Width>0 && bounds.Height>0)
                {
                    float sy=13.8f/bounds.Height, sx=Math.Min(sy,42/bounds.Width);
                    using(var fit=new Matrix(sx,0,0,sy,24-sx*(bounds.Left+bounds.Width/2),
                        10.5f-sy*(bounds.Top+bounds.Height/2)))
                        digits.Transform(fit);
                    g.FillPath(ink,digits);
                }
                g.Restore(state);
            }
        }

        private static void Hud(Graphics g, Strip s)
        {
            var state = g.Save();
            bool notice = s.Notice.Length != 0;
            Color ink = s.Featured ? Jade : notice ? Amber : Silver;
            Color deep = s.Featured ? Color.FromArgb(9,65,66) :
                notice ? Color.FromArgb(68,47,24) : Color.FromArgb(25,41,57);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Corners(g,s.Corners,ink,notice);
            Association(g,s,ink);
            g.TranslateTransform(s.Area.X,s.Area.Y);
            g.ScaleTransform((s.Area.Width-1)/264f,(s.Area.Height-1)/77f);
            using (var cut = Cut(264,77,8,13))
            using (var fill = new LinearGradientBrush(new Point(0,0),new Point(175,99),deep,Color.FromArgb(6,14,25)))
            using (var edge = new Pen(notice ? ink : Color.FromArgb(79,106,131),notice ? 1.65f : 1f))
            {
                g.FillPath(fill,cut);
                g.SetClip(cut,CombineMode.Intersect);
                using (var shade = new SolidBrush(Color.FromArgb(172,5,14,24))) g.FillRectangle(shade,0,0,264,23);
                if (notice)
                {
                    using (var b = new SolidBrush(ink))
                        g.FillPolygon(b,new[] { new Point(0,0),new Point(99,0),new Point(88,23),new Point(0,23) });
                    Edge(g,Hue(ink,190),1.3f,new PointF(104,0),new PointF(93,23));
                }
                for (int n=0;n<6;n++) Edge(g,Hue(ink,14),1,new PointF(190+11*n,77),new PointF(244+11*n,23));
                Edge(g,Hue(ink,108),1,new PointF(0,23),new PointF(264,23));
                Edge(g,Hue(ink,88),1,new PointF(166,29),new PointF(166,46));
                g.DrawPath(edge,cut);
            }
            var top=HeaderFit(g,s);
            Caption(g,notice ? s.Notice : s.Name,7,0,top[0],23,top[2],
                notice ? Color.FromArgb(7,24,32) : Paper,true,notice ? StringAlignment.Center:StringAlignment.Near);
            Caption(g,s.Source,255-top[1],0,top[1],23,top[3],s.Approximate ? Amber : notice ? Paper:Silver,
                false,StringAlignment.Far);
            bool ranked=s.RankText.Length!=0;
            float gemY=ranked?37:49, radius=ranked?12:21;
            using (var gem = new LinearGradientBrush(new Point(11,28),new Point(40,70),deep,Color.FromArgb(8,15,28)))
            using (var rim = new Pen(ink,1.65f))
            using (var inner = new Pen(Hue(ink,98),.85f))
            {
                g.FillPolygon(gem,Hexagon(28,gemY,radius));
                g.DrawPolygon(rim,Hexagon(28,gemY,radius));
                if(!ranked)g.DrawPolygon(inner,Hexagon(28,49,17));
            }
            var row = s.Row;
            if(ranked)
            {
                Caption(g,row.Tier,8,24,40,25,16,ink,true,StringAlignment.Center);
                RankChip(g,s);
            }
            else Caption(g,row==null ? "–" : row.Tier,8,28,40,41,21,ink,true,StringAlignment.Center);
            if (row==null) Caption(g,"暂无样本",54,24,94,49,16,Silver,true);
            else
            {
                Caption(g,"胜率",52,25,32,25,12.5f,Silver);
                string win=Percent(row.Win);
                Caption(g,win,81,22,84,31,win.Length>5?18:22,Paper,true);
                Caption(g,"选取",170,25,31,25,12.5f,Silver);
                Caption(g,Percent(row.Pick),198,25,58,25,13.5f,Paper,true,StringAlignment.Far);
                var cmp=s.Comparison;
                if(cmp!=null)
                {
                    Color tone=s.WarningLine>=0?Amber:cmp.Points>0?Jade:cmp.Points<0?Color.FromArgb(255,165,153):Silver;
                    Caption(g,cmp.Short,52,49,124,22,cmp.Short.Length>=16?11.8f:13f,tone);
                }
                string count=row.Count.ToString("N0",CultureInfo.InvariantCulture)+"局";
                Caption(g,(s.WarningLine>=0?"小样本 ":"")+count,176,49,79,22,12f,
                    s.WarningLine>=0 ? Amber:Silver,false,StringAlignment.Far);
            }
            Edge(g,ink,1.8f,new PointF(16,75),new PointF(44,75));
            Edge(g,ink,1.8f,new PointF(220,75),new PointF(248,75));
            g.Restore(state);
        }

        internal static List<Strip> RefreshNotice(Size size,uint dpi,bool prolonged=false)
        {
            var result=new List<Strip>();
            if (size.Width<480 || size.Height<270 || dpi==0) return result;
            float scale=Math.Min(3,Math.Max(1,Math.Max(dpi/96f,size.Height/1200f)));
            scale=Math.Min(scale,Math.Min(size.Width/400f,Math.Max(.9f,size.Height/480f)));
            int width=(int)Math.Round((prolonged?236:184)*scale),height=(int)Math.Round(36*scale);
            result.Add(new Strip { Area=new Rectangle((size.Width-width)/2,Math.Max(4,size.Height/12),width,height),
                Scale=scale, Lines=new[]{prolonged?"请移开遮挡 · 自动重试中":"正在复核卡面…"} });
            return result;
        }

        internal static void Paint(Graphics g, IEnumerable<Strip> strips)
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var fill = new SolidBrush(Color.FromArgb(19, 32, 50)))
            using (var accent = new SolidBrush(Color.FromArgb(89, 227, 197)))
            using (var gold = new SolidBrush(Color.FromArgb(255, 219, 148)))
            using (var text = new SolidBrush(Color.FromArgb(233, 241, 252)))
            using (var dim = new SolidBrush(Color.FromArgb(183, 199, 222)))
            using (var format = new StringFormat(StringFormatFlags.NoWrap) {
                Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center })
            foreach (var strip in strips)
            {
                if(strip.Roster!=null || strip.DraftHero>0) { DrawDraft(g,strip);continue; }
                if (strip.Shop != null) { DrawShop(g,strip); continue; }
                if (strip.Name != null) { Hud(g,strip); continue; }
                Rectangle rect = strip.Area;
                float scale = strip.Scale;
                var highlight = strip.Featured ? gold : accent;
                g.FillRectangle(fill, rect);
                g.FillRectangle(highlight, rect.X, rect.Y, Math.Max(2, (int)(3 * scale)), rect.Height);
                using (var title = new Font("Microsoft YaHei UI", 15 * scale, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var body = new Font("Microsoft YaHei UI", 13 * scale, GraphicsUnit.Pixel))
                {
                    if (strip.Notice.Length != 0)
                    {
                        int band = (int)Math.Round(24 * scale);
                        var header = new Rectangle(rect.X, rect.Y, rect.Width, band);
                        g.FillRectangle(strip.Notice == "本组高胜率" ? accent : gold, header);
                        g.DrawString(strip.Notice, title, fill,
                            new RectangleF(header.X + 11 * scale, header.Y, header.Width - 16 * scale, band), format);
                        rect.Y += band;
                        rect.Height -= band;
                    }
                    float step = (rect.Height - 10 * scale) / strip.Lines.Length;
                    for (int n = 0; n < strip.Lines.Length; n++)
                    {
                        var r = new RectangleF(rect.X + 12 * scale, rect.Y + 5 * scale + n * step,
                            rect.Width - 19 * scale, step);
                        g.DrawString(strip.Lines[n], n == 0 ? title : body,
                            n == 0 ? highlight : n == strip.WarningLine ? gold :
                            n == strip.LinkLine ? accent : n == 1 ? text : dim, r, format);
                    }
                }
            }
        }
    }

    internal static class OverlayDelta
    {
        internal static bool Position(bool visible,Rectangle actual,Rectangle requested)
        {
            return !visible || actual!=requested;
        }

        static bool Grid(Strip a,Strip b)
        {
            return a.Roster!=null && b.Roster!=null && a.Area==b.Area && a.Scale==b.Scale &&
                a.Columns==b.Columns && a.Rows==b.Rows;
        }

        private static bool CardLayer(List<Strip> strips)
        {
            return strips.Count>0 && strips.All(s=>s.Name!=null && s.Shop==null && s.Roster==null);
        }

        private static bool Close(Rectangle a,Rectangle b,int tolerance)
        {
            return a.IsEmpty==b.IsEmpty && Math.Abs(a.Left-b.Left)<=tolerance &&
                Math.Abs(a.Top-b.Top)<=tolerance && Math.Abs(a.Right-b.Right)<=tolerance &&
                Math.Abs(a.Bottom-b.Bottom)<=tolerance;
        }

        private static void AlignCards(List<Strip> before,List<Strip> next)
        {
            foreach(var item in next)
            {
                // Bound drift relative to the last painted slot, not the last
                // raw OCR box. No text, IDs, tier, rank or notices are reused.
                int px=Math.Max(2,(int)Math.Ceiling(3*item.Scale));
                var match=before.FirstOrDefault(x=>x.Docked==item.Docked && Close(x.Area,item.Area,px) &&
                    Close(x.Corners,item.Corners,px*2) && Close(x.Badge,item.Badge,px*2));
                if(match==null || next.Any(x=>x!=item && x.Area.IntersectsWith(match.Area)))continue;
                item.Area=match.Area;
                item.Scale=match.Scale;
                item.Corners=match.Corners;
                item.Badge=match.Badge;
            }
        }

        // Carry only a position for an independently planned current item.
        // Clear, monitor moves, DPI changes and scene changes break continuity.
        internal static void Align(List<Strip> before,List<Strip> next,Scene scene)
        {
            if(scene!=null && scene.Cards.Count>0 && CardLayer(before) && CardLayer(next))
            {
                AlignCards(before,next);
                return;
            }
            if(before.Count==0 || next.Count==0 || scene==null || !Grid(before[0],next[0])) return;
            var old=before[0];var panel=next[0];
            var used=new bool[panel.Rows*panel.Columns];
            for(int i=0;i<panel.Roster.Length;i++)
            {
                int n=Array.FindIndex(old.Roster,h=>h.Id==panel.Roster[i].Id);
                panel.Cells[i]=n<0 ? -1 : old.Cells[n];
                if(n>=0) used[old.Cells[n]]=true;
            }
            for(int i=0;i<panel.Cells.Length;i++)
            {
                if(panel.Cells[i]>=0) continue;
                int free=Array.IndexOf(used,false);
                panel.Cells[i]=free;
                used[free]=true;
            }

            foreach(var item in next.Where(x=>x.DraftHero>0))
            {
                var match=before.FirstOrDefault(x=>x.DraftHero==item.DraftHero && x.BenchSlot==item.BenchSlot &&
                    x.SidebarSlot==item.SidebarSlot);
                if(match==null || item.Area==match.Area) continue;
                var r=match.Area;
                // Small central OCR jitter only. Slot centres are fixed by the
                // detector. A blocked position must never win over current text.
                if(item.BenchSlot<0 && (Math.Abs(item.Area.X-r.X)>3*item.Scale ||
                    Math.Abs(item.Area.Y-r.Y)>3*item.Scale)) continue;
                if(item.SidebarSlot>=0 && item.Area.Size!=r.Size) continue;
                if(scene.Obstacles.Concat(scene.Choices).Concat(scene.Sidebar).Any(o=>r.IntersectsWith(
                    Rectangle.FromLTRB(o.Left,o.Top,o.Right,o.Bottom)))) continue;
                if(!next.Any(x=>x!=item && x.Area.IntersectsWith(r))) item.Area=r;
            }
        }

        // Lines contains the shop text and card statistics. Include the
        // remaining graphical states, including equipment icons and locks.
        private static bool Same(Strip a,Strip b)
        {
            if(a.Area!=b.Area || a.Scale!=b.Scale || a.Featured!=b.Featured || a.WarningLine!=b.WarningLine ||
                a.LinkLine!=b.LinkLine || a.Notice!=b.Notice || a.Corners!=b.Corners || a.Badge!=b.Badge ||
                a.Name!=b.Name || a.Source!=b.Source || a.Hint!=b.Hint || a.Approximate!=b.Approximate ||
                a.RankText!=b.RankText || a.RankRarity!=b.RankRarity ||
                a.Docked!=b.Docked || a.DraftHero!=b.DraftHero || a.BenchSlot!=b.BenchSlot || a.SidebarSlot!=b.SidebarSlot ||
                a.Comparison?.Short!=b.Comparison?.Short || a.Comparison?.Points!=b.Comparison?.Points ||
                a.Row?.Id!=b.Row?.Id || a.Row?.Tier!=b.Row?.Tier || !a.Lines.SequenceEqual(b.Lines)) return false;
            var x=a.Shop;var y=b.Shop;
            if(x==null || y==null) return x==y;
            return x.Data==y.Data && x.Bought==y.Bought && x.Height==y.Height &&
                x.WrapReason==y.WrapReason && x.WrapAlternative==y.WrapAlternative && x.WrapWarning==y.WrapWarning &&
                x.Labels.SequenceEqual(y.Labels) && x.Slots.Length==y.Slots.Length &&
                x.Slots.Zip(y.Slots,(l,r)=>l.Id==r.Id && l.Bought==r.Bought && l.Locked==r.Locked).All(v=>v);
        }

        // The outermost stroke has width 4 at 320px. Include antialiasing
        // beyond all three shapes, even when a card or association disappears.
        private static Rectangle Ink(Strip s)
        {
            var r=s.Area;
            if(!s.Corners.IsEmpty) r=Rectangle.Union(r,s.Corners);
            if(!s.Badge.IsEmpty) r=Rectangle.Union(r,s.Badge);
            int pad=3+(int)Math.Ceiling(Math.Max(s.Area.Width,s.Corners.Width)/140f);
            r.Inflate(pad,pad);
            return r;
        }

        internal static IEnumerable<Rectangle> Changed(List<Strip> before,List<Strip> next,Rectangle client)
        {
            if(CardLayer(before) && CardLayer(next))
            {
                foreach(var old in before)
                    if(!next.Any(x=>Same(old,x)))yield return Rectangle.Intersect(client,Ink(old));
                foreach(var item in next)
                    if(!before.Any(x=>Same(item,x)))yield return Rectangle.Intersect(client,Ink(item));
                yield break;
            }
            if(before.Count==0 || next.Count==0 || !Grid(before[0],next[0]))
            {
                if(before.Count!=next.Count || before.Any(x=>x.Roster!=null) || next.Any(x=>x.Roster!=null) ||
                    !before.Zip(next,Same).All(same=>same)) yield return client;
                yield break;
            }
            var a=before[0];var b=next[0];
            if(a.Lines[0]!=b.Lines[0]) yield return OverlayLayout.DraftCell(b,-1);
            foreach(int cell in a.Cells.Union(b.Cells))
            {
                int i=Array.IndexOf(a.Cells,cell),j=Array.IndexOf(b.Cells,cell);
                if(i<0 || j<0 || a.Roster[i].Id!=b.Roster[j].Id || a.Lines[i+1]!=b.Lines[j+1] ||
                    (i<a.PriorityCount)!=(j<b.PriorityCount) ||
                    a.Recent.Contains(a.Roster[i].Id)!=b.Recent.Contains(b.Roster[j].Id))
                    yield return OverlayLayout.DraftCell(b,cell);
            }
            foreach(var label in before.Skip(1))
                if(!next.Skip(1).Any(x=>Same(x,label))) yield return label.Area;
            foreach(var label in next.Skip(1))
                if(!before.Skip(1).Any(x=>Same(x,label))) yield return label.Area;
        }

        internal static void Redraw(Graphics g,Rectangle clip,Color key,List<Strip> current)
        {
            // Erase disappeared labels inside the same buffered paint as the
            // replacement. Never clear the entire transparent surface on a patch.
            using(var background=new SolidBrush(key)) g.FillRectangle(background,clip);
            OverlayLayout.Paint(g,current.Where(s=>s.Name!=null ? Ink(s).IntersectsWith(clip) :
                (s.Roster==null && s.DraftHero==0) || s.Area.IntersectsWith(clip)));
        }
    }

    public sealed class OverlayWindow : Form
    {
        // Layered + transparent is needed for click-through across processes.
        // HTTRANSPARENT alone would only pass hits within the same UI thread.
        // Request WS_EX_TOPMOST directly. Form.TopMost can acquire thread-local
        // keyboard focus during handle creation, before ShowWithoutActivation.
        internal const int WindowStyles = 0x80000 | 0x20 | 0x08000000 | 0x80 | 0x8;
        private const int NoActivate = 0x0010, NoOwnerZOrder = 0x0200;
        private static readonly IntPtr TopmostHandle = new IntPtr(-1);
        private List<Strip> strips = new List<Strip>();
        private uint lastDpi;
        private ShopFeed feed;
        internal IEnumerable<Strip> DraftStrips { get { return strips; } }

        // Borrow the planner's icon store on the UI thread. Set before Present
        // when changing hero, selected cards, purchased items or focus.
        internal void SetPlan(ArsenalData data,GearPlan plan,ComboRow[] combos)
        {
            SetPlan(data,plan,combos,false);
        }
        internal void SetPlan(ArsenalData data,GearPlan plan,ComboRow[] combos,bool checkBought)
        {
            feed=plan==null && (combos==null || combos.Length==0) ? null :
                new ShopFeed(data,plan,combos){CheckBought=checkBought};
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, int flags);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        public OverlayWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            ShowIcon = false;
            BackColor = TransparencyKey = Color.FromArgb(1, 2, 3);
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, false);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= WindowStyles;
                return p;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) { m.Result = new IntPtr(-1); return; } // WM_NCHITTEST
            if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; }  // MA_NOACTIVATE
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            OverlayDelta.Redraw(e.Graphics,e.ClipRectangle,BackColor,strips);
            base.OnPaint(e);
        }

        public void Present(Rectangle screenBounds, Scene scene, int heroId, int round, int[] owned)
        {
            if (scene==null) { Clear(); return; }
            PresentCore(screenBounds,scene,heroId,round,owned);
        }

        internal void Recheck(Rectangle bounds,bool prolonged=false)
        {
            feed=null;
            PresentCore(bounds,null,0,0,null,null,prolonged);
        }

        internal void AwaitHero(Rectangle bounds,Scene scene,int hits)
        {
            feed=null;
            if(scene==null) {Clear();return;}
            PresentCore(bounds,scene,0,0,null,hits);
        }

        private void PresentCore(Rectangle screenBounds, Scene scene, int heroId, int round, int[] owned,int? hits=null,bool prolonged=false)
        {
            if (IsDisposed || Disposing) return;
            if (screenBounds.Width < 480 || screenBounds.Height < 270 ||
                screenBounds.Width > 32768 || screenBounds.Height > 32768 ||
                (long)screenBounds.X + screenBounds.Width > int.MaxValue ||
                (long)screenBounds.Y + screenBounds.Height > int.MaxValue)
            {
                Clear();
                return;
            }
            try
            {
                if (Bounds != screenBounds) HideCurrent();
                // Position before reading window DPI so a monitor move does not
                // reuse the old scale. Never change the process DPI setting here.
                if (OverlayDelta.Position(Visible,Bounds,screenBounds) &&
                    !SetWindowPos(Handle, TopmostHandle, screenBounds.X, screenBounds.Y,
                    screenBounds.Width, screenBounds.Height, NoActivate | NoOwnerZOrder))
                {
                    Clear();
                    return;
                }
                uint dpi = GetDpiForWindow(Handle);
                var next = hits.HasValue ? OverlayLayout.PendingIdentity(screenBounds.Size,scene,hits.Value) :
                    scene==null ? OverlayLayout.RefreshNotice(screenBounds.Size,dpi,prolonged) :
                    OverlayLayout.Plan(screenBounds.Size, dpi, scene, heroId, round, owned,feed);
                if (dpi == 0 || next.Count == 0 || Bounds != screenBounds) { Clear(); return; }
                var previous=strips;
                bool full=!Visible || lastDpi!=dpi;
                if(!full) OverlayDelta.Align(previous,next,scene);
                strips=next;
                lastDpi=dpi;
                if (!Visible) Show();
                if(full) Invalidate();
                else foreach(var patch in OverlayDelta.Changed(previous,next,ClientRectangle).Distinct())
                    Invalidate(patch);
            }
            catch (Win32Exception) { Clear(); }
            catch (EntryPointNotFoundException) { Clear(); }
            catch (InvalidOperationException) { Clear(); }
            catch (ArgumentException) { Clear(); }
        }

        public void Clear()
        {
            feed=null;
            HideCurrent();
        }

        private void HideCurrent()
        {
            if (IsDisposed || Disposing) return;
            if (Visible) Hide();
            lastDpi=0;
            strips.Clear();
        }
    }
}
