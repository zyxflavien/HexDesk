using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

namespace HexDesk
{
    internal sealed class ComboRow
    {
        internal int A, B, Count;
        internal double Win;
        internal bool Complete;
        internal string Title = "", Detail = "", Note = "";
    }

    internal static class ComboGuide
    {
        // Book.Load publishes a new Heroes list for each complete snapshot. Cache only
        // the name lookup and per-pair hero counts. No pooled rates or user selections.
        private static readonly ConditionalWeakTable<List<Hero>, Index> Cache =
            new ConditionalWeakTable<List<Hero>, Index>();

        private sealed class Index
        {
            internal readonly Dictionary<int, string> Names = Book.Augments.ToDictionary(a => a.Id, a => a.Name);
            internal readonly HashSet<int> Heroes = new HashSet<int>();
            internal readonly Dictionary<int, Dictionary<int, int>> Links = new Dictionary<int, Dictionary<int, int>>();

            internal Index(List<Hero> heroes)
            {
                foreach (var hero in heroes)
                {
                    if (!Heroes.Add(hero.Id)) continue;
                    var seen = new HashSet<long>();
                    foreach (var pair in Book.Pairs(hero.Id))
                    {
                        int a = pair.First, b = pair.Second;
                        if (a == b || !Names.ContainsKey(a) || !Names.ContainsKey(b) ||
                            !Observed(pair) || !seen.Add(PairKey(a, b))) continue;
                        CountHero(a, b);
                        CountHero(b, a);
                    }
                }
            }

            private void CountHero(int a, int b)
            {
                Dictionary<int, int> hits;
                if (!Links.TryGetValue(a, out hits)) Links[a] = hits = new Dictionary<int, int>();
                int count;
                hits.TryGetValue(b, out count);
                hits[b] = count + 1;
            }
        }

        private static bool Observed(Combo pair)
        {
            return pair.Count > 0 && pair.Win >= 0 && pair.Win <= 1;
        }

        // Invoked only after BOTH local sources are empty. Consequently every matching
        // pair comes exclusively from other heroes. Count is reserved for local games.
        private static ComboRow[] OtherHeroes(Index index, HashSet<int> owned)
        {
            var result = new List<ComboRow>(3);
            var covered = new HashSet<int>();
            var used = new HashSet<long>();
            while (result.Count < 3)
            {
                int a = 0, b = 0, heroes = 0, priority = -1;
                foreach (int id in owned)
                {
                    Dictionary<int, int> links;
                    if (!index.Links.TryGetValue(id, out links)) continue;
                    foreach (var link in links)
                    {
                        int partner = link.Key;
                        bool complete = owned.Contains(partner);
                        if ((complete && partner < id) || (!complete && owned.Count == Book.MaxOwned) ||
                            used.Contains(PairKey(id, partner))) continue;
                        int tier = complete ? 2 : covered.Contains(id) ? 0 : 1;
                        if (tier < priority || (tier == priority && (link.Value < heroes ||
                            (link.Value == heroes && (id > a || (id == a && partner >= b)))))) continue;
                        a = id;
                        b = partner;
                        priority = tier;
                        heroes = link.Value;
                    }
                }
                if (heroes == 0) break;
                bool both = owned.Contains(b);
                used.Add(PairKey(a, b));
                covered.Add(a);
                if (both) covered.Add(b);
                result.Add(new ComboRow {
                    A = a, B = b, Complete = both,
                    Title = index.Names[a] + " + " + index.Names[b],
                    Detail = "其他英雄参考 · " + heroes + " 位英雄有记录",
                    Note = "非当前英雄 · " + (both ? "已选两张" : "搭配「" + index.Names[b] + "」")
                });
            }
            return result.ToArray();
        }

        // The displayed win rate always comes from a single observed pair.
        // Wilson's lower bound is only a sorting heuristic, never a predicted win rate.
        private static double Rank(ComboRow row)
        {
            if (row.Count == 0) return 0;
            const double z = 1.96;
            double n = row.Count, p = row.Win;
            return (n * p + z * z / 2 - z * Math.Sqrt(n * p * (1 - p) + z * z / 4)) / (n + z * z);
        }

        private static int Grade(ComboRow row)
        {
            return row.Count >= 1000 ? 3 : row.Count >= 300 ? 2 : row.Count > 0 ? 1 : 0;
        }

        private static long PairKey(int a, int b)
        {
            return ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
        }

