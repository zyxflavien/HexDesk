using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Row = HexDesk.ArsenalData.Observation;
using Core = HexDesk.ArsenalData.Pathway;
using Gear = HexDesk.GearCatalog;

namespace HexDesk
{
    internal sealed class ShopCandidate
    {
        internal int Id, Count;
        internal double Win, Pick;
        internal string Name = "", Reason = "";
    }

    internal sealed class GearStep
    {
        internal int Id;
        internal bool Bought, Locked;
        internal string Name = "", Stage = "", Reason = "", Evidence = "", Parts = "", Alternative = "";
    }

    internal sealed class GearPlan
    {
        internal string Summary = "", Evidence = "", Warning = "", Start = "", Boots = "",
            Next = "", Reason = "", Alternative = "", Cards = "";
        internal GearStep[] Steps = new GearStep[0], Options = new GearStep[0];
        internal ShopCandidate[] NextChoices = new ShopCandidate[0];
    }

    internal static class GearPlanner
    {
        private const int Fate = 3081;
        private const int Reliable = 1000;
        private static readonly string[] FocusNames = { "常规", "抗物理", "抗魔法", "重伤", "打前排" };

        internal static GearPlan Build(ArsenalData data, int heroId, int[] held, int[] bought, int focus)
        {
            var selected = (held ?? new int[0]).Distinct().OrderBy(i => i).ToArray();
            if (data == null || !data.Select(heroId, selected) || data.CurrentPage == null)
                return new GearPlan { Summary = "暂无出装资料", Warning = "请确认英雄与本地装备快照。" };
            return new Planner(data.CurrentPage, selected, bought ?? new int[0],
                focus >= 0 && focus < FocusNames.Length ? focus : 0).Run();
        }

        private sealed class RouteChoice
        {
            internal Core Row;
            internal string Group;
            internal double Score;
            internal int First { get { return Row.Ordered && Row.Items.Length > 0 ? Row.Items[0] : 0; } }
        }

        private sealed class Candidate
        {
            internal int Id;
            internal Row Popular;
            internal readonly List<Row> Links = new List<Row>();
            internal readonly HashSet<int> PrimaryLinks = new HashSet<int>();
            internal readonly List<string> Notes = new List<string>();
            internal readonly HashSet<int> Related = new HashSet<int>();
            internal double Weight;
            internal bool Target;
        }

        private static bool OneOf(int id, params int[] pool) { return Array.IndexOf(pool, id) >= 0; }
        private static bool Big(int id) { return Gear.Legendary(id) && !Gear.Boots(id); }
        private static readonly int[] Immolate = { 3068, 6664 };
        private static readonly int[] Hydra = { 3748, 3074, 6698 };

        private static string Number(int n) { return n.ToString("N0", CultureInfo.InvariantCulture); }
        private static string Sample(Row row)
        {
            return (100 * row.Win).ToString("0.##", CultureInfo.InvariantCulture) + "% · " +
                Number(row.Count) + " 场" + (row.Count < Reliable ? "（小样本）" : "");
        }
        private static string Names(IEnumerable<int> ids, string separator = " → ")
        {
            return string.Join(separator, ids.Select(i => Gear.Name(i)).Where(s => !string.IsNullOrEmpty(s)));
        }
        private static string Trait(int id)
        {
            // Short descriptions from the local item snapshot keep the first-item comparison readable.
            switch (id)
            {
                case 3032: return "攻速·普攻叠暴击";
                case 6676: return "穿甲·低血量处决";
                case 6672: return "攻速·三击特效";
                case 3087: return "双攻·连锁闪电";
                case 3084: return "生命·蓄力叠血";
                case 3153: return "吸血·当前生命伤害";
                case 3118: return "大招急速·灼烧";
                case 6655: return "法强·多目标回声";
                case 2503: return "法力·持续伤害";
                case 6653: return "生命·百分比灼烧";
            }
            string tag = Gear.Tags(id) ?? "";
            return tag.Length == 0 ? "参考总价 " + Gear.Cost(id) : tag;
        }
        private static string Parts(int id)
        {
            var pieces = (Gear.Parts(id) ?? new int[0]).Where(i => Gear.Name(i).Length > 0)
                .Select(i => Gear.Name(i) + (Gear.Cost(i) > 0 ? " " + Gear.Cost(i) : "")).ToArray();
            string cost = Gear.Cost(id) > 0 ? "参考总价 " + Gear.Cost(id) : "价格待核";
            return cost + (pieces.Length == 0 ? "" : " · " + string.Join(" + ", pieces));
        }

