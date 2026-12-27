using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace HexDesk
{
    internal sealed class ArsenalData : IDisposable
    {
        internal class Effect
        {
            public int Id { get; set; }
            public string Description { get; set; }
        }

        internal sealed class Gear : Effect
        {
            public string Name { get; set; }
            public int Sprite { get; set; }
            public int X { get; set; }
            public int Y { get; set; }
        }

        internal sealed class Index
        {
            public string Patch { get; set; }
            public string Date { get; set; }
            public string Riot { get; set; }
            public Gear[] Equipment { get; set; }
            public Effect[] Effects { get; set; }
        }

        internal class Observation
        {
            public int Count { get; set; }
            public double Win { get; set; }
            public double Pick { get; set; }
            public int[] Items { get; set; }
            public int[] Cards { get; set; }
            public string Metrics { get { return Rates(Win, Pick, Count); } }
        }

        internal sealed class Pathway : Observation
        {
            public bool Ordered { get; set; }
            public Observation[] Starts { get; set; }
            public Observation[] Boots { get; set; }
            public Observation[] Later { get; set; }
        }

        internal sealed class Group : Observation
        {
            public string Name { get; set; }
            public Pathway[] Routes { get; set; }
        }

        internal sealed class Style
        {
            public string Name { get; set; }
            public string Badge { get; set; }
            public int[] Core { get; set; }
            public int[] Extra { get; set; }
            public int[] Main { get; set; }
            public int[] Other { get; set; }
            public string Summary { get; set; }
            public string Tips { get; set; }
            public string Anvils { get; set; }
        }

        internal sealed class Page
        {
            public int Id { get; set; }
            public Group[] Groups { get; set; }
            public Observation[] Popular { get; set; }
            public Observation[] Links { get; set; }
            public Style[] Styles { get; set; }
        }

        internal enum Kind { Text, Section, Heading, Highlight, Warn, Muted }

        internal sealed class Line
        {
            internal string Text;
            internal string Metrics;
            internal int[] Icons;
            internal Kind Kind;
        }

        internal sealed class Entry
        {
            internal string Title, Sub;
            internal int[] Icons;
            internal int Match;
            internal bool CoversRoute;
            internal int Rarity;
            internal readonly List<Line> Lines = new List<Line>();
            internal void Add(string text, Kind kind = Kind.Text, int[] icons = null, string metrics = null)
            {
                if (!string.IsNullOrWhiteSpace(text))
                    Lines.Add(new Line { Text = text, Kind = kind, Icons = icons, Metrics = metrics });
            }
            internal bool Contains(string query)
            {
                return query.Length == 0 || Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || Sub.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || Lines.Any(x => x.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            public override string ToString() { return Title; }
        }

        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private Dictionary<int, string> pages = new Dictionary<int, string>();
        private readonly Dictionary<int, Bitmap> sheets = new Dictionary<int, Bitmap>();
        private string root;
        private Index catalog;
        private Dictionary<int, Gear> gear;
        private Dictionary<int, Aug> cards;
        private Dictionary<int, Effect> effects;
        private Page page;
        // Borrowed by GearPlanner during a single UI-thread Build, after a successful Select.
        internal Page CurrentPage { get { return page; } }
        private HashSet<int> owned;
        private List<Combo> pairs;
        private Dictionary<int, Stat> stats;

        internal ArsenalData(ArsenalData source) { UseSource(source); }

        internal ArsenalData(string root)
        {
            this.root = root;
            using (var file = new StreamReader(Path.Combine(root, "arsenal.dat"), new UTF8Encoding(false, true)))
            {
                catalog = json.Deserialize<Index>(file.ReadLine());
                if (catalog.Patch != Book.Patch || catalog.Date != Book.Date)
                    throw new InvalidDataException("离线版本不一致");
                string line;
                while ((line = file.ReadLine()) != null)
                {
                    int split = line.IndexOf('\t');
                    int id = int.Parse(line.Substring(0, split), CultureInfo.InvariantCulture);
                    pages.Add(id, line.Substring(split + 1));
                }
            }
            gear = catalog.Equipment.ToDictionary(x => x.Id);
            cards = Book.Augments.ToDictionary(x => x.Id);
            effects = catalog.Effects.ToDictionary(x => x.Id);
            if (!cards.Keys.All(effects.ContainsKey) || !Book.Heroes.All(x => pages.ContainsKey(x.Id)))
                throw new InvalidDataException("离线条目缺失");
        }

        // A control retains this provider. Only its immutable source changes.
        // Never share a selected page, calculated stats or a disposable sheet.
        internal void UseSource(ArsenalData other)
        {
            foreach(var sheet in sheets.Values) sheet?.Dispose();
            sheets.Clear();
            root=other.root; catalog=other.catalog; pages=other.pages;
            gear=other.gear; cards=other.cards; effects=other.effects;
            page=null; pairs=null; stats=null; owned=null;
        }

        internal bool IsComplete()
        {
            if(gear.Count==0 || cards.Count!=effects.Count || pages.Count!=Book.Heroes.Count) return false;
            foreach(var item in gear.Values)
                if(GearCatalog.Name(item.Id)!=item.Name) return false;
            foreach(var group in gear.Values.Where(item=>item.Sprite>=0).GroupBy(item=>item.Sprite))
            using(var sheet=Image.FromFile(Path.Combine(root,"item"+group.Key+".png"),true))
                if(group.Any(item=>item.X<0 || item.Y<0 || item.X>sheet.Width-48 || item.Y>sheet.Height-48)) return false;
            foreach(var row in pages)
            {
                var p=json.Deserialize<Page>(row.Value);
                if(p.Id!=row.Key || p.Groups==null || p.Groups.Length==0 || p.Styles==null ||
                   p.Popular==null || p.Links==null || p.Groups.Any(g=>g.Routes==null || g.Routes.Length==0)) return false;
            }
            return true;
        }

        internal bool Select(int hero, int[] selected)
        {
            string source;
            if (!pages.TryGetValue(hero, out source)) return false;
            if (page == null || page.Id != hero)
            {
                var next = json.Deserialize<Page>(source);
                if (next.Id != hero) throw new InvalidDataException();
                pairs = Book.Pairs(hero);
                stats = Book.Stats(hero, 0, new int[0]).ToDictionary(s => s.Id);
                page = next;
            }
            owned = new HashSet<int>(selected ?? new int[0]);
            return true;
        }

        internal void DrawIcon(Graphics g, int id, Rectangle target)
        {
            Gear item;
            if (!gear.TryGetValue(id, out item)) return;
            Bitmap bmp;
            if (item.Sprite >= 0 && !sheets.TryGetValue(item.Sprite, out bmp))
            {
                try
                {
                    using (var original = Image.FromFile(Path.Combine(root, "item" + item.Sprite + ".png")))
                        bmp = new Bitmap(original);
                }
                catch (Exception) { bmp = null; } // A missing sheet should leave names and counts usable.
                sheets.Add(item.Sprite, bmp);
            }
            if (sheets.TryGetValue(item.Sprite, out bmp) && bmp != null)
                g.DrawImage(bmp, target, item.X, item.Y, 48, 48, GraphicsUnit.Pixel);
        }

        public void Dispose()
        {
            foreach (var sheet in sheets.Values) if (sheet != null) sheet.Dispose();
            sheets.Clear();
        }

        private static string Percent(double value)
        {
            return (100 * value).ToString("0.##", CultureInfo.InvariantCulture) + "%";
        }

        internal static string Rates(double win, double pick, int n)
        {
            return "胜率 " + Percent(win) + "   选取 " + Percent(pick) + "   " +
                n.ToString("N0", CultureInfo.InvariantCulture) + " 场" + (n < 1000 ? " · 小样本" : "");
        }

        private string Items(IEnumerable<int> ids, string separator = " + ")
        {
            return string.Join(separator, ids.Select(i => gear[i].Name));
        }

        private string Card(int id) { return cards[id].Name + (owned.Contains(id) ? " ✓" : ""); }
        private string Names(IEnumerable<int> ids) { return string.Join("、", ids.Select(Card)); }
        private static string Grade(int rarity) { return new [] { "", "银", "金", "棱彩" }[rarity]; }
        private void Describe(Entry entry, int id)
        {
            entry.Add(Grade(cards[id].Rarity) + "  ·  " + Card(id), Kind.Section);
            entry.Add(effects[id].Description);
        }

        private void Choices(Entry entry, string heading, Observation[] rows)
        {
            entry.Add(heading, Kind.Section);
            if (rows.Length == 0) entry.Add("此路线没有对应记录", Kind.Muted);
            foreach (var row in rows)
                entry.Add(Items(row.Items), Kind.Text, row.Items, row.Metrics.Replace("   ", "  "));
        }

        // A shared item is a match for navigation only. Never transfer its rate to a build.
        private void MatchGear(Entry entry, int[] ids)
        {
            foreach (var link in page.Links.Where(x => owned.Contains(x.Cards[0]) && ids.Contains(x.Items[0])))
            {
                entry.Match++;
                entry.Add("已选联动  ·  " + Card(link.Cards[0]) + " × " + Items(link.Items) + "\n" +
                    "单卡配单件    " + link.Metrics, Kind.Highlight);
            }
            foreach (var style in page.Styles.Where(s => s.Core.Any(owned.Contains) &&
                (s.Main.Intersect(ids).Any() || ids.All(i => s.Other.Contains(i))) &&
                (s.Badge.Length == 0 || s.Badge == "局内推荐")))
            {
                var common = ids.Intersect(style.Main.Concat(style.Other)).ToArray();
                bool full = style.Core.All(owned.Contains) && common.Length == ids.Length;
                entry.CoversRoute |= full && ids.Length > 1;
                entry.Match++;
                entry.Add("推导  ·  " + (full ? "符合清单" : "部分重合") + "「" + style.Name +
                    "」    " + Names(style.Core.Where(owned.Contains)) + " / " + Items(common), Kind.Highlight);
            }
        }

        private IEnumerable<Entry> Routes()
        {
            foreach (var g in page.Groups.OrderByDescending(x => x.Count))
            {
                int n = 0;
                foreach (var route in g.Routes.OrderByDescending(x => x.Count))
                {
                    var title = g.Name + "  " + (++n) + "    " + Items(route.Items, " → ");
                    var entry = new Entry { Title = title, Sub = route.Metrics, Icons = route.Items };
                    entry.Add(g.Name + " · " + (route.Ordered ? "核心顺序" : "核心组合"), Kind.Heading);
                    entry.Add(Items(route.Items, route.Ordered ? " → " : " + "), Kind.Highlight, route.Items);
                    entry.Add("此路线    " + route.Metrics);
                    entry.Add("该流派    " + g.Metrics, Kind.Muted);
                    MatchGear(entry, route.Items);
                    Choices(entry, "出门装  /  每行一套", route.Starts);
                    Choices(entry, "鞋子", route.Boots);
                    Choices(entry, "后续可选装备", route.Later);
                    entry.Add("按此核心路线分别汇总。各行选取率分母沿用快照，不能相加。", Kind.Muted);
                    yield return entry;
                }
            }
        }

        private IEnumerable<Entry> Popular()
        {
            foreach (var row in page.Popular.OrderByDescending(x => x.Pick))
            {
                int id = row.Items[0];
                var item = gear[id];
                var entry = new Entry { Title = item.Name, Sub = row.Metrics, Icons = row.Items };
                entry.Add(item.Name + "    #" + id, Kind.Heading, row.Items);
                entry.Add("英雄单件    " + row.Metrics);
                MatchGear(entry, row.Items);
                entry.Add("装备说明  ·  Data Dragon " + catalog.Riot, Kind.Section);
                entry.Add(item.Description);
                entry.Add("通用物品资料，本模式的数值或效果可能有调整。", Kind.Muted);
                var routes = page.Groups.SelectMany(g => g.Routes.Where(x => x.Items.Contains(id))
                    .Select(x => g.Name + "  ·  " + Items(x.Items, " → "))).ToList();
                if (routes.Count > 0) entry.Add("含此装备的核心路线", Kind.Section);
                foreach (var route in routes) entry.Add(route);
                foreach (var link in page.Links.Where(x => x.Items[0] == id && !owned.Contains(x.Cards[0])))
                    entry.Add("配 " + Card(link.Cards[0]) + "    " + link.Metrics, Kind.Highlight);
                yield return entry;
            }
        }

        private IEnumerable<Entry> Links()
        {
            foreach (var link in page.Links.OrderByDescending(x => x.Count))
            {
                int card = link.Cards[0];
                var entry = new Entry { Title = Card(card) + " × " + Items(link.Items), Sub = link.Metrics,
                    Icons = link.Items, Match = owned.Contains(card) ? 1 : 0 };
                entry.Add(entry.Title, Kind.Heading, entry.Icons);
                entry.Add("单卡配单件    " + entry.Sub);
                Describe(entry, card);
                entry.Add("装备说明  ·  通用资料，模式内可能有调整", Kind.Section);
                entry.Add(gear[link.Items[0]].Description);
                yield return entry;
            }
            foreach (var pair in pairs.OrderByDescending(x => x.Count))
            {
                var entry = new Entry { Title = Card(pair.First) + " × " + Card(pair.Second),
                    Sub = Rates(pair.Win, pair.Pick, pair.Count),
                    Match = new[] { pair.First, pair.Second }.Count(owned.Contains) };
                entry.Add(entry.Title, Kind.Heading);
                entry.Add("英雄双卡    " + entry.Sub);
                Describe(entry, pair.First);
                Describe(entry, pair.Second);
                yield return entry;
            }
        }

        private IEnumerable<Entry> Styles()
        {
            foreach (var s in page.Styles)
            {
                var entry = new Entry { Title = s.Name, Sub = "推导  ·  " + Names(s.Core),
                    Icons = s.Main.Take(1).ToArray(),
                    Match = s.Core.Count(owned.Contains) * 10 + s.Extra.Count(owned.Contains) };
                entry.Add(s.Name + "  ·  路线参考", Kind.Heading);
                if (s.Badge.Length > 0)
                    entry.Add("原标注「" + s.Badge + "」", s.Badge == "局内推荐" ? Kind.Highlight : Kind.Warn);
                entry.Add("资料条目，未提供整套胜率。装备为候选池。", Kind.Muted);
                if (s.Core.Length > 0) entry.Add("核心海克斯    " + Names(s.Core), Kind.Section);
                if (s.Extra.Length > 0) entry.Add("可搭配    " + Names(s.Extra));
                if (s.Main.Length > 0) entry.Add("核心装备    " + Items(s.Main, "、"), Kind.Text, s.Main);
                if (s.Other.Length > 0) entry.Add("备选装备    " + Items(s.Other, "、"), Kind.Text, s.Other);
                entry.Add(s.Summary);
                if (s.Anvils.Length > 0) entry.Add("锻造器    " + s.Anvils, Kind.Highlight);
                entry.Add(s.Tips);
                foreach (int id in s.Core) Describe(entry, id);
                yield return entry;
            }
            // Also support heroes with no supplied style. Keep each choice conditional on one route.
            var example = page.Groups.SelectMany(g => g.Routes.Select(c => new { Group = g, Route = c }))
                .OrderByDescending(x => x.Route.Count).FirstOrDefault();
            if (example == null) yield break;
            var route = example.Route;
            var plan = new Entry { Title = "推导 · " + example.Group.Name + " 出装示例",
                Sub = "按样本量组合，无整套胜率", Icons = route.Items };
            plan.Add(plan.Title, Kind.Heading);
            if (page.Styles.Length == 0) plan.Add("暂无与具体海克斯联动的路线。", Kind.Warn);
            plan.Add("取样本量最大的核心路线，分别列出该路线下最常见的出门装、鞋子和后续单件。各项来自独立汇总，未统计整套胜率。", Kind.Muted);
            Choices(plan, "出门装", MostCommon(route.Starts));
            plan.Add("核心装备", Kind.Section);
            plan.Add(Items(route.Items, " → "), Kind.Highlight, route.Items);
            Choices(plan, "鞋子", MostCommon(route.Boots));
            Choices(plan, "后续单件参考", MostCommon(route.Later));
            yield return plan;
        }

        private static Observation[] MostCommon(Observation[] rows)
        {
            return rows.OrderByDescending(x => x.Count).Take(1).ToArray();
        }

        private IEnumerable<Entry> DictionaryEntries()
        {
            foreach (var a in cards.Values.OrderByDescending(x => stats.ContainsKey(x.Id))
                .ThenByDescending(x => x.Rarity).ThenBy(x => x.Name))
            {
                Stat stat;
                bool known = stats.TryGetValue(a.Id, out stat);
                var entry = new Entry { Title = Grade(a.Rarity) + "  ·  " + Card(a.Id), Rarity = a.Rarity,
                    Sub = known ? Rates(stat.Win, stat.Pick, stat.Count) : "此英雄暂无单卡样本",
                    Match = owned.Contains(a.Id) ? 1 : 0 };
                entry.Add(entry.Title + "    #" + a.Id + (known && stat.Count > 0 ? "    全轮同色 " + stat.SameColorText : ""), Kind.Heading);
                entry.Add("全轮次    " + entry.Sub, Kind.Highlight);
                entry.Add(effects[a.Id].Description);
                entry.Add("效果取自快照。动态数值以游戏内实际显示为准。", Kind.Muted);
                foreach (var link in page.Links.Where(x => x.Cards[0] == a.Id))
                    entry.Add("配 " + Items(link.Items) + "    " + link.Metrics, Kind.Text, link.Items);
                foreach (var pair in pairs.Where(x => x.First == a.Id || x.Second == a.Id))
                    entry.Add("配 " + Card(pair.First == a.Id ? pair.Second : pair.First) + "    " +
                        Rates(pair.Win, pair.Pick, pair.Count));
                foreach (var style in page.Styles.Where(s => s.Core.Contains(a.Id) || s.Extra.Contains(a.Id)))
                    entry.Add("相关套路  ·  " + style.Name + "   " + style.Badge, Kind.Muted);
                yield return entry;
            }
        }

        internal List<Entry> Entries(int tab, bool prefer)
        {
            var rows = tab == 0 ? Routes() : tab == 1 ? Popular() : tab == 2 ? Links()
                : tab == 3 ? Styles() : DictionaryEntries();
            if (prefer) rows = rows.OrderByDescending(x => x.CoversRoute).ThenByDescending(x => x.Match);
            return rows.ToList();
        }
    }
}