        internal static ComboRow[] Build(int heroId, int[] held)
        {
            var index = Cache.GetValue(Book.Heroes, heroes => new Index(heroes));
            if (!index.Heroes.Contains(heroId)) return Array.Empty<ComboRow>();
            var names = index.Names;
            var owned = new HashSet<int>((held ?? Array.Empty<int>()).Where(names.ContainsKey));
            // An unrecognized selection is not a request for unrelated popular pairs.
            if (owned.Count > Book.MaxOwned || (owned.Count == 0 && held != null && held.Length != 0))
                return Array.Empty<ComboRow>();

            var rows = new List<ComboRow>();
            var seen = new HashSet<long>();
            void Add(int a, int b, Combo pair, string style)
            {
                if (a == b || !names.ContainsKey(a) || !names.ContainsKey(b)) return;
                bool first = owned.Contains(a), second = owned.Contains(b);
                if (owned.Count > 0 && !first && !second) return;
                if (owned.Count == Book.MaxOwned && !(first && second)) return;
                if (!seen.Add(PairKey(a, b))) return;
                // With one half already held, A is that half and B is the potential addition.
                if (!first && second) { int tmp = a; a = b; b = tmp; }
                var row = new ComboRow {
                    A = a, B = b, Title = names[a] + " + " + names[b], Complete = first && second
                };
                string state = row.Complete ? "已成型" : owned.Count == 0 ? "热门" : "可补";
                if (pair != null)
                {
                    row.Count = pair.Count;
                    row.Win = pair.Win;
                    row.Detail = string.Format(CultureInfo.InvariantCulture,
                        "{0} · 双卡 {1:0.00}% · {2:N0} 场{3}", state, pair.Win * 100, pair.Count,
                        pair.Count < 300 ? " · 样本极少" : pair.Count < 1000 ? " · 小样本" : "");
                    row.Note = owned.Count > 0 && !row.Complete ? "可补「" + names[b] + "」" : "全轮双卡统计";
                    if (owned.Count >= 2 && (!row.Complete || owned.Count > 2))
                        row.Note += " · 仅统计这两张";
                }
                else
                {
                    row.Detail = state + " · 流派参考 · 无双卡样本";
                    row.Note = "流派「" + style + "」";
                }
                rows.Add(row);
            }

            foreach (var pair in Book.Pairs(heroId))
                if (Observed(pair))
                    Add(pair.First, pair.Second, pair, "");

            if (owned.Count == 0)
                return rows.OrderByDescending(r => r.Count).ThenByDescending(Rank)
                    .ThenBy(r => r.A).ThenBy(r => r.B).ToArray();

            // Only explicit two-core or single-core + synergy relationships are usable.
            // Do not turn two support cards, or part of a larger core, into a new pairing.
            foreach (var style in Book.Styles(heroId, null))
            {
                if (style.Cores.Length == 2) Add(style.Cores[0], style.Cores[1], null, style.Name);
                else if (style.Cores.Length == 1)
                    foreach (int partner in style.Synergies) Add(style.Cores[0], partner, null, style.Name);
            }

            if (rows.Count == 0) return OtherHeroes(index, owned);
            var result = rows.Where(r => r.Complete).OrderByDescending(Grade).ThenByDescending(Rank)
                .ThenByDescending(r => r.Count).ThenBy(r => r.A).ThenBy(r => r.B).ToList();
            var suggestions = rows.Where(r => !r.Complete).ToList();
            // Count distinct observed links for a potential addition, never pool their matches.
            var links = suggestions.Where(r => r.Count >= 300).GroupBy(r => r.B)
                .ToDictionary(g => g.Key, g => g.Count());
            foreach (var r in suggestions)
            {
                int n;
                if (r.Count >= 300 && links.TryGetValue(r.B, out n) && n > 1)
                    r.Note = "可补「" + names[r.B] + "」 · 分别与 " + n + " 张已选有双卡记录";
            }

            // Cover several held cards in a short list. Within each pass prefer a new
            // partner. Very small observations and unmeasured styles have separate passes.
            foreach (var group in suggestions.GroupBy(r => Math.Min(Grade(r), 2)).OrderByDescending(g => g.Key))
            {
                var remaining = group.ToList();
                var used = new Dictionary<int, int>();
                var partners = new HashSet<int>();
                while (remaining.Count > 0)
                {
                    var next = remaining.OrderBy(r => used.ContainsKey(r.A) ? used[r.A] : 0)
                        .ThenByDescending(Grade).ThenBy(r => partners.Contains(r.B))
                        .ThenByDescending(r => r.Count >= 300 ? links[r.B] : 0)
                        .ThenByDescending(Rank).ThenByDescending(r => r.Count)
                        .ThenBy(r => r.A).ThenBy(r => r.B).First();
                    remaining.Remove(next);
                    result.Add(next);
                    partners.Add(next.B);
                    used[next.A] = used.ContainsKey(next.A) ? used[next.A] + 1 : 1;
                }
            }
            return result.ToArray();
        }
    }
}