        // Item groups below describe mechanics, not proc guarantees or win-rate multipliers.
        private static bool OnHit(int id) { return OneOf(id,3153,3115,3091,3124,3302,2510,6672,3748); }
        private static bool Area(int id)
        {
            return OneOf(id,3085,3087,6655,3118,3068,6664,3074,3748,6698,2502);
        }
        private static bool Burn(int id) { return OneOf(id,2503,6653,3118,3068,6664); }
        private static bool Crit(int id)
        {
            return OneOf(id,3031,3032,3033,3036,3046,3085,3094,3095,3508,6673,6675,6676,2512,2523,3039,123430);
        }
        private static bool Mana(int id) { return OneOf(id,3003,3004,3119,3110,3118,2503,6655,6657,2526); }
        private static bool Health(int id)
        {
            return OneOf(id,3084,3083,2501,2502,2504,3065,3068,3119,3748,6664,6665,3039,3075,3143,4401);
        }
        private static bool Physical(int id)
        {
            return OneOf(id,3047,3157,6333,3075,3143,3110,2502,3068,6662,3742,6665,3190);
        }
        private static bool Magic(int id)
        {
            return OneOf(id,3111,3102,3156,3091,3139,3065,4401,2504,6664,6665,8020,3190);
        }
        private static bool Fits(int id, int focus)
        {
            switch (focus)
            {
                case 1: return Physical(id);
                case 2: return Magic(id);
                case 3: return OneOf(id,3033,3165,3075,6609);
                case 4: return OneOf(id,3153,3036,3033,3071,6694,3302,6653,3135,8010,8020);
                default: return false;
            }
        }
        private static string Purpose(int id)
        {
            switch (id)
            {
                case 3075: return "被普攻时对攻击者施加重伤";
                case 3165: return "魔法伤害施加重伤";
                case 3033: case 6609: return "物理伤害施加重伤";
                case 3047: return "护甲与普攻减伤";
                case 3111: return "魔抗与韧性";
                default: return Trait(id);
            }
        }

        private sealed class Planner
        {
            private readonly GearPlan result = new GearPlan();
            private readonly ArsenalData.Page page;
            private readonly Dictionary<int,string> cards;
            private readonly int focus;
            private readonly List<int> bought = new List<int>();
            private readonly List<int> order = new List<int>();
            private readonly List<string> warnings = new List<string>();
            private readonly Dictionary<int,Candidate> pool = new Dictionary<int,Candidate>();
            private readonly List<RouteChoice> routes;
            private readonly List<RouteChoice> firsts = new List<RouteChoice>();
            private readonly HashSet<int> cautions = new HashSet<int>();
            private readonly HashSet<int> usedCards = new HashSet<int>();
            private readonly Dictionary<int,Row> popular;
            private readonly int locked;
            private readonly bool fate;
            private readonly bool invalidPurchases;
            private RouteChoice chosen;
            private int situational, boot;
            private bool Open { get { return fate && locked == 0; } }

            private bool Incompatible(int a,int b)
            {
                if (a==b || (Gear.Boots(a) && Gear.Boots(b))) return true;
                // Exact quest sets only. Never include the component, reward or Stridebreaker.
                if (cards.ContainsKey(1361) && Immolate.Contains(a) && Immolate.Contains(b)) return false;
                if (cards.ContainsKey(2141) && Hydra.Contains(a) && Hydra.Contains(b)) return false;
                return Gear.Conflict(a,b) || Gear.Conflict(b,a);
            }

            private void Quest(int card, int[] required, int reward)
            {
                usedCards.Add(card);
                if (bought.Contains(reward))
                {
                    Warn(cards[card]+" · 已记录任务奖励，保留原记录。");
                    return;
                }
                foreach (int id in required)
                {
                    Target(card,id,"任务指定装备");
                    var c=Get(id);
                    if (c!=null && c.Target) c.Weight+=70;
                }
                Warn(cards[card]+" · 仅任务允许规划同类装备，已记 "+required.Count(bought.Contains)+
                    "/"+required.Length+"，奖励"+Gear.Name(reward)+"以局内为准。");
            }

            internal Planner(ArsenalData.Page page, int[] selected, int[] prior, int focus)
            {
                this.page = page;
                this.focus = focus;
                cards = Book.Augments.Where(a => selected.Contains(a.Id)).OrderBy(a=>a.Id)
                    .ToDictionary(a=>a.Id, a=>a.Name);
                fate = cards.ContainsKey(Fate);
                result.Cards = string.Join("、", cards.Values);
                foreach (int i in prior)
                {
                    if (i <= 0 || string.IsNullOrEmpty(Gear.Name(i)) || bought.Any(j=>Incompatible(i,j)) || bought.Count==6)
                    {
                        Warn("已购记录有未知、重复、互斥或超出六格的装备，请核对后撤销误记。");
                        continue;
                    }
                    bought.Add(i);
                }
                invalidPurchases = bought.Count != prior.Length;
                order.AddRange(bought);
                locked = fate ? bought.FirstOrDefault(Big) : 0;
                if (fate)
                {
                    warnings.Insert(0, Open ? "命运之武器：首件传说装备不可出售，请先核对首件。"
                        : "命运之武器：" + Gear.Name(locked) + " 已锁定，不可出售。误记请手动撤销。");
                    usedCards.Add(Fate);
                }
                if (selected.Length != cards.Count) Warn("已忽略未知卡号。");
                popular = (page.Popular ?? Array.Empty<Row>()).Where(r=>r!=null && r.Items!=null &&
                    r.Items.Length==1 && r.Count>0 && r.Win>=0 && r.Win<=1 && r.Pick>=0 && r.Pick<=1)
                    .GroupBy(r=>r.Items[0]).ToDictionary(g=>g.Key,g=>g.First());
                routes = (page.Groups ?? Array.Empty<ArsenalData.Group>())
                    .SelectMany(g=>g.Routes.Select(c=>new RouteChoice {Group=g.Name,Row=c}))
                    .Where(x=>x.Row.Count>0 && x.Row.Items.Length>0).ToList();
            }

