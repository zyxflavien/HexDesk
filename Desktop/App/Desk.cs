using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    // A wave is one continuous offer, not the estimated game round.
    // Keep a display snapshot separate from the narrower evidence set.
    internal sealed class OfferHistory
    {
        private sealed class Wave
        {
            internal int[] Ids;
            internal bool Trusted;
            internal int Resolved,BeforeCount;
            internal int Catchup;
            internal bool Measured,Corrected;
            internal int Checks;
            internal readonly HashSet<int> SeenFamilies=new HashSet<int>();
            internal readonly HashSet<int> Retired=new HashSet<int>();
            internal HashSet<int> Before;
            internal readonly HashSet<int> Once=new HashSet<int>(),Twice=new HashSet<int>();
        }
        private readonly List<Wave> waves=new List<Wave>();
        private bool open,unclearTail,softEnd,playGap,resumable;
        private int[] pending;
        private long pendingAt;
        private const long RerollGraceMs=5000;
        private readonly HashSet<int> seen=new HashSet<int>(),stable=new HashSet<int>();
        private int lastCount=-1,stableCount;
        private bool measured;
        private int obscured;
        internal bool Recovering => obscured>0;
        private int repeats,quiet;
        private long last;
        // Never set Trusted from a single changed row. The subset is valid
        // only for image voting, never display verification or old-wave recovery.
        private int[] imageOnly=Array.Empty<int>();
        private bool ImageOnly => imageOnly.Length!=0;
        private int firstProof;
        private int blanks;
        private bool emptyShop,positiveSeen;
        private long anchoredAt,confirmedAt;
        private int confirmations;
        private bool interrupted;
        private bool EmptyFirst => waves.Count==1 && measured && lastCount==0 && blanks>=2 &&
            !positiveSeen && stableCount==0 && seen.Count==0 && pending==null &&
            waves[0].BeforeCount==0 && waves[0].Before!=null && waves[0].Before.Count==0 &&
            !waves[0].Corrected && waves[0].Resolved==0 && waves[0].Checks==0 && waves[0].Once.Count==0;
        private void ForgetAnchor()
        {
            anchoredAt=confirmedAt=0;confirmations=0;interrupted=false;
        }
        // Only a freshly corroborated complete row can bridge a short geometry-only gap.
        // Partial reads cannot add support, change the anchor or renew its deadline.
        private bool CanBridge(long now)=>confirmations>0 && EmptyFirst && open &&
            now>confirmedAt && now-anchoredAt<=12000 && now-confirmedAt<=8000;

        // A single changed column may qualify for a stricter first-slot check.
        // This token belongs to this offer, not to any one-element hint array.
        internal long FirstImageUntil(int[] hints,long now)
        {
            if(firstProof==0 || !ImageOnly || waves.Count!=1 || pending!=null || unclearTail ||
                now<last || now-last>30000 || hints==null || hints.Length!=1 || hints[0]!=firstProof ||
                imageOnly.Length!=1 || imageOnly[0]!=firstProof)return 0;
            var row=waves[0];
            if(row.Trusted || row.Corrected || row.Resolved!=0 || !row.Measured ||
               row.BeforeCount!=0 || row.Before==null || row.Before.Count!=0 ||
               !row.Ids.Contains(firstProof) || !imageOnly.Contains(firstProof))return 0;
            return last+30000;
        }
        internal bool RequiresImage(int id)=>ImageOnly &&
            (waves.Last().Ids.Contains(id) || waves.Last().Retired.Contains(id));
        internal int Revision {get; private set;}
        internal int[][] Rows => waves.Select(x=>x.Ids.ToArray()).ToArray();
        internal bool[] Verified => waves.Select(x=>x.Trusted).ToArray();
        internal bool HasTwins(int[] held)=>waves.Any(row=>!row.Ids.Any(held.Contains) &&
            row.Ids.Select(CardFusion.IconFamily).Distinct().Count()!=row.Ids.Length);
        // An unreadable final reroll may have introduced a twin of any old icon.
        // Do not let an older wave win by elimination while this is unresolved.
        internal int[] Offered
        {
            get
            {
                if(pending!=null || unclearTail || waves.Count==0 || !waves.Last().Trusted)return Array.Empty<int>();
                // A weak row can veto its icon family, never nominate an ID.
                var veto=new HashSet<int>(waves.Where(x=>!x.Trusted).SelectMany(x=>x.Ids)
                    .Select(CardFusion.IconFamily));
                var hints=waves.Where(x=>x.Trusted).SelectMany(x=>x.Ids).Distinct()
                    .Where(id=>veto.Count==0 || !veto.Contains(CardFusion.IconFamily(id))).ToArray();
                if(waves.Count<2)return hints;
                // Only remove an older, uniquely attributable alternative when
                // exactly one distinct later ID competes for the same icon.
                var exclude=new HashSet<int>();
                foreach(var family in hints.GroupBy(CardFusion.IconFamily))
                {
                    if(family.Count()!=2)continue;
                    int a=Order(family.First()),b=Order(family.Last());
                    if(a<0 || b<0 || a==b)continue;
                    int index=Math.Min(a,b),old=a<b?family.First():family.Last();
                    int resolved=waves[index].Resolved;
                    var prior=waves[index];
                    if(resolved!=0 && resolved!=old && Order(resolved)==index && !prior.SeenFamilies.Contains(family.Key))
                        exclude.Add(old);
                    // A previous offer is not an owned icon. A different
                    // single observed candidate plus repeated slot counts
                    // may open a comparison for one *new* slot, never a grant.
                    else if(Math.Max(a,b)==waves.Count-1 && !prior.Corrected &&
                        prior.Checks>=3 && prior.Once.Count==1 && !prior.Once.Contains(old) &&
                        !prior.SeenFamilies.Contains(family.Key) && prior.Catchup==0 &&
                        waves.Last().Measured && waves.Last().BeforeCount>prior.BeforeCount)
                        exclude.Add(old);
                }
                return hints.Where(id=>!exclude.Contains(id)).ToArray();
            }
        }
        // Optional stricter matching can only narrow the current trusted batch.
        internal int[] RecentHud(int[] held,Func<int,bool> ignored,long now)
        {
            if(held.Length==0 || held.Length>=Book.MaxOwned || waves.Count==0 || now<last ||
                now-last>30000 || pending!=null || unclearTail || ImageOnly)return Array.Empty<int>();
            var row=waves.Last();
            if(!row.Trusted || row.Corrected || row.Resolved!=0 ||
                row.Ids.Any(x=>held.Contains(x) || ignored(x)))return Array.Empty<int>();
            var blocked=new HashSet<int>(waves.Take(waves.Count-1).SelectMany(w=>w.Ids)
                .Concat(waves.SelectMany(w=>w.Retired)).Select(CardFusion.IconFamily));
            return ScopeAt(held,ignored,now).Where(id=>Order(id)==waves.Count-1 &&
                !blocked.Contains(CardFusion.IconFamily(id))).ToArray();
        }
        // The entire history is a conflict check only. Build a disjoint set
        // per still-open wave, then share a single pixel pass across the sets.
        internal int[] Scope(int[] held,Func<int,bool> ignored)=>ScopeAt(held,ignored,-1);
        internal int[] ScopeAt(int[] held,Func<int,bool> ignored,long now)
        {
            var occupied=new HashSet<int>(held.Select(CardFusion.IconFamily));
            if(ImageOnly)
            {
                var row=waves.Last();
                if(now>=0 && (now<last || now-last>30000) || unclearTail || pending!=null ||
                    row.Corrected || row.Resolved!=0 || row.Trusted ||
                    row.Ids.Concat(row.Retired).Any(id=>held.Contains(id) || ignored(id)))return Array.Empty<int>();
                // Every column vetoes a rival even when it cannot nominate
                // one. Include retired IDs and all prior offers, trusted or not.
                var blocked=new HashSet<int>(waves.Take(waves.Count-1).SelectMany(w=>w.Ids)
                    .Concat(waves.SelectMany(w=>w.Retired)).Select(CardFusion.IconFamily));
                blocked.UnionWith(occupied);blocked.UnionWith(row.Before);
                return imageOnly.Where(id=>{
                    int family=CardFusion.IconFamily(id);
                    return !blocked.Contains(family) && row.Ids.Count(c=>CardFusion.IconFamily(c)==family)==1;
                }).ToArray();
            }
            var hints=new List<int>();
            foreach(var group in Offered.GroupBy(CardFusion.IconFamily))
            {
                if(occupied.Contains(group.Key) || group.Count()!=1)continue;
                int id=group.First(),index=Order(id);
                if(index<0)continue;
                Wave row=waves[index];
                if(row.Ids.Any(x=>held.Contains(x) || ignored(x)) ||
                    (row.Before!=null && row.Before.Contains(group.Key)))continue;
                // Old offers cannot claim newly seen icons. A previous wave
                // needs its own two earlier matches or a consecutive fast deal.
                if(index!=waves.Count-1 && row.Catchup==0 && !row.Twice.Contains(id))continue;
                hints.Add(id);
            }
            // Compare the current wave first, with older candidates eligible
            // only after the independent vote checks above. Conflicts are vetoed
            // across the entire history before this ordering is applied.
            return hints.OrderByDescending(Order).ToArray();
        }
        // A geometry-only frame is neither positive evidence nor a reroll.
        // Do not lose a verified row across the fade into combat or shop.
        internal void LayoutOnly(int columns,long now,ScanFrame frame=null,bool first=false)
        {
            if(waves.Count!=0 && (open || softEnd) && pending==null && !unclearTail &&
                now>=last && (now-last<=30000 || waves.Last().Once.Count>0 && now-last<=90000))
            {
                var row=waves.Last();
                if(row.Trusted && columns==row.Ids.Length &&
                    (frame==null || !CardFusion.ContradictsRow(frame,row.Ids)))
                {
                    obscured=Math.Min(8,obscured+1);
                    playGap=false;
                    return;
                }
            }
            resumable=false;
            interrupted=first && CanBridge(now) && frame!=null && columns==waves[0].Ids.Length &&
                VisionService.SafeRefresh(frame) && !CardFusion.ContradictsRow(frame,waves[0].Ids);
            Unclear(true,interrupted);
        }

        private HudFilter Explain(int id,int[] held,Func<int,bool> ignored,HashSet<int> permitted)
        {
            if(ignored(id))return HudFilter.Undone;
            if(held.Contains(id))return HudFilter.Held;
            if(waves.Count==0 && !unclearTail)return HudFilter.NoHistory;
            if(unclearTail || pending!=null || !waves.Last().Trusted && !ImageOnly)return HudFilter.Unverified;
            int index=Order(id);
            if(index<0)return waves.Any(w=>w.Ids.Contains(id))?HudFilter.Repeated:HudFilter.Outside;
            var row=waves[index];
            if(!row.Trusted && !(ImageOnly && index==waves.Count-1 && imageOnly.Contains(id)))return HudFilter.Unverified;
            if(row.Ids.Any(x=>held.Contains(x) || ignored(x)))return HudFilter.Closed;
            int family=CardFusion.IconFamily(id);
            if(held.Any(x=>CardFusion.IconFamily(x)==family) || row.Before.Contains(family))
                return HudFilter.Previous;
            if(index!=waves.Count-1 && row.Catchup==0 && !row.Twice.Contains(id))
                return HudFilter.OldBatch;
            return permitted.Contains(id)?HudFilter.Vote:HudFilter.Shared;
        }
        internal int FilterImages(ScanFrame f,int[] held,Func<int,bool> ignored,long now=0)
        {
            int[] raw=f.HeldAugments;
            int count=f.HudRaw;
            if(count!=0 || raw.Length!=0){positiveSeen=true;emptyShop=false;}
            if(firstProof>0 && (count>1 || raw.Any(id=>id!=firstProof)))
            {
                firstProof=0;
                imageOnly=Array.Empty<int>();
            }
            blanks=count==0 && raw.Length==0 && f.HudChecked && f.HudScanned ? Math.Min(2,blanks+1) : 0;
            if(count>=0 && count<=Book.MaxOwned && lastCount==count)
            {
                stableCount=Math.Max(stableCount,count);
                measured=true;
            }
            lastCount=count;
            foreach(int family in raw.Select(CardFusion.IconFamily).Distinct())
                if(!seen.Add(family))stable.Add(family);
            f.HudBeforeFilter=raw.ToArray();
            if(Recovering && (now<last || now-last>90000))Unclear(true);
            if(ImageOnly && (now<last || now-last>30000))imageOnly=Array.Empty<int>();
            var permitted=new HashSet<int>(ScopeAt(held,ignored,now));
            f.HudFilters=raw.Select(id=>Explain(id,held,ignored,permitted)).ToArray();
            if(waves.Count==0 && !unclearTail)return 0;
            var current=waves.LastOrDefault();
            if(current!=null && current.Trusted && pending==null && !unclearTail)
            {
                foreach(int key in raw)current.SeenFamilies.Add(CardFusion.IconFamily(key));
                if(count==current.BeforeCount+1)current.Checks=Math.Min(3,current.Checks+1);
            }
            var accepted=new HashSet<int>(raw.Where(x=>held.Contains(x) || ignored(x)));
            foreach(var batch in raw.Where(permitted.Contains).GroupBy(Order))
            {
                if(batch.Key<0 || batch.Count()!=1 || ImageOnly && raw.Count(waves.Last().Ids.Contains)!=1)
                {
                    foreach(int key in batch)f.HudFilters[Array.IndexOf(raw,key)]=HudFilter.Competing;
                    continue;
                }
                var row=waves[batch.Key];
                int id=batch.First();
                if(count<=row.BeforeCount || count>Book.MaxOwned || ImageOnly &&
                    (!f.HudScanned || !f.HudChecked || count!=row.BeforeCount+1 || count<=held.Length))
                {
                    f.HudFilters[Array.IndexOf(raw,id)]=HudFilter.Count;
                    continue;
                }
                accepted.Add(id);
            }
            // The same physical icon must not fill two fast deals. Refuse
            // an over-subscribed delta instead of picking an arbitrary order.
            var fresh=accepted.Where(permitted.Contains).ToArray();
            if(fresh.Length>0 && fresh.Length>count-fresh.Min(id=>waves[Order(id)].BeforeCount))
                foreach(int id in fresh)
                {
                    accepted.Remove(id);
                    f.HudFilters[Array.IndexOf(raw,id)]=HudFilter.Count;
                }
            foreach(int id in fresh.Where(id=>!ImageOnly && accepted.Contains(id)))
            {
                var row=waves[Order(id)];
                if(!row.Once.Add(id))row.Twice.Add(id);
            }
            foreach(var row in waves)if(row.Catchup>0)row.Catchup--;
            f.HeldAugments=raw.Where(accepted.Contains).ToArray();
            return raw.Length-f.HeldAugments.Length;
        }

        // Called only on the same scan that added a new, non-assisted HUD
        // identity after three clean images. Never infer a pick from a deal.
        internal void ResolveImage(int id,int[] held,Func<int,bool> ignored=null)
        {
            if(pending!=null || unclearTail || waves.Count==0 || held.Length!=waves.Count ||
                !held.Contains(id) || Order(id)!=waves.Count-1)return;
            var row=waves.Last();
            if(!row.Trusted || row.Ids.Count(held.Contains)!=1 || ignored!=null && row.Ids.Any(ignored))return;
            foreach(int card in held)
            {
                int i=Order(card);
                if(i<0 || !waves[i].Trusted || waves[i].Ids.Count(held.Contains)!=1)return;
            }
            row.Resolved=id;
        }
        internal void Revoke(int id,bool correction=true)
        {
            ForgetAnchor();emptyShop=false;
            if(correction)positiveSeen=true;
            if(ImageOnly && (correction || waves.Last().Ids.Contains(id)))imageOnly=Array.Empty<int>();
            foreach(var row in waves)if(row.Ids.Contains(id))
            {
                row.Resolved=0;
                if(correction)row.Corrected=true;
            }
        }
        internal int Order(int id)
        {
            int rank=-1;
            for(int i=0;i<waves.Count;i++)
                if(waves[i].Ids.Contains(id))
                {
                    if(rank>=0)return -1;
                    rank=i;
                }
            return rank;
        }
        internal bool Contains(int group,int id) => group>=0 && group<waves.Count && waves[group].Ids.Contains(id);
        internal void Reset()
        {
            firstProof=0;imageOnly=Array.Empty<int>();
            ForgetAnchor();emptyShop=positiveSeen=false;blanks=0;
            waves.Clear();seen.Clear();stable.Clear();lastCount=-1;stableCount=obscured=0;measured=false;
            pending=null;resumable=playGap=softEnd=open=unclearTail=false;repeats=quiet=0;last=0;Revision++;
        }
        internal void Unbind()
        {
            ForgetAnchor();emptyShop=false;blanks=0;positiveSeen=waves.Count>0;
            firstProof=0;imageOnly=Array.Empty<int>();
            foreach(var row in waves){row.Trusted=false;row.Resolved=0;row.Catchup=0;row.Once.Clear();row.Twice.Clear();}
            seen.Clear();stable.Clear();lastCount=-1;stableCount=obscured=0;measured=false;
            pending=null;resumable=playGap=softEnd=open=unclearTail=false;repeats=quiet=0;last=0;Revision++;
        }
        internal Action Save()
        {
            var former=Rows;
            return ()=>{
                // Prior process evidence cannot disambiguate a live icon.
                waves.InsertRange(0,former.Select(ids=>new Wave{Ids=ids}));
                if(waves.Count>32)waves.RemoveRange(0,waves.Count-32);
                Revision++;
            };
        }
        internal void Unclear(bool possibleDeal=false,bool keepAnchor=false)
        {
            if(!keepAnchor)ForgetAnchor();
            emptyShop=false;
            firstProof=0;imageOnly=Array.Empty<int>();
            if(!possibleDeal)resumable=false;
            if(Recovering)possibleDeal=true;
            obscured=0;pending=null;playGap=false;
            if(possibleDeal)unclearTail=true;
            if(!open)return;
            quiet=repeats=0;
            if(waves.Last().Trusted){waves.Last().Trusted=false;waves.Last().Resolved=0;Revision++;}
        }
        internal void Battle(bool shop,bool combat=true)
        {
            ForgetAnchor();
            if(shop && (open || softEnd))emptyShop=EmptyFirst && !unclearTail;
            if(pending!=null)Unclear(true);
            if(shop)playGap=false;
            else if(combat && (open || softEnd))playGap=true;
            // Two combat-like frames can fit inside a single reroll animation.
            // A shop is a hard boundary even after a short gap.
            if(shop){resumable=open=softEnd=false;repeats=quiet=0;return;}
            if(open && ++quiet>=2)
            {
                resumable=repeats>=2 && !unclearTail;
                open=false;softEnd=true;repeats=quiet=0;
            }
        }
        // A single replacement must follow consecutive verified full reads.
        // No recovery across combat, a weak tail, a soft end or a correction.
        private int Replacement(int[] ids,long now)
        {
            if(!open || repeats<2 || quiet!=0 || pending!=null || playGap || softEnd ||
                unclearTail || Recovering || now<=last || now-last>4500)return -1;
            var row=waves.Last();
            if(!row.Trusted || row.Corrected || row.Resolved!=0 || row.Checks!=0 ||
                row.Once.Count!=0 || row.Catchup!=0 || stableCount>row.BeforeCount ||
                row.BeforeCount<waves.Count-1 ||
                row.Ids.Length!=ids.Length || ids.Any(row.Retired.Contains))return -1;
            int change=-1;
            for(int i=0;i<ids.Length;i++)
                if(ids[i]!=row.Ids[i]){if(change!=-1)return -1;change=i;}
            return change;
        }

        // Called only for a complete but row-level approximate scene. The
        // evidence is recomputed from this frame, never diagnostic scores.
        internal bool Corroborated(ScanFrame f,Scene scene,long now,bool first=false)
        {
            if(f==null || scene==null || scene.Partial!=null || scene.Shop || scene.PracticeSurface ||
                scene.Owned.Count!=0 || scene.Heroes.Count!=0 || scene.DraftContext ||
                scene.PresentationOnly || !(scene.Status??"").Contains("近似") ||
                scene.Status.Contains("冲突") || scene.Status.Contains("演示") || scene.Status.Contains("未确认") ||
                f.CardLayout!=scene.Cards.Count || (f.CardLayout!=3 && f.CardLayout!=4) ||
                !VisionService.SafeRefresh(f))return false;
            var ids=scene.Cards.Select(c=>c.Id).ToArray();
            int change=Replacement(ids,now);
            bool bridge=first && CanBridge(now) && ids.Length==waves[0].Ids.Length;
            if((change<0 && !bridge) || ids.Distinct().Count()!=ids.Length || ids.Any(id=>id<=0) ||
                scene.Cards.Where((c,i)=>!(Math.Abs(c.X*f.Width-f.Width*.5-
                    (i-(ids.Length-1)*.5)*.34*f.Height)<=.035*f.Height)).Any())return false;
            CardFusion.Column[] columns;
            try { columns=CardFusion.Columns(f); }
            catch(ArgumentException) { return false; }
            if(columns==null || !ids.SequenceEqual(columns.Select(c=>c.HudAnchor)) ||
                CardFusion.ContradictsRow(f,ids))return false;
            if(change<0)
            {
                var old=waves[0];
                if(old.Ids.SequenceEqual(ids))
                {
                    if(now-confirmedAt<250)return false;
                    confirmations++;confirmedAt=now;interrupted=false;
                    Unclear(true,true);
                    return true;
                }
                // Independent anchors in every physical column must repeat. Only
                // the one new, independently exact column can nominate an icon.
                if(interrupted || confirmations<2 || now-confirmedAt>3000 || now-confirmedAt<250 ||
                    ids.Any(old.Retired.Contains))return false;
                for(int i=0;i<ids.Length;i++)
                    if(ids[i]!=old.Ids[i]){if(change!=-1)return false;change=i;}
            }
            if(change<0 || columns[change].HudProof!=ids[change])return false;
            Full(ids,now,false);
            imageOnly=bridge?new[]{ids[change]}:ids.Where((id,i)=>columns[i].HudProof==id).ToArray();
            if(first && EmptyFirst)firstProof=ids[change];
            return true;
        }

        // The normal exact-row path still uses ReliableDeal. Apply additional
        // freshness and contradiction vetoes only when using the new shortcut.
        internal void ObserveFull(int[] ids,long now,bool trusted,ScanFrame frame,bool fresh,bool first=false)
        {
            bool aligned=first && trusted && fresh && EmptyFirst && frame.CardLayout==ids.Length &&
                VisionService.SafeRefresh(frame) && frame.IconScores!=null && !CardFusion.ContradictsRow(frame,ids);
            // The very first offer may be visible before the first two empty
            // inventory scans. Only resume a still-empty, aligned opening deal.
            if(aligned && emptyShop && !open && !softEnd && now>last && now-last<=90000 &&
                waves[0].Ids.Length==ids.Length && ids.Where((id,i)=>waves[0].Ids[i]==id).Count()>=2 &&
                !ids.Any(waves[0].Retired.Contains))
            {
                open=true;last=now;waves[0].Measured=true;
            }
            Full(ids,now,trusted);
            if(aligned && EmptyFirst && waves[0].Measured && waves[0].Ids.SequenceEqual(ids) &&
                !ids.Any(waves[0].Retired.Contains))
            {
                anchoredAt=confirmedAt=now;confirmations=1;
            }
            if(!ImageOnly)return;
            if(!fresh || !VisionService.SafeRefresh(frame) || frame.IconScores==null ||
                frame.CardLayout!=0 && frame.CardLayout!=ids.Length || CardFusion.ContradictsRow(frame,ids))
                imageOnly=Array.Empty<int>();
        }

        internal void Full(int[] ids,long now,bool trusted)
        {
            if(ids==null || ids.Length<3 || ids.Length>4 || ids.Any(id=>id<=0) ||
                ids.Distinct().Count()!=ids.Length){Unclear();return;}
            firstProof=0;imageOnly=Array.Empty<int>();
            emptyShop=false;ForgetAnchor();
            int change=trusted?Replacement(ids,now):-1;
            obscured=0;
            bool resume=false;
            if(softEnd)
            {
                var prior=waves.Last();
                bool aligned=prior.Ids.Length==ids.Length &&
                    ids.Where((id,i)=>prior.Ids[i]==id).Count()>=2;
                if(now-last<=RerollGraceMs || now-last<=12000 && aligned && prior.Resolved==0 &&
                    (prior.Ids.SequenceEqual(ids) || !prior.Once.Any() && stableCount<=prior.BeforeCount))open=true;
                // A late exact read can confirm the same verified offer after
                // a quiet fade. Never carry votes, changes or new slot evidence.
                resume=open && resumable && playGap && trusted && prior.Trusted && now>=last &&
                    prior.Resolved==0 && !prior.Corrected && prior.Ids.SequenceEqual(ids) &&
                    prior.Checks==0 && prior.SeenFamilies.Count==0 &&
                    lastCount==prior.BeforeCount && stableCount<=prior.BeforeCount;
            }
            resumable=softEnd=false;
            if(open && now-last>18000)open=false;
            // Short consecutive deals may share the same round. Require an
            // intervening play frame, two disjoint stable rows and no weak tail.
            // While checking the second row, keep the old one intact but freeze
            // icon hints. One transient full read cannot create another batch.
            bool split=false;
            if(open && trusted && playGap && !unclearTail && waves.Last().Trusted &&
                !waves.Last().Ids.Intersect(ids).Any())
            {
                if(pending==null || now-pendingAt>4500 || !pending.SequenceEqual(ids))
                {
                    pending=ids.ToArray();pendingAt=now;return;
                }
                split=true;
            }
            pending=null;playGap=false;
            if(!open || split)
            {
                if(waves.Count==32)waves.RemoveAt(0);
                if(waves.Count!=0)
                {
                    var previous=waves.Last();
                    if(split && now-last<=RerollGraceMs+4500)previous.Catchup=4;
                    else foreach(var row in waves)row.Catchup=0;
                }
                waves.Add(new Wave{Ids=ids.ToArray(),Before=new HashSet<int>(stable),
                    BeforeCount=stableCount,Measured=measured});
                open=true;repeats=split?1:0;Revision++;
                if(split){last=pendingAt;quiet=0;}
            }
            unclearTail=false;
            Wave current=waves.Last();
            if(!current.Ids.SequenceEqual(ids))
            {
                if(change>=0)imageOnly=ids.Where((id,i)=>i!=change).ToArray();
                current.Retired.UnionWith(current.Ids.Except(ids));
                current.Corrected=false;current.Checks=0;current.SeenFamilies.Clear();
                current.Ids=ids.ToArray();current.Resolved=0;current.Once.Clear();current.Twice.Clear();
                repeats=0;Revision++;
            }
            if(now-last>4500 || quiet>0 || !trusted)repeats=0;
            if(trusted)repeats=Math.Min(5,repeats+1);
            last=now;quiet=0;
            // Keep repeats at one on resume. Isolated reads cannot chain.
            bool verified=resume || repeats>=2;
            if(current.Trusted!=verified)
            {
                current.Trusted=verified;if(!current.Trusted)current.Resolved=0;Revision++;
            }
        }
    }

    internal sealed partial class Desk : Form
    {
        private readonly QueryPane query=new QueryPane();
        private readonly ReviewPanel review=new ReviewPanel();
        private readonly ArsenalPanel arsenal=new ArsenalPanel();
        private readonly ToolsPanel tools=new ToolsPanel();
        private readonly Control[] pages;
        private readonly Button[] nav=new Button[4];
        private readonly Button[] zoom=new Button[3];
        private int zoomChoice=1;
        private readonly ArsenalData planData;
        private readonly GearPanel equipment;
        private readonly List<int> bought=new List<int>();
        private int focus;
        private GearPlan plan,presentedPlan;
        private ComboRow[] combos=new ComboRow[0];
        private string planKey="";
        private bool presenting;
        private readonly Button recall,state;
        private readonly RoundLedger ledger;
        private readonly OfferHistory offers=new OfferHistory();
        private IntPtr matchWindow;
        private bool matchEnded;
        private readonly Label status,brand;
        private readonly ShellButton snapshot;
        private int page=-1;
        private int[] visibleHeroes=new int[0];
        private string benchNote="";

        // Build once in design pixels, before any child field initializer runs.
        private static float BeginDesign()
        {
            float scale=Ink.Scale;
            Ink.Scale=1;
            return scale;
        }
        internal Desk():this(BeginDesign()) {}
        private Desk(float initialScale)
        {
            AutoScaleMode=AutoScaleMode.None;
            Font=Face();
            Text="海斗助手  2.1.13";
            ShowIcon=false;
            BackColor=Night;
            ForeColor=Ink.Text;
            DoubleBuffered=true;
            StartPosition=FormStartPosition.CenterScreen;
            var area=Screen.PrimaryScreen.WorkingArea;
            SuspendLayout();
            brand=Caption(this,"海斗助手",Ink.Text,20,true);
            planData=new ArsenalData(RankData.Source);
            equipment=new GearPanel(planData);
            home=new LiveHome(planData);
            equipment.ToggleBought+=ToggleItem;
            equipment.ResetBought+=()=>{ if (!presenting) { mutedGear.UnionWith(bought);bought.Clear();EditableArchive?.ClearItems();PlanChanged("已撤销全部已购记录。"); } };
            equipment.FocusChanged+=value=>{
                if (!presenting && value>=0 && value<=4 && focus!=value) {focus=value;PlanChanged("已更新出装情境。");}
            };
            libraryData=new ArsenalData(RankData.Source);
            libraryGear=new GearPanel(libraryData);
            ledger=new RoundLedger(query,()=>SwitchPage(1),()=>SwitchPage(0));
            pages=new Control[]{query,equipment,review,tools,basic,arsenal,ledger,home,explorer,timeline,library,libraryGear,settings,archivePage};
            foreach(var panel in pages)Add(this,panel).Visible=false;
            SetUpShell();
            recall=Btn(this,"按轮补记",()=>SwitchPage(6));
            recall.AccessibleName="按轮补记与随机模式额外卡";
            state=Btn(this,"离线模式",()=>SwitchPage(4));
            status=Caption(this,"",Soft,13);
            snapshot=Add(this,new ShellButton("",ToggleData){AccessibleName="数据版本与更新",Active=true});
            string[] modes={"90%","自动","110%"};
            for(int i=0;i<zoom.Length;i++)
            {
                int mode=i;
                zoom[i]=Btn(this,modes[i],()=>{zoomChoice=mode;RefreshMonitor(true);});
                zoom[i].AccessibleName="界面缩放 "+modes[i];
            }
            archivePage.OutcomeEdited+=OnOutcomeEdited;
            query.Notice+=Say;
            query.RoundChosen+=ChooseRound;
            query.OpenPlan+=()=>SwitchPage(1);
            query.PickNoted+=ledger.Note;
            query.PickNoted+=(id,r)=>{
                ResetClick();
                EditableArchive?.Pick(id,r>=0 && processingFrame && !updatingFromScan?-1:r,query.Owned);
                offers.Revoke(id,!updatingFromScan || r==-2);
                if(!updatingFromScan)BreakHud();
            };
            query.WaveOf=offers.Order;
            query.MatchReset+=()=>{
                ResetArchive();
                ForgetSkin();Note(LogEvent.Reset);
                bought.Clear();mutedGear.Clear();firstUnknown=false;offers.Reset();BreakHud();hudNote=hudDetails="";restoreGrace=0;
                focus=0;planKey="";ledger.Reset();previousMatch=null;previousHero=0;
                ClearPortraitIssue();portraitScans=0;portraitNote="";
                matchWindow=target!=null && target.MatchClient?target.Handle:IntPtr.Zero;matchEnded=false;
                ResetRounds();
            };
            query.Changed+=()=> {
                if(query.Confirmed && (archiveFrame || processingFrame && updatingFromScan || query.Origin==HeroOrigin.Manual && !updatingFromScan))
                    EditableArchive?.Identify(query.Hero.Id);
                if (!updatingFromScan) { if(query.Confirmed)ForgetSkin();CancelScan();Note(LogEvent.Context,LogReason.Manual); }
                UpdateContext();
                if (page>=0) { RefreshPlan(); SyncPanels(); }
                if(section!=1)Say(ShortContext());
            };


            discoveryButton=new ShellButton("全自动 · 关",ToggleDiscovery){Toggle=()=>discoveryEnabled,AccessibleName="全自动"};
            logSwitch=new ShellButton("实时日志 · 关",ToggleLog){Toggle=()=>log!=null && log.State==LogState.On,AccessibleName="实时日志"};
            settings.BackColor=Night;
            var box=Add(settings,new Canvas {BackColor=Night});
            Put(Caption(box,"识别与排障",Ink.Text,24,true),2,0,180,44);
            contextLabel=Caption(box,"",Soft,14);
            Put(contextLabel,190,3,420,39);
            Put(Btn(box,"‹   返回设置",()=>SwitchPage(4)),611,3,149,39);
            var options=Add(box,new Canvas());
            Put(options,0,58,760,248);
            options.Paint+=(s,e)=>{
                for(int i=1;i<4;i++)Fill(e.Graphics,Stroke,new Rectangle(D(24),D(62*i),options.Width-D(48),Math.Max(1,D(1))));
            };
            ShellButton Choice(int row,string title,Action click,Func<bool> enabled)
            {
                Put(Caption(options,title,Ink.Text,16,true),24,row*62+3,400,29);
                var b=Add(options,new ShellButton(title+" · "+(enabled()?"开":"关"),click){Toggle=enabled,AccessibleName=title});
                Put(b,618,row*62+9,121,44);
                return b;
            }
            showOverlay=Choice(0,"游戏浮窗",ToggleOverlay,()=>show);
            Put(Caption(options,"在选人、选卡和商店显示建议。关掉后仍会识别。",Soft,13),24,30,550,28);
            selfSwitch=Choice(1,"自动认英雄",ToggleSelf,()=>autoSelf);
            selfHint=Caption(options,"",Soft,13);
            Put(selfHint,24,92,370,28);
            Put(Btn(options,"手选或纠正",CorrectSelf),483,74,114,38);
            Put(retrySelf=Btn(options,"重认",RetrySelf),399,74,74,38);
            hudSwitch=Choice(2,"识别已选和装备",ToggleHud,()=>hudEnabled);
            Put(hudHint=Caption(options,"",Soft,13),24,154,573,28);
            pickSwitch=Choice(3,"快捷记卡",TogglePickKeys,()=>pickEnabled);
            Put(Caption(options,"按 Ctrl + Shift + 1–4 记下对应位置的卡，助手会再次核对。",Soft,13),24,216,573,28);
            var recovery=Add(box,new Canvas());
            Put(recovery,0,319,760,126);
            Put(Caption(recovery,"游戏连接",Ink.Text,16,true),24,8,207,31);
            targetLabel=Caption(recovery,"",Soft,13);
            Put(targetLabel,24,39,491,26);
            manualButton=Btn(recovery,"手动连接   ⌄",ToggleConnection);
            Put(manualButton,579,16,156,39);
            manualRow=Add(recovery,new Canvas{Visible=false});
            Put(manualRow,19,70,723,48);
            Put(Btn(manualRow,"刷新列表",Pick),5,4,90,37);
            Add(manualRow,sources);
            sources.DropDownStyle=ComboBoxStyle.DropDownList;
            sources.AccessibleName="选择游戏窗口";
            sources.Font=Face(15); sources.BackColor=Stroke; sources.ForeColor=Ink.Text; sources.FlatStyle=FlatStyle.Flat;
            sources.DrawMode=DrawMode.OwnerDrawFixed;
            sources.ItemHeight=D(26);
            sources.DrawItem+=(s,e)=> {
                DrawTarget(e.Graphics,e.Bounds,e.Index,(e.State & DrawItemState.Selected)!=0);
                e.DrawFocusRectangle();
            };
            Put(sources,105,6,301,32);
            sources.DropDownWidth=D(530);
            Put(connect=Add(manualRow,new ShellButton("连接并识别",()=>BindSelected(true)){Active=true}),417,4,112,37);
            connect.ForeColor=Mint;connect.Enabled=false;
            sources.SelectedIndexChanged+=(s,e)=>connect.Enabled=sources.SelectedIndex>=0;
            nextGame=Add(manualRow,new ShellButton("连续对局 · 开",ToggleNextGame){Toggle=()=>continuous,AccessibleName="连续对局"});
            Put(Caption(manualRow,"连续对局",Soft,13),552,4,65,37);
            Put(nextGame,619,2,97,42);
            logOpen=Btn(box,"打开日志目录",OpenLogDirectory);
            Put(logOpen,0,461,140,40);
            Put(logStatus=Caption(box,"",Soft,13),152,461,215,40);
            Put(restore=Add(box,new ShellButton("重连恢复上局",RestorePrevious){Active=true}),438,461,150,40);
            Put(stopLink=Add(box,new ShellButton("停止并解绑",()=>Stop("已停止，已释放快捷键。"))),600,461,160,40);
            keyLabel=Caption(recovery,"",Soft,13);
            Put(keyLabel,24,75,712,39);
            RefreshPlan();
            SetUpPreferences();
            SetUpData();
            SwitchPage(7);
            Stop("切回英雄联盟即可查看本局。");
            foreach(Control child in Controls) Remember(child,child==review || child==tools,false);
            preferredScale=initialScale;
            Ink.Scale=initialScale;
            MinimumSize=SizeFromClientSize(new Size(D(948),D(668)));
            ClientSize=new Size(Math.Min(area.Width-34,D(1260)),Math.Min(area.Height-68,D(820)));
            Resize+=(s,e)=>Arrange();
            Arrange(true);
            ResumeLayout(true);
        }

        private void DrawTarget(Graphics g,Rectangle bounds,int index,bool selected)
        {
            bool valid=index>=0 && index<sources.Items.Count;
            string name=valid?sources.Items[index].ToString():"请选择目标窗口";
            Fill(g,selected?Selected:Stroke,bounds);
            bounds.Inflate(-D(6),0);
            Write(g,name,bounds,!valid?Soft:selected?Mint:Ink.Text,14);
        }
        private void ToggleOverlay()
        {
            show=!show;
            if (!show) HideOverlay(LogReason.Hidden);
            else Note(LogEvent.Overlay,LogReason.Manual);
            showOverlay.Text="游戏浮窗  ·  "+(show?"开":"关");
            State(show?"浮窗已开启，下一次可靠识别后显示。":"浮窗已关闭，监测模式保持不变。");
        }
        // Keep these exception sets in sync with GearPlanner.Incompatible.
        private static bool Incompatible(int a,int b,int[] held)
        {
            if (a==b || GearCatalog.Boots(a) && GearCatalog.Boots(b)) return true;
            if (held.Contains(1361) && (a==3068 || a==6664) && (b==3068 || b==6664)) return false;
            if (held.Contains(2141) && Hydra(a) && Hydra(b)) return false;
            return GearCatalog.Conflict(a,b) || GearCatalog.Conflict(b,a);
        }
        private static bool Hydra(int id) { return id==3748 || id==3074 || id==6698; }
        private void ToggleItem(int id)
        {
            if (presenting || id<=0 || string.IsNullOrEmpty(GearCatalog.Name(id))) return;
            if (bought.Remove(id)) { mutedGear.Add(id);EditableArchive?.Item(id,false);PlanChanged("已撤销记录  "+GearCatalog.Name(id)+"    ·    不会操作游戏装备"); return; }
            if (bought.Count>=6) { Say("已购达到六件。先撤销误记，再添加新装备。");return; }
            int[] held=query.Owned;
            int conflict=bought.FirstOrDefault(x=>Incompatible(x,id,held));
            if (conflict>0) { Say("与已记的「"+GearCatalog.Name(conflict)+"」互斥，请先核对已购。");return; }
            mutedGear.Remove(id);bought.Add(id);EditableArchive?.Item(id,true);
            if(GearCatalog.Legendary(id) && !GearCatalog.Boots(id)) firstUnknown=false;
            PlanChanged("已记录第 "+bought.Count+" 件  "+GearCatalog.Name(id)+"    ·    仅作本局规划");
        }
        private void PlanChanged(string text)
        {
            CancelScan();
            FollowStatus();
            RefreshPlan();
            SyncPanels();
            Say(text);
        }
        private void RefreshPlan()
        {
            int hero=query.Hero.Id;
            int[] held=query.Owned;
            string key=RankData.Tier+"|"+hero+"|"+string.Join(",",held)+"|"+string.Join(",",bought)+"|"+focus;
            if (key==planKey) return;
            var fresh=GearPlanner.Build(planData,hero,held,bought.ToArray(),focus);
            // Removing a quest may invalidate earlier purchases. Never silently lose
            // a ledger entry or suggest a free slot that is actually occupied.
            if (!fresh.Steps.Where(s=>s.Bought).Select(s=>s.Id).SequenceEqual(bought))
            {
                int first=held.Contains(3081)?bought.FirstOrDefault(id=>GearCatalog.Legendary(id) && !GearCatalog.Boots(id)):0;
                const string reason="已购装备存在冲突。请核对任务卡，或点装备撤销误记。";
                fresh=new GearPlan { Cards=fresh.Cards, Summary="已购记录待核对", Next="请核对已购",
                    Reason=reason, Warning="已购记录保留，暂停推荐。请核对后撤销误记。",
                    Steps=bought.Select(id=>new GearStep { Id=id, Name=GearCatalog.Name(id), Bought=true,
                        Locked=id==first, Stage="已购", Reason=reason }).ToArray() };
            }
            var pairs=ComboGuide.Build(hero,held);
            // The compact overlay cannot always fit cross-hero attribution.
            plan=fresh;combos=pairs.Where(c=>!c.Detail.Contains("其他英雄参考")).ToArray();
            query.ShowLinks(pairs,fresh);
            // After a manual edit, request a fresh foreground shop frame. Do
            // not repaint from old scene evidence while the user is in the app.
            if (automatic && liveStage=="商店" && !updatingFromScan) next=0;
            planKey=key;
        }
        private void RecordOffer(Scene scene)
        {
            bool verifying=Tracking && deferRound;
            int round=verifying?0:query.Round;
            int[] ids=scene.Cards.Select(c=>c.Id).ToArray();
            long now=clock.ElapsedMilliseconds;
            if(ledger.Record(round,ids,verifying,now)) SyncLedger();
            if(processingFrame && !scene.PresentationOnly)
                EditableArchive?.Offer(query.Round,ids,verifying,now,false,bonusOffer);
        }
        private void SyncLedger()
        {
            int pending=ledger.Pending;
            recall.Text=pending>0?"按轮补记 "+pending+"轮":"按轮补记";
            recall.AccessibleDescription=pending+" 轮待补记，点实际获得的卡名确认。";
            Mark(recall,page==6);
            if(pending>0) {recall.ForeColor=Night;recall.BackColor=Gold;}
            else if(page!=6) recall.ForeColor=Gold;
            if(page==6) ledger.Sync();
        }
        private void SyncPanels()
        {
            SyncLedger();
            if (page==1 && !presenting && plan!=presentedPlan)
            {
                presenting=true;
                try { equipment.Present(query.Hero.Id,query.Owned,plan,focus); presentedPlan=plan; }
                finally { presenting=false; }
            }
            if (page==5) arsenal.Sync(library.Hero.Id,library.Owned);
            UpdateLive();
            if (page==2) review.Sync(query.Hero.Id,query.Owned,visibleHeroes);
        }
        private void SwitchPage(int index) { Navigate(index); }
        private void Say(string s) { status.Text=s; }
        private readonly List<Action> metrics=new List<Action>();
        private float preferredScale;
        private bool layingOut;
        private static Padding Scaled(Padding p) => new Padding(D(p.Left),D(p.Top),D(p.Right),D(p.Bottom));

        // Only static design values are retained. The live controls, selection, text,
        // scroll history and capture handles stay in place during a monitor move.
        private void Remember(Control c,bool tablePage,bool fixedBounds)
        {
            if(c==arsenal) return; // owns its fonts
            var f=c.Font;
            int size=(int)Math.Round(f.Unit==GraphicsUnit.Pixel?f.Size:f.SizeInPoints*96/72);
            bool bold=f.Bold;
            var bounds=c.Bounds;
            var padding=c.Padding;
            var margin=c.Margin;
            var min=c.MinimumSize;
            metrics.Add(()=>{
                c.Font=Face(size,bold);
                if(fixedBounds) Put(c,bounds.Left,bounds.Top,bounds.Width,bounds.Height);
                if(tablePage)
                {
                    c.Padding=Scaled(padding); c.Margin=Scaled(margin);
                    if(!min.IsEmpty) c.MinimumSize=new Size(D(min.Width),D(min.Height));
                }
                if(c is Rail) c.Width=D(12);
            });
            if(c is Rows rows)
            {
                int height=rows.HeightPerRow;
                metrics.Add(()=>rows.HeightPerRow=D(height));
            }
            if(c is TableLayoutPanel table)
                foreach(RowStyle row in table.RowStyles)
                    if(row.SizeType==SizeType.Absolute)
                    {
                        int height=(int)row.Height;
                        metrics.Add(()=>row.Height=D(height));
                    }
            if(c is ComboBox combo && combo.DrawMode==DrawMode.OwnerDrawFixed)
                metrics.Add(()=>combo.ItemHeight=D(combo==sources?26:22));
            if(c is ListBox list && list.DrawMode==DrawMode.OwnerDrawFixed)
                metrics.Add(()=>list.ItemHeight=D(36));
            if(c is DataGridView grid)
            {
                var cell=grid.DefaultCellStyle.Padding;
                var header=grid.ColumnHeadersDefaultCellStyle.Padding;
                var first=grid.Columns[0].DefaultCellStyle.Padding;
                metrics.Add(()=>{
                    grid.DefaultCellStyle.Padding=Scaled(cell);
                    grid.ColumnHeadersDefaultCellStyle.Padding=Scaled(header);
                    grid.Columns[0].DefaultCellStyle.Padding=Scaled(first);
                    grid.ColumnHeadersHeight=D(32); grid.RowTemplate.Height=D(34);
                    foreach(DataGridViewRow row in grid.Rows) row.Height=D(34);
                });
                return;
            }
            if(c is TextBoxBase || c is ListControl || c is UpDownBase) return;
            foreach(Control child in c.Controls) Remember(child,tablePage,fixedBounds || c.Parent==settings || c==preferences || c==dataBox);
        }
        private Rectangle lastWork;
        private int lastDpi;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);
        private void RefreshMonitor(bool force)
        {
            if(layingOut || !TopLevel || !IsHandleCreated || IsDisposed || WindowState==FormWindowState.Minimized) return;
            var work=Screen.FromHandle(Handle).WorkingArea;
            int dpi=DeviceDpi;
            try { int value=(int)GetDpiForWindow(Handle); if(value>=72) dpi=value; }
            catch(EntryPointNotFoundException) {}
            if(force || work!=lastWork || lastDpi!=dpi) ApplyMonitor(dpi,work,Bounds);
        }
        private float FitScale(int dpi,Size work)
        {
            float limit=Math.Min((work.Width-48)/950f,(work.Height-100)/670f);
            float automatic=Math.Min(dpi/96f,limit);
            float requested=automatic*(zoomChoice==0?.9f:zoomChoice==2?1.1f:1f);
            return Math.Max(.65f,Math.Min(requested,limit));
        }
        private static Rectangle Within(Rectangle r,Rectangle work)
        {
            r.Width=Math.Min(r.Width,work.Width);r.Height=Math.Min(r.Height,work.Height);
            r.X=Math.Max(work.Left,Math.Min(r.X,work.Right-r.Width));
            r.Y=Math.Max(work.Top,Math.Min(r.Y,work.Bottom-r.Height));
            return r;
        }
        private void ApplyMonitor(int dpi,Rectangle work,Rectangle suggested)
        {
            lastWork=work;lastDpi=dpi;
            preferredScale=FitScale(dpi,work.Size);
            layingOut=true;
            try
            {
                MinimumSize=Size.Empty;
                MinimumSize=SizeFromClientSize(new Size((int)Math.Ceiling(948*preferredScale),(int)Math.Ceiling(668*preferredScale)));
                if(suggested.Width>0 && suggested.Height>0 && WindowState==FormWindowState.Normal)
                {
                    suggested.Width=Math.Max(MinimumSize.Width,suggested.Width);
                    suggested.Height=Math.Max(MinimumSize.Height,suggested.Height);
                    Bounds=Within(suggested,work);
                }
            }
            finally { layingOut=false; }
            Arrange(true);
        }
        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            // Form.Scale would multiply already scaled controls and fonts.
            base.OnDpiChanged(e);
            e.Cancel=true;
        }
        private void Arrange(bool force=false)
        {
            if (layingOut || WindowState==FormWindowState.Minimized || ClientSize.Width<1 || ClientSize.Height<1) return;
            layingOut=true;
            float fit=Math.Min(preferredScale,Math.Min(ClientSize.Width/948f,ClientSize.Height/668f));
            float scale=Math.Max(.65f,fit);
            bool changed=force || Math.Abs(scale-Ink.Scale)>.0001f;
            Ink.Scale=scale;
            int w=Units(ClientSize.Width),h=Units(ClientSize.Height);
            SuspendLayout();
            try
            {
                if(changed)
                {
                    Font=Face();
                    foreach(var apply in metrics) apply();
                    sources.DropDownWidth=D(530);
                }
                PlaceShell(w,h);
                for(int i=0;i<3;i++){zoom[i].Font=Face(14,true);Mark(zoom[i],i==zoomChoice);}
                if(changed)
                {
                    query.Arrange();library.Arrange();libraryGear.Arrange();
                    home.Arrange();timeline.Arrange();explorer.Arrange();archivePage.Arrange();
                    ledger.Arrange();
                    equipment.Arrange();
                    arsenal.FitLayout();
                    Invalidate(true);
                }
            }
            finally { layingOut=false; ResumeLayout(true); }
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if(dataBox.Visible)
            {
                if(keyData==Keys.Escape){CloseData(true);return true;}
                if(keyData==Keys.Tab || keyData==(Keys.Tab|Keys.Shift))
                {
                    if(rollBack.Visible && rollBack.Enabled && checkNow.Focused)rollBack.Focus();
                    else if(checkNow.Enabled && !checkNow.Focused)checkNow.Focus();
                    else CloseData(true);
                    return true;
                }
            }
            if(keyData==Keys.Escape && page==12 && !sources.DroppedDown)
            {
                if(manualRow.Visible){ToggleConnection();manualButton.Focus();}
                else SwitchPage(4);
                return true;
            }
            if ((page==0 || page==10) && keyData==Keys.OemQuestion) { (page==0?query:library).FocusSearch(); return true; }
            return base.ProcessCmdKey(ref msg,keyData);
        }
        protected override void OnShown(EventArgs e) { base.OnShown(e); if(TopLevel) { RefreshMonitor(true); StartMonitoringUI(); StartDataChecks(); } }
        protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); RefreshMonitor(false); }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            closing=true;
            timer.Stop();
            Stop("已停止");
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                FlushArchive();
                if(log!=null) { Note(LogEvent.Exit);log.Dispose();log=null; }
                if(borderRequested){borderRequested=false;borderMode(0);}
                clickTimer.Dispose();dataTimer.Dispose();timer.Dispose();overlay.Dispose();follower.Clear();
            }
            base.Dispose(disposing);
            if (disposing && planData!=null) planData.Dispose();
            if (disposing && libraryData!=null) libraryData.Dispose();
        }
    }
}
