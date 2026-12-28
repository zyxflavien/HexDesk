using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace HexDesk
{
    public sealed class Hero
    {
        public int Id, Count;
        // ARAMKit champion ranking for this segment. Older snapshots omit both.
        public int Rank;
        public string Tier = "";
        public string Name = "", Title = "", Alias = "";
        public double Win, Pick;
    }

    public sealed class Aug
    {
        public int Id, Rarity;
        public string Name = "";
        internal int IconGroup;
        internal string Terms = "";
    }

    public sealed class Stat
    {
        public int Id, Count;
        public int SameColorRank, SameColorTotal;
        public string SameColorText
        {
            get
            {
                if (Id <= 0 || Count <= 0 || SameColorRank <= 0 || SameColorRank > SameColorTotal)
                    return "—";
                return SameColorRank.ToString(CultureInfo.InvariantCulture) + "/" +
                       SameColorTotal.ToString(CultureInfo.InvariantCulture);
            }
        }
        public double Win, Pick;
        public string Hint = "", Tier = "";
    }

    // A round-specific card observation compared with the same hero's
    // overall rate in this snapshot. Neither population is a control group.
    internal sealed class HeroComparison
    {
        internal readonly decimal BaseRate, CardRate, Points;
        private HeroComparison(Hero hero,Stat card)
        {
            BaseRate=(decimal)hero.Win*100;
            CardRate=(decimal)card.Win*100;
            Points=CardRate-BaseRate;
        }
        internal static HeroComparison For(Hero hero,Stat card)
        {
            if(hero==null || card==null || hero.Count<=0 || card.Count<=0 ||
                !(hero.Win>=0 && hero.Win<=1 && card.Win>=0 && card.Win<=1)) return null;
            return new HeroComparison(hero,card);
        }
        private string Difference(bool compact)
        {
            if(Points==0) return "持平";
            string format=compact && Math.Abs(Points)>=.1m ? "+0.0;-0.0" : "+0.00;-0.00";
            return Points.ToString(format,CultureInfo.InvariantCulture)+(compact?"点":" 个百分点");
        }
        internal string Short => "英雄 "+BaseRate.ToString("0.0",CultureInfo.InvariantCulture)+"%  "+Difference(true);
        internal string Detail => "较英雄整体 "+BaseRate.ToString("0.00",CultureInfo.InvariantCulture)+"%   "+Difference(false);
    }

    public sealed class Combo
    {
        public int First, Second, Count;
        public double Win, Pick;
        internal Combo Copy() { return (Combo)MemberwiseClone(); }
    }

    public sealed class Route
    {
        public string Name = "", Items = "";
        public double Win, Pick;
        public int Count;

        // A nonzero AugmentId denotes an observed card + single item, not a triple.
        public int AugmentId;
        public string MatchedStyle = "";
        public int GroupCount;
        public double GroupWin, GroupPick;
        internal Route Copy() { return (Route)MemberwiseClone(); }
    }

    // Snapshot suggestions are not observations. They have no statistical fields.
    public sealed class PlayStyle
    {
        public string Name = "", Items = "";
        public int[] Cores = new int[0], Synergies = new int[0];
    }

    public static partial class Book
    {
        // A random-mode grant need not correspond to one of the four observed rounds.
        internal const int MaxOwned=6;
        internal static string Variant(int id) => id==1322?"参与击杀":id==3004?"飞弹":"";
        private sealed class Page
        {
            public Image Portrait;
            public readonly Stat[][] Rounds = new Stat[5][];
            public readonly List<Combo> Pairs = new List<Combo>();
            public readonly List<Route> Builds = new List<Route>();
            public readonly List<Route> Links = new List<Route>();
            public readonly List<PlayStyle> Styles = new List<PlayStyle>();
            public readonly Dictionary<PlayStyle, int[]> Matches = new Dictionary<PlayStyle, int[]>();
            public readonly Dictionary<int, string> Hints = new Dictionary<int, string>();
        }

        private sealed class Snapshot
        {
            public string Patch = "", Date = "";
            public readonly List<Hero> Heroes = new List<Hero>();
            public readonly List<Aug> Augments = new List<Aug>();
            public readonly Dictionary<int, string> Names = new Dictionary<int, string>();
            public readonly Dictionary<int, Page> Pages = new Dictionary<int, Page>();
            // The reader fills the catalogue before publishing this snapshot.
            public readonly Lazy<Dictionary<int, int>> Rarities;
            public Snapshot()
            {
                Rarities = new Lazy<Dictionary<int, int>>(() => Augments.ToDictionary(a => a.Id, a => a.Rarity));
            }
        }

        // Load publishes the complete snapshot at once. The UI shares the catalogues
        // and portraits read-only. Query results can be sorted or edited independently.
        private static volatile Snapshot current = new Snapshot();
        public static string Patch { get { return current.Patch; } }
        public static string Date { get { return current.Date; } }
        public static List<Hero> Heroes { get { return current.Heroes; } }
        public static List<Aug> Augments { get { return current.Augments; } }

        public static Image Portrait(int heroId)
        {
            Page page;
            return current.Pages.TryGetValue(heroId, out page) ? page.Portrait : null;
        }

        public static List<Combo> Pairs(int heroId)
        {
            Page page;
            if (!current.Pages.TryGetValue(heroId, out page)) return new List<Combo>();
            return page.Pairs.ConvertAll(p => p.Copy());
        }

        private static string Observed(string name, double win, int count)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} {1:0.00}%（{2}场）",
                name, win * 100, count);
        }

        // Precompute invariant hints once. Item links show the largest sample for
        // this augment, not the most favorable result. Keep the two sources distinct.
        private static void PrepareHints(Page page)
        {
            foreach (var group in page.Links.GroupBy(r => r.AugmentId))
            {
                var item = group.OrderByDescending(r => r.Count).First();
                page.Hints[group.Key] = "配装 " + Observed(item.Items, item.Win, item.Count);
            }
            foreach (var style in page.Styles)
                foreach (int id in style.Cores)
                    if (!page.Hints.ContainsKey(id))
                        page.Hints[id] = "流派 " + style.Name;
        }

        private static string Hint(Snapshot db, Page page, int id, int[] owned)
        {
            string hint;
            page.Hints.TryGetValue(id, out hint);
            if (owned != null && owned.Length > 0)
            {
                foreach (var p in page.Pairs)
                {
                    if (p.First != id && p.Second != id) continue;
                    int partner = p.First == id ? p.Second : p.First;
                    if (Array.IndexOf(owned, partner) < 0) continue;
                    var pair = "双卡 " + Observed(db.Names[partner], p.Win, p.Count);
                    return hint == null ? pair : pair + " · " + hint;
                }
                foreach (var style in page.Styles)
                    if (Array.IndexOf(style.Synergies, id) >= 0 &&
                        style.Cores.Any(core => Array.IndexOf(owned, core) >= 0))
                        return "流派 " + style.Name + (hint == null ? "" : " · " + hint);
            }
            return hint ?? "";
        }

        // The source supplies a rank and S/A/B/C/D tier per hero and round.
        // Neither the tier nor the observed rates are conditional on owned cards.
        public static List<Stat> Stats(int heroId, int round, int[] owned)
        {
            var db = current;
            Page page;
            if (round < 0 || round > 4 || !db.Pages.TryGetValue(heroId, out page))
                return new List<Stat>();
            var rows = page.Rounds[round];
            // HEXBOOK2 preserves ARAMKit's per-hero rank order. Count every
            // observed row of each rarity before callers filter or sort the list.
            var colors = db.Rarities.Value;
            var totals = new int[4];
            var ranks = new int[4];
            foreach (var s in rows)
                if (s.Count > 0) totals[colors[s.Id]]++;
            var result = new List<Stat>(rows.Length);
            foreach (var s in rows)
            {
                int color = colors[s.Id];
                result.Add(new Stat {
                    Id = s.Id, Tier = s.Tier, Count = s.Count, Win = s.Win, Pick = s.Pick,
                    SameColorRank = s.Count > 0 ? ++ranks[color] : 0,
                    SameColorTotal = s.Count > 0 ? totals[color] : 0,
                    Hint = Hint(db, page, s.Id, owned)
                });
            }
            return result;
        }

        public static List<Route> Builds(int heroId, int[] owned)
        {
            Page page;
            var rows = new List<Route>();
            if (!current.Pages.TryGetValue(heroId, out page)) return rows;
            // Direct links have their own observed metrics. Never attach these
            // numbers to a three-item build or invent a joint rate for several cards.
            if (owned != null && owned.Length > 0)
                foreach (var item in page.Links.Where(r => Array.IndexOf(owned, r.AugmentId) >= 0)
                                               .OrderByDescending(r => r.Count))
                    rows.Add(item.Copy());
            var triples = page.Builds.ConvertAll(r => r.Copy());
            if (owned != null && owned.Length > 0)
            {
                foreach (var style in page.Styles)
                {
                    if (style.Cores.Length == 0 || !style.Cores.All(id => Array.IndexOf(owned, id) >= 0))
                        continue;
                    foreach (int i in page.Matches[style])
                        if (triples[i].MatchedStyle.Length == 0) triples[i].MatchedStyle = style.Name;
                }
            }
            rows.AddRange(triples.OrderByDescending(r => r.MatchedStyle.Length > 0));
            return rows;
        }

        public static List<PlayStyle> Styles(int heroId, int[] owned)
        {
            Page page;
            if (!current.Pages.TryGetValue(heroId, out page)) return new List<PlayStyle>();
            IEnumerable<PlayStyle> styles = page.Styles;
            if (owned != null && owned.Length > 0)
                styles = styles.OrderByDescending(s => s.Cores.Intersect(owned).Count())
                               .ThenByDescending(s => s.Synergies.Intersect(owned).Count());
            return styles.Select(s => new PlayStyle {
                Name = s.Name, Items = s.Items, Cores = (int[])s.Cores.Clone(),
                Synergies = (int[])s.Synergies.Clone()
            }).ToList();
        }
    }
}