            private void Warn(string message)
            {
                if (!warnings.Contains(message)) warnings.Add(message);
            }
            private Candidate Add(int id)
            {
                Candidate c;
                if (pool.TryGetValue(id,out c)) return c;
                if (id<=0 || string.IsNullOrEmpty(Gear.Name(id)) || (!Big(id) && !Gear.Boots(id))) return null;
                Row p;
                popular.TryGetValue(id,out p);
                c = new Candidate { Id=id, Popular=p };
                pool.Add(id,c);
                return c;
            }
            private void Relate(Candidate c,int card,double points,string note)
            {
                if (c==null) return;
                c.Related.Add(card);
                c.Weight += points;
                c.Notes.Add(cards[card] + " · " + note);
            }

            private void Collect()
            {
                foreach (int id in popular.Keys) Add(id);
                foreach (var route in routes)
                {
                    foreach (int id in route.Row.Items) Add(id);
                    foreach (var row in route.Row.Boots.Concat(route.Row.Later)) Add(row.Items[0]);
                }
                foreach (var style in page.Styles)
                {
                    var matched = style.Core.Where(cards.ContainsKey).ToArray();
                    if (matched.Length==0) continue;
                    if (!string.IsNullOrEmpty(style.Badge) && style.Badge!="局内推荐")
                    {
                        foreach (var id in matched) cautions.Add(id);
                        Warn(string.Join("、",matched.Select(i=>cards[i])) + " · 快照提示「" + style.Badge + "」。");
                        continue;
                    }
                    if (matched.Length!=style.Core.Length) continue;
                    foreach (int item in style.Main.Concat(style.Other).Distinct())
                    {
                        var c = Add(item);
                        if (c==null) continue;
                        c.Weight += (style.Main.Contains(item) ? 16 : 8) +
                            4 * style.Extra.Count(cards.ContainsKey);
                        c.Related.UnionWith(matched);
                        c.Related.UnionWith(style.Extra.Where(cards.ContainsKey));
                        c.Notes.Add(string.Join("、",matched.Select(i=>cards[i]))+" · 路线参考「"+style.Name+"」");
                    }
                }
                foreach (var row in page.Links.Where(x=>cards.ContainsKey(x.Cards[0])))
                {
                    var c=Add(row.Items[0]);
                    if (c==null) continue;
                    int card=row.Cards[0];
                    c.Links.Add(row);
                    // Co-occurrence alone does not establish a benefit or an observed first purchase.
                    if (cautions.Contains(card) || card==Fate) continue;
                    bool below = c.Popular!=null && row.Win + .02 < c.Popular.Win;
                    double points = below ? 0 : row.Count<Reliable ? 4 : 24;
                    c.Weight+=points;
                    if (points>0) c.Related.Add(card);
                    if (!below && row.Count>=Reliable && row==page.Links.Where(x=>x.Cards[0]==card)
                        .OrderByDescending(x=>x.Count).First()) c.PrimaryLinks.Add(card);
                    c.Notes.Add(cards[card] + (below ? " · 关联胜率偏低，仅列样本" :
                        row.Count<Reliable ? " · 单件小样本" : " · 有单件搭配记录"));
                }
                foreach (int card in cards.Keys)
                {
                    switch (card)
                    {
                        case 1152: Target(card,3084,"任务需要心之钢，尽早叠层"); break;
                        case 1336: Target(card,3031,"升级暴击伤害"); break;
                        case 1320: Target(card,6676,"尽早积累处决阈值"); break;
                        case 1318: Target(card,3157,"强化凝滞"); break;
                        case 3150: Target(card,4646,"强化范围引爆"); break;
                        case 2157: Target(card,6333,"强化承伤与参与击杀回复"); break;
                        case 2140: Target(card,3074,"技能触发顺劈"); break;
                        case 2143: Target(card,6610,"强化回复"); break;
                        case 1379: Target(card,124011,"强化攻击治疗"); break;
                        case 1156:
                            Target(card,3089,"巫师帽任务"); Target(card,3157,"巫师帽任务"); break;
                        case 1361: Quest(card,Immolate,223069); break;
                        case 2141: Quest(card,Hydra,226668); break;
                    }
                }
                // If this hero has no on-hit options at all, an explicit mechanics fallback
                // is allowed for a matching role, without attaching any hero item sample.
                if (cards.ContainsKey(1029) && !cautions.Contains(1029) && routes.Count>0 && !pool.Keys.Any(OnHit))
                {
                    string role=routes.OrderByDescending(r=>r.Row.Count).First().Group;
                    if (role=="AP") Add(3115);
                    else if (role=="坦克" || role=="战士") Add(3748);
                    else if (role!="功能") Add(3153);
                }
                foreach (var c in pool.Values)
                    foreach (int card in cards.Keys)
                        if (!cautions.Contains(card)) Mechanism(c,card);
            }

            private void Target(int card, int item, string reason)
            {
                if (cautions.Contains(card)) return;
                var c=Add(item);
                if (c==null || bought.Any(i=>i!=item && Incompatible(i,item)))
                {
                    Warn(cards[card]+" 的目标装备不可用或与已购冲突。");
                    return;
                }
                c.Target=true;
                Relate(c,card,75,reason);
            }

            private void Mechanism(Candidate c, int card)
            {
                int id=c.Id;
                switch (card)
                {
                    case Fate:
                        if (Area(id)) Relate(c,card,10,"范围伤害有助覆盖阵亡前 3 秒窗口");
                        else if (Burn(id)) Relate(c,card,9,"持续伤害有助维持 3 秒窗口");
                        break;
                    case 1029:
                        if (OnHit(id)) Relate(c,card,OneOf(id,3153,3115,3091,3124,3302)?45:32,
                            "技能附带攻击特效，同一目标冷却 1 秒");
                        break;
                    case 1092:
                        if (Burn(id)) Relate(c,card,45,"持续伤害可暴击");
                        else if (OnHit(id)||Area(id)||OneOf(id,6699,4646,3100,3095))
                            Relate(c,card,36,"装备伤害可暴击，具体触发以局内为准");
                        else if (Crit(id)) Relate(c,card,8,"补暴击，注意卡片已给 25%");
                        break;
                    case 2127:
                        if (OnHit(id)||Area(id)||Burn(id)) Relate(c,card,31,"强化装备伤害");
                        break;
                    case 1045:
                        if (Burn(id)) Relate(c,card,38,"灼烧联动基础技能冷却");
                        break;
                    case 1225: case 1087: case 1058: case 2010:
                        if (OnHit(id)) Relate(c,card,31,"围绕普攻特效搭配");
                        break;
                    case 1048: case 1077: case 1047: case 1328: case 1080: case 2009:
                        if (id==3031) Relate(c,card,38,"加强暴击伤害");
                        else if (id==123430 && OneOf(card,1048,2009)) Relate(c,card,36,"法强与暴击兼顾");
                        else if (Crit(id)) Relate(c,card,14,"补充暴击属性，留意上限");
                        break;
                    case 3018:
                        if (OneOf(id,3032,3046,3085,3153,6672,3115,3006)) Relate(c,card,28,"攻速可转为暴击伤害");
                        break;
                    case 3131:
                        if (OnHit(id)) Relate(c,card,32,"低血量获得攻速，增加普攻特效机会");
                        break;
                    case 1007:
                        if (OneOf(id,3031,3072,3074,2517,6333,2501,126697)) Relate(c,card,25,"提高攻击力收益");
                        break;
                    case 1389:
                        if (OneOf(id,3031,3072,3089,4645)) Relate(c,card,20,"偏向高攻击力或高法强");
                        break;
                    case 1051:
                        if (OneOf(id,3032,3046,3085,3153,6672,3115,3006)) Relate(c,card,22,"加快第四次普攻");
                        break;
                    case 1044:
                        if (OneOf(id,3116,6662,6694,3153)) Relate(c,card,28,"提供可强化的减速");
                        break;
                    case 2018:
                        if (OneOf(id,3115,2510,3087,124011)) Relate(c,card,24,"攻速可转为技能急速");
                        break;
                    case 2016: case 1056: case 1311: case 3036: case 3059:
                        if (Mana(id)) Relate(c,card,25,"利用装备法力值");
                        if (card==2016 && OneOf(id,3124,3085,2510)) Relate(c,card,29,"兼顾攻击特效");
                        break;
                    case 1181: case 1041: case 2102: case 1323: case 1036:
                        if (Health(id)) Relate(c,card,22,"偏向高生命值装备");
                        break;
                    case 1324:
                        if (Magic(id)||Physical(id)) Relate(c,card,21,"双抗转为治疗与护盾强度");
                        break;
                    case 1319:
                        if (OneOf(id,3068,6664)) Relate(c,card,49,"利用献祭赚取金币");
                        break;
                    case 1996:
                        if (OneOf(id,3078,3100,3508,6662,2510)) Relate(c,card,48,"强化咒刃");
                        break;
                    case 1349: case 3055: case 1088:
                        if (OneOf(id,3118,2512,6696,3073)) Relate(c,card,25,"围绕终极技能搭配");
                        break;
                    case 1205:
                        if (OneOf(id,3004,2501,3146,6696,3087)) Relate(c,card,24,"额外攻击力可转法强");
                        break;
                    case 1206:
                        if (OneOf(id,4633,3146,3115,3087)) Relate(c,card,24,"法强可转攻击力");
                        break;
                    case 1002:
                        if (OneOf(id,3157,2502,3084,3107,3190,3146,3152)) Relate(c,card,28,"利用装备冷却缩减");
                        break;
                }
            }

            private bool Free(int id)
            {
                return pool.ContainsKey(id) && Allowed(id) && !order.Any(j=>Incompatible(id,j));
            }
            private bool Allowed(int id)
            {
                // 回归基本功 seals the ultimate. Keep purchases, but do not suggest new ultimate-only effects.
                return !cards.ContainsKey(1004) || !OneOf(id,3118,6696,2512,3073);
            }
            private Candidate Get(int id)
            {
                Candidate c;
                return pool.TryGetValue(id,out c) ? c : null;
            }

            private void RankRoutes()
            {
                var baseline=routes.OrderByDescending(r=>r.Row.Count).First().Row;
                int max=baseline.Count;
                foreach (var r in routes)
                {
                    double score = 9*Math.Log((double)r.Row.Count/max);
                    if (r.Row.Count<Reliable) score-=18;
                    // Weak priors must not move a hero to a much less successful branch by themselves.
                    if (r.Row.Count>=Reliable && baseline.Count>=Reliable && r.Row.Win+.03<baseline.Win)
                        score-=12;
                    foreach (var id in r.Row.Items)
                    {
                        if (bought.Contains(id)) score+=42;
                        else if (!Free(id)) score-=65;
                        var c=Get(id);
                        if (c!=null) score+=Math.Min(45,c.Weight)*.65;
                        if (Fits(id,focus)) score+=12;
                    }
                    if (locked!=0 && r.First==locked) score+=48;
                    if (Open && (Area(r.First)||Burn(r.First))) score+=7;
                    r.Score=score;
                }
                routes.Sort((a,b)=>{
                    int cmp=b.Score.CompareTo(a.Score);
                    if (cmp==0) cmp=b.Row.Count.CompareTo(a.Row.Count);
                    if (cmp==0) cmp=string.CompareOrdinal(a.Group,b.Group);
                    return cmp!=0 ? cmp : a.First.CompareTo(b.First);
                });
                // A first slot requires an observed order. A popular item or link is never sufficient.
                firsts.AddRange(routes.Where(r=>Big(r.First) && Free(r.First))
                    .OrderByDescending(r=>r.Row.Count>=Reliable)
                    .GroupBy(r=>r.First).Select(g=>g.First()).OrderByDescending(r=>r.Row.Count>=Reliable)
                    .ThenByDescending(r=>r.Score));
                chosen = Open ? firsts.FirstOrDefault() : routes[0];
            }

            private void Context()
            {
                if (focus==0 || order.Any(i=>Fits(i,focus))) return;
                bool magic = chosen.Group=="AP" || chosen.Group=="功能";
                bool tank = chosen.Group=="坦克";
                int id=0;
                switch(focus)
                {
                    case 1: id=magic?3157:tank?3143:6333; break;
                    case 2: id=magic?3102:tank?2504:3156; break;
                    case 3: id=magic?3165:tank?3075:chosen.Group=="战士"?6609:3033; break;
                    case 4: id=magic?6653:tank?8020:chosen.Group=="战士"?3071:3036; break;
                }
                Add(id);
                if (Free(id)) situational=id;
                else
                {
                    if (focus==3) Add(6609);
                    var alt = pool.Values.Where(c=>Free(c.Id) && Big(c.Id) && Fits(c.Id,focus))
                        .OrderByDescending(c=>c.Popular==null ? 0 : c.Popular.Count).FirstOrDefault();
                    if (alt!=null) situational=alt.Id;
                    else Warn("已购装备限制了"+FocusNames[focus]+"选择。");
                }
            }

            private double Score(int id, int position)
            {
                var c=pool[id];
                int index=Array.IndexOf(chosen.Row.Items,id);
                int later=Array.FindIndex(chosen.Row.Later,r=>r.Items[0]==id);
                double baseline=index>=0 ? 59-10*index : later>=0 ? 30-4*later : 0;
                if (c.Popular!=null) baseline+=Math.Min(15,Math.Log(1+c.Popular.Count));
                double score = baseline + c.Weight + 9*c.Related.Count(i=>!usedCards.Contains(i));
                if (c.PrimaryLinks.Any(i=>!usedCards.Contains(i))) score+=25;
                if (index<0 && later<0 && !c.Target && c.Links.Count==0)
                {
                    // Avoid stacking several off-role items solely because they share an effect.
                    if (chosen.Group=="坦克" && OneOf(id,4646,3087,6655,3118,6672,3031,3124)) score-=30;
                    if (chosen.Group=="AP" && OneOf(id,3074,3748,6698,3085,6672,3091)) score-=24;
                }
                if (id==situational) score+=position==0?6:90;
                if (position==0 && !c.Target && !routes.Any(r=>r.First==id)) score-=30;
                if (index==0 && position==0) score+=8;
                if (Open && position==1 && (Area(id)||Burn(id))) score+=8;
                return score;
            }

            private int ChooseBoot()
            {
                int[] options = chosen.Row.Boots.Select(b=>b.Items[0]).ToArray();
                if (focus==1) Add(3047);
                if (focus==2) Add(3111);
                return pool.Values.Where(c=>Gear.Boots(c.Id) && Free(c.Id))
                    .OrderByDescending(c=> Fits(c.Id,focus))
                    .ThenByDescending(c=>c.Weight + (options.Contains(c.Id) ? 30 - 6*Array.IndexOf(options,c.Id) : 0))
                    .ThenByDescending(c=>c.Popular==null?0:c.Popular.Count).ThenBy(c=>c.Id)
                    .Select(c=>c.Id).FirstOrDefault();
            }

            // Popular is the only source of displayed metrics. Route order, links and
            // card rules affect the decision, never the population of the observation.
            private static double ItemSupport(Row row)
            {
                if (row==null) return -12;
                double confidence=row.Count/(row.Count+(double)Reliable);
                double rate=Math.Max(-.10,Math.Min(.10,row.Win-.50));
                return 1.6*Math.Log(1+row.Count) + 100*rate*confidence -
                    (row.Count<Reliable ? 10 : 0);
            }

            private Dictionary<int,RouteChoice> NextRoutes()
            {
                // First not-yet-owned core on an observed order. Do not compare
                // against any projected purchases, even those on the chosen route.
                var next=new Dictionary<int,RouteChoice>();
                foreach (var r in Open ? firsts : routes)
                {
                    if (!r.Row.Ordered) continue;
                    int id=r.Row.Items.FirstOrDefault(i=>!bought.Contains(i));
                    if (id==0 || next.ContainsKey(id)) continue;
                    if (!Open && r.Row.Items.Any(i=>!bought.Contains(i) && !Free(i))) continue;
                    next.Add(id,r);
                }
                return next;
            }

            private double ShopScore(Candidate c,int position,RouteChoice route)
            {
                int id=c.Id;
                double support=ItemSupport(c.Popular);
                if (Gear.Boots(id))
                {
                    var shoes=chosen.Row.Boots;
                    int rank=Array.FindIndex(shoes,r=>r.Items[0]==id);
                    double fit=rank<0?0:14-3*rank+12*Math.Sqrt(shoes[rank].Pick);
                    return support+c.Weight+(Fits(id,focus)?45:0)+fit;
                }
                if (Open)
                {
                    // Fate allows only observed first legendary items.
                    return support+route.Score+(route.Row.Count>=Reliable?20:0);
                }
                double score=Score(id,position)+support;
                bool magic=chosen.Group=="AP" || chosen.Group=="功能";
                if (route==null && !c.Target && magic && OneOf(id,3153,3091,6672,3748,3302,3124))
                    score-=32;
                if (magic && c.Related.Contains(1029) && OneOf(id,3115,2510))
                    score+=18;
                if (route!=null)
                {
                    score+=position==0?62:28;
                    if (route.Group==chosen.Group) score+=8;
                    if (route.Row.Count<Reliable) score-=18;
                    score+=Math.Min(12,Math.Log(1+route.Row.Count));
                }
                // A late purchase from the leading build is weaker evidence for
                // this slot than an unused card effect or explicit situational need.
                else if (position==0 && Array.IndexOf(chosen.Row.Items,id)>0) score-=24;
                if (c.Related.Any(i=>!usedCards.Contains(i))) score+=14;
                if (focus!=0 && !bought.Any(i=>Fits(i,focus)) && Fits(id,focus))
                    score+=id==situational?65:18;
                return score;
            }

            private string ShopReason(Candidate c,RouteChoice route)
            {
                int id=c.Id;
                string trait=Trait(id).Split('·').Last();
                if (id==3085) trait="分裂箭";
                if (id==4646) trait="风啸爆发";
                if (id==3089) trait="放大法强";
                if (Open) return cards[Fate]+"首件·"+trait;
                if (focus==3 && Fits(id,focus)) return Purpose(id);
                if (focus!=0 && Fits(id,focus)) return FocusNames[focus]+"·"+trait;
                int card=c.Related.OrderByDescending(i=>!usedCards.Contains(i)).ThenBy(i=>i).FirstOrDefault();
                if (card!=0)
                {
                    if (card==1029 && OnHit(id)) return cards[card]+"·"+(trait=="攻击特效"?"技能附特效":trait);
                    if (card==Fate && Burn(id)) return cards[card]+"·持续伤害";
                    if (card==1092 && Burn(id)) return cards[card]+"·灼烧暴击";
                    return cards[card]+"·"+trait;
                }
                if (Gear.Boots(id)) return chosen.Group+"配鞋·"+(Gear.Tags(id).Split('·')
                    .Skip(1).FirstOrDefault(t=>t!="移动速度") ?? "移速");
                if (route!=null)
                {
                    int prior=route.Row.Items.TakeWhile(i=>i!=id).LastOrDefault();
                    if (prior!=0) return "接"+Gear.Name(prior)+"·"+trait;
                    if (!bought.Any(Big)) return route.Group+"首件·"+trait;
                }
                if (chosen.Row.Items.Contains(id)) return chosen.Group+"核心·"+trait;
                if (chosen.Row.Later.Any(r=>r.Items[0]==id)) return chosen.Group+"补强·"+trait;
                return "单件备选·"+trait;
            }

            private ShopCandidate ShopItem(Candidate c,RouteChoice route)
            {
                Row item=c.Popular;
                return new ShopCandidate { Id=c.Id, Name=Gear.Name(c.Id), Reason=ShopReason(c,route),
                    Count=item==null?0:item.Count, Win=item==null?0:item.Win, Pick=item==null?0:item.Pick };
            }

            private void Append(int id)
            {
                if (order.Count==bought.Count)
                {
                    int n=bought.Count(Big);
                    bool shoes=Gear.Boots(id);
                    var next=NextRoutes();
                    RouteChoice primary;
                    next.TryGetValue(id,out primary);
                    var choices=new List<ShopCandidate> { ShopItem(pool[id],primary) };
                    // Siblings are mutually exclusive decisions. Check each against
                    // the purchased prefix only, never against the other suggestions.
                    var options=pool.Values.Where(c=>c.Id!=id && Gear.Boots(c.Id)==shoes && Free(c.Id))
                        .Select(c=>new { Item=c, Route=next.ContainsKey(c.Id)?next[c.Id]:null })
                        .Where(x=>!Open || x.Route!=null)
                        .OrderByDescending(x=>!Open && n>0 && !Fits(id,focus) && x.Item.Id==situational)
                        .ThenByDescending(x=>ShopScore(x.Item,n,x.Route)).ThenBy(x=>x.Item.Id).Take(2);
                    foreach (var alt in options) choices.Add(ShopItem(alt.Item,alt.Route));
                    result.NextChoices=choices.ToArray();
                }
                order.Add(id);
            }

            private void Assemble()
            {
                Context();
                boot = order.FirstOrDefault(Gear.Boots);
                if (boot==0) boot = ChooseBoot();
                if (Open && order.Count<6) Append(chosen.First);
                foreach (int id in order)
                    if (Get(id)!=null) usedCards.UnionWith(pool[id].Related);
                while (order.Count<6)
                {
                    int n = order.Count(Big);
                    // With Fate, finish a second damage source early when the route has one.
                    bool second = fate && chosen.Row.Items.Skip(1).Any(i=>Area(i)||Burn(i));
                    bool bootsDue = n >= (second && focus==0 ? 2 : 1) || order.Count==5;
                    if (boot!=0 && Free(boot) && bootsDue)
                    {
                        Append(boot);
                        continue;
                    }
                    var best = pool.Values.Where(c=>Big(c.Id) && Free(c.Id))
                        .OrderByDescending(c=>Score(c.Id,n)).ThenBy(c=>c.Id).FirstOrDefault();
                    if (best==null) break;
                    Append(best.Id);
                    usedCards.UnionWith(best.Related);
                }
                boot=order.FirstOrDefault(Gear.Boots);
                if (focus!=0 && order.Count<6 && !order.Any(i=>Fits(i,focus))) Warn("情境装备未能排入。");
                if (focus!=0 && order.Count==6 && !order.Any(i=>Fits(i,focus))) Warn("六格限制，未排入"+FocusNames[focus]+"装备。");
                if (pool.Values.Any(c=>c.Target && !order.Contains(c.Id))) Warn("有升级或任务目标因冲突或格数未排入。");
                if (order.Count<6) Warn("可用资料不足，剩余格子请手动决定。");
            }

            private string Source(int id)
            {
                var c=Get(id);
                if (c==null) return "仅有已购记录";
                if (c.Links.Count>0)
                    return string.Join(" / ",c.Links.OrderByDescending(r=>r.Count).Select(r=>
                        cards[r.Cards[0]]+" × 单件 "+Sample(r)));
                Row row=chosen.Row.Boots.Concat(chosen.Row.Later).FirstOrDefault(r=>r.Items[0]==id);
                if (row!=null) return "参考路线内单件 "+Sample(row);
                if (c.Popular!=null) return "英雄单件 "+Sample(c.Popular);
                if (chosen.Row.Items.Contains(id)) return "参考三件套 "+Sample(chosen.Row);
                return "无英雄单件样本，仅作机制参考";
            }

            private string FirstReason(RouteChoice route)
            {
                int id=route.First;
                string detail=Area(id) ? "范围伤害覆盖更多目标" : Burn(id) ? "持续伤害延长覆盖" :
                    "按英雄有序核心路线选首件";
                return "命运之武器 · "+Trait(id)+"，"+detail+"。首件传说不可出售。";
            }
            private string FirstEvidence(RouteChoice route)
            {
                return "首位于 "+Names(route.Row.Items)+" · 三件套 "+Sample(route.Row);
            }
            private GearStep Describe(int id, bool option=false)
            {
                bool done=bought.Contains(id);
                bool first=Open && chosen.First==id && !option;
                var c=Get(id);
                var step=new GearStep { Id=id, Name=Gear.Name(id), Bought=done, Locked=id==locked,
                    Stage=done ? (id==locked?"命运锁定":"已购") : first?"首件传说":Gear.Boots(id)?"鞋子":
                        option?"备选":id==situational?FocusNames[focus]:chosen.Row.Items.Contains(id)?"核心":"补强",
                    Parts=Parts(id), Evidence=Source(id) };
                var reasons=new List<string>();
                if (id==locked) reasons.Add("命运之武器 · 已购首件传说，不可出售");
                else if (first)
                {
                    reasons.Add(FirstReason(chosen));
                    step.Evidence=FirstEvidence(chosen)+(c.Links.Count>0?" / "+Source(id):"");
                }
                else if (done) reasons.Add("按手动购买顺序保留");
                if (focus!=0 && Fits(id,focus)) reasons.Add(FocusNames[focus]+" · "+Purpose(id));
                if (c!=null) reasons.AddRange(c.Notes);
                if (reasons.Count==0)
                {
                    if (chosen.Row.Items.Contains(id)) reasons.Add("参考"+chosen.Group+"核心顺序");
                    else if (chosen.Row.Boots.Concat(chosen.Row.Later).Any(r=>r.Items[0]==id))
                        reasons.Add("参考该路线的"+(Gear.Boots(id)?"鞋子":"后续装备")+"记录");
                    else reasons.Add("参考英雄装备池");
                    reasons.Add(Trait(id));
                }
                step.Reason=string.Join(" · ",reasons);
                return step;
            }

            private void Alternatives()
            {
                var options = new List<GearStep>();
                if (Open)
                {
                    foreach (var r in firsts.Skip(1).Take(3))
                    {
                        var alt=Describe(r.First,true);
                        alt.Stage="首件候选";
                        alt.Evidence=FirstEvidence(r);
                        alt.Reason=FirstReason(r);
                        options.Add(alt);
                    }
                    if (options.Count==0) Warn("只有一件可用的有序首件，常规备选没有首件依据。");
                }
                // A direct Fate observation describes a single finished item, not when it was bought.
                foreach (var c in pool.Values.Where(c=>c.Links.Any(x=>x.Cards[0]==Fate)))
                {
                    if (order.Contains(c.Id) || options.Any(o=>o.Id==c.Id) ||
                        bought.Any(i=>Incompatible(i,c.Id)) || options.Count>=6) continue;
                    var link=Describe(c.Id,true);
                    link.Stage="单件共现";
                    link.Reason="命运之武器 · 仅有单件搭配记录，无首件顺序证据。";
                    options.Add(link);
                }
                foreach (var step in result.Steps.Where(s=>!s.Bought))
                {
                    if (Open && step.Id==chosen.First)
                    {
                        if (options.Count>0 && options[0].Stage=="首件候选")
                            step.Alternative="首件可换 "+options[0].Name+" · "+Trait(options[0].Id);
                        continue;
                    }
                    if (Get(step.Id)!=null && pool[step.Id].Target) continue;
                    var alt=pool.Values.Where(c=>Allowed(c.Id) && Gear.Boots(c.Id)==Gear.Boots(step.Id) && !order.Contains(c.Id)
                        && !order.Any(i=>i!=step.Id && Incompatible(c.Id,i)) && c.Id!=step.Id)
                        .OrderByDescending(c=>Gear.Boots(c.Id)?(c.Popular==null?0:c.Popular.Count):Score(c.Id,3))
                        .ThenBy(c=>c.Id).FirstOrDefault();
                    if (alt==null) continue;
                    step.Alternative=Gear.Name(alt.Id)+" · "+Trait(alt.Id);
                    if (options.Count>=6 || options.Any(o=>o.Id==alt.Id)) continue;
                    var item=Describe(alt.Id,true);
                    item.Stage=Gear.Boots(alt.Id)?"备选鞋":"常规备选";
                    item.Alternative="替换 "+step.Name;
                    options.Add(item);
                }
                result.Options=options.ToArray();
            }

            internal GearPlan Run()
            {
                if (!invalidPurchases && routes.Count!=0)
                {
                    Collect();
                    RankRoutes();
                }
                if (chosen==null)
                {
                    if (!invalidPurchases) Warn(Open?"缺少可用有序首件，暂不推荐任意传说装备。":"缺少英雄核心路线。");
                    result.Summary=invalidPurchases?"已购记录待核对":"暂无兼容路线";
                    result.Warning=string.Join(" ",warnings);
                    result.Steps=bought.Select(i=>new GearStep { Id=i, Name=Gear.Name(i), Bought=true,
                        Locked=i==locked, Stage="已购", Parts=Parts(i) }).ToArray();
                    return result;
                }
                Assemble();
                result.Steps=order.Select(id=>Describe(id)).ToArray();
                Alternatives();
                result.Summary=chosen.Group+" · "+(fate?(Open?"命运首件":"命运已锁定"):usedCards.Count==0?"常规路线":"已选联动")
                    +(focus==0?"":" · "+FocusNames[focus]);
                result.Evidence="参考三件套 "+Names(chosen.Row.Items)+" · "+Sample(chosen.Row)+"。六格与顺序为推导。";
                var observed=page.Links.Where(r=>cards.ContainsKey(r.Cards[0]) &&
                    (r.Cards[0]==Fate || order.Contains(r.Items[0]))).OrderByDescending(r=>r.Cards[0]==Fate)
                    .ThenByDescending(r=>r.Count).FirstOrDefault();
                if (observed!=null)
                    result.Evidence+=" "+cards[observed.Cards[0]]+" × "+Gear.Name(observed.Items[0])+
                        " · 单件共现 "+Sample(observed)+"（无顺序）";
                var target=order.FirstOrDefault(Big);
                var parts=Gear.Parts(target);
                var start=chosen.Row.Starts.OrderByDescending(x=>x.Items.Any(parts.Contains))
                    .ThenByDescending(x=>x.Count).FirstOrDefault();
                result.Start=start==null?"暂无出门记录":Names(start.Items," + ")+" · 路线 "+Number(start.Count)+" 场";
                result.Boots=boot==0?"未规划鞋子":Gear.Name(boot);
                var next=result.Steps.FirstOrDefault(s=>!s.Bought);
                if (next!=null)
                {
                    result.Next=next.Name;
                    result.Reason=next.Reason;
                    if (!Open && cards.Count>0 && !cards.Values.Any(name=>next.Reason.Contains(name)))
                    {
                        var linked=order.Where(i=>!bought.Contains(i)).Select(Get)
                            .FirstOrDefault(c=>c!=null && c.Related.Count!=0);
                        if (linked!=null)
                            result.Reason+=" · 后续 "+cards[linked.Related.OrderBy(i=>i).First()]+" 配 "+Gear.Name(linked.Id);
                    }
                    result.Alternative=next.Alternative;
                    if (Open && result.Alternative.Length==0)
                    {
                        var normal=result.Options.FirstOrDefault(o=>o.Stage=="常规备选");
                        if (normal!=null) result.Alternative="常规备选 "+normal.Name+"（非首件样本）";
                    }
                }
                else result.Reason=order.Count==6?"六格已购齐，核对已购记录。":"暂无可确认的下一件。";
                if (fate && !page.Links.Any(x=>x.Cards[0]==Fate))
                    Warn("无命运之武器配装样本，按英雄路线推导。");
                if (fate && Open && order.Count>=2 && (Area(order[1]) || Burn(order[1])) &&
                    !order.Take(2).Any(bought.Contains))
                    result.Reason+=" 提前补"+Gear.Name(order[1])+"，争取覆盖阵亡前 3 秒的伤害窗口。";
                if (cards.ContainsKey(1004))
                {
                    usedCards.Add(1004);
                    Warn("回归基本功封印终极技能，已排除新增大招特化装备。");
                }
                var missing=cards.Where(kv=>!usedCards.Contains(kv.Key)).Select(kv=>kv.Value).ToArray();
                if (missing.Length>0) Warn(string.Join("、",missing)+" 缺少可用联动，沿用英雄路线。");
                if (cards.ContainsKey(1029) && !cautions.Contains(1029)) Warn("虚幻武器对每个目标有 1 秒冷却。");
                if (cards.ContainsKey(1092)) Warn("易损影响装备效果及持续伤害，具体触发以局内为准。");
                result.Warning=string.Join(" ",warnings);
                return result;
            }
        }
    }
}
