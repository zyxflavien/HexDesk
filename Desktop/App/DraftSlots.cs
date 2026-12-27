using System;
using System.Collections.Generic;
using System.Linq;

namespace HexDesk
{
    // Private to the presentation path. One clock per position, based only on
    // independent readings. Never return a decorated scene to the recognizer.
    internal sealed class DraftSlots
    {
        private const int HoldMs=1400;
        private sealed class Slot
        {
            internal int Id,Misses;
            internal bool Established;
            internal long Seen;
            internal DraftLabel Name;
            internal bool Matches(int id,long now) => id>0 && Id==id && now>=Seen && now-Seen<HoldMs;
            internal void Read(int id,DraftLabel name,long now,bool corroborated)
            {
                Established=corroborated || Matches(id,now);
                Id=id;Name=name;Seen=now;Misses=0;
            }
            internal bool Keep(long now)
            {
                if(Established && Matches(Id,now) && ++Misses<=2) return true;
                Clear();return false;
            }
            internal void Clear() {Id=Misses=0;Name=null;Seen=0;Established=false;}
        }
        private readonly Slot[] side=Enumerable.Range(0,5).Select(i=>new Slot()).ToArray();
        private readonly Slot[] bench=Enumerable.Range(0,10).Select(i=>new Slot()).ToArray();
        private Scene view;
        private long centreUntil;
        private int[] inserted=Array.Empty<int>();
        private bool locked;
        internal int HeldMask {get; private set;}
        internal int DirectMask {get; private set;}
        internal bool Temporary => centreUntil>0 || HeldMask!=0 || side.Any(s=>s.Misses>0);
        internal void Clear()
        {
            foreach(var x in side)x.Clear();
            foreach(var x in bench)x.Clear();
            HeldMask=DirectMask=0;centreUntil=0;locked=false;view=null;inserted=Array.Empty<int>();
        }

        private static bool Obstructed(Scene raw,DraftLabel old)
        {
            return raw.Obstacles.Any(o=>o.Left<raw.DraftWidth*.241 && o.Right>raw.DraftWidth*.077 &&
                o.Top<old.Bottom && o.Bottom>old.Top);
        }

        internal Scene Compose(ScanFrame f,Scene raw,Scene centre,long now,long choicesAt)
        {
            if(raw.PresentationOnly || !raw.DraftContext || raw.Shop || raw.PracticeSurface || raw.Cards.Count>0 ||
                raw.Heroes.Count==0 || raw.Status.Contains("冲突") || raw.Sidebar.Length>5 ||
                raw.DraftWidth!=f.Width || raw.DraftHeight!=f.Height || raw.Owned.Count!=0 ||
                raw.BenchSlots.Length!=10 || f.CardLayout!=0 || !string.IsNullOrEmpty(f.Error))
            {Clear();return raw;}
            if(locked && (raw.Choosing || raw.Choices.Length!=0)) Clear();
            if(raw.LockedDraft)locked=true;
            view=centre.WithChoices(centre.Choices);view.FocusHero=centre.FocusHero;
            view.RecentSidebar=Array.Empty<int>();
            centreUntil=raw.Stabilized && centre.Choices.Length>0?choicesAt+1400:0;
            inserted=centre.Choices.Select(a=>a.Id).Except(raw.Heroes).ToArray();
            HeldMask=DirectMask=0;

            var rows=raw.Sidebar;
            bool valid=rows.All(r=>r.Id>0 && r.SidebarSlot>=0 && r.SidebarSlot<5 &&
                rows.Count(x=>x.Id==r.Id || x.SidebarSlot==r.SidebarSlot)==1 &&
                !raw.BenchSlots.Contains(r.Id) && !raw.Choices.Any(x=>x.Id==r.Id));
            if(!valid){Clear();return raw;}
            var exact=(int[])raw.BenchSlots.Clone();
            // The alternate grid is usable only with independent high matches.
            // Neither this grid nor held labels can bootstrap a draft scene.
            int[] direct=f.BenchDirect;
            int votes=Enumerable.Range(0,10).Count(i=>direct[i]>0 && exact[i]==0 &&
                !view.Heroes.Contains(direct[i]) && direct.Count(x=>x==direct[i])==1);
            if(votes+exact.Count(id=>id>0)>=3 && (raw.StrongDraft || raw.LockedDraft ||
                raw.Choosing || exact.Count(id=>id>0)>=2))
            {
                for(int i=0;i<10;i++)
                {
                    int id=direct[i];
                    if(id<=0 || exact[i]!=0 || view.Heroes.Contains(id) || direct.Count(x=>x==id)!=1) continue;
                    view.BenchSlots[i]=exact[i]=id;view.Heroes.Add(id);DirectMask|=1<<i;
                }
            }

            // Only raw rows and strong in-frame portrait matches can anchor
            // another position. A missing slot must prove its own continuity.
            int sameBench=Enumerable.Range(0,10).Count(i=>bench[i].Matches(exact[i],now));
            int sameSide=rows.Count(r=>side[r.SidebarSlot].Matches(r.Id,now));
            int n=exact.Count(id=>id>0);
            bool anchor=sameBench>=2 || sameSide>=2 ||
                (sameSide+sameBench>=2 && (raw.LockedDraft || raw.PickButtonAndHeader));
            bool dense=n>=3 && rows.Length>=2;
            for(int i=0;i<bench.Length;i++)
            {
                var cell=bench[i];
                if(exact[i]>0)
                {
                    if(exact.Count(v=>v==exact[i])==1) cell.Read(exact[i],null,now,dense);
                    else cell.Clear();
                    continue;
                }
                // A flat, empty or changed portrait must vanish on this frame.
                if(!anchor || cell.Id==0 || f.BenchSupport[i]!=cell.Id ||
                    f.BenchSupport.Count(x=>x==cell.Id)!=1 || view.Heroes.Contains(cell.Id))
                {cell.Clear();continue;}
                if(!cell.Keep(now))continue;
                view.BenchSlots[i]=cell.Id;view.Heroes.Add(cell.Id);HeldMask|=1<<i;
            }
            var shown=rows.ToList();
            for(int i=0;i<side.Length;i++)
            {
                var cell=side[i];
                var row=rows.FirstOrDefault(x=>x.SidebarSlot==i);
                if(row!=null)
                {
                    cell.Read(row.Id,row,now,dense || (rows.Length>=3 && raw.StrongDraft));
                    continue;
                }
                if(!anchor || cell.Id==0 || view.Heroes.Contains(cell.Id) || f.BenchSupport.Contains(cell.Id) ||
                    raw.CenterNames.Any(c=>c.Id==cell.Id) || Obstructed(raw,cell.Name))
                {cell.Clear();continue;}
                if(!cell.Keep(now))continue;
                shown.Add(cell.Name);view.Heroes.Add(cell.Id);
            }
            view.Sidebar=shown.OrderBy(x=>x.SidebarSlot).ToArray();
            return view;
        }

        // Expire only borrowed slots, even if a recognition worker is still
        // busy. Never move a deadline by repainting or receiving another miss.
        internal Scene Expire(long now)
        {
            if(view==null || !Temporary)return null;
            Scene next=null;
            Action clone=()=>{
                if(next!=null)return;
                next=view.WithChoices(view.Choices);next.FocusHero=view.FocusHero;
            };
            for(int i=0;i<bench.Length;i++)
            {
                var cell=bench[i];
                if(cell.Misses==0 || cell.Matches(cell.Id,now))continue;
                clone();next.Heroes.Remove(cell.Id);next.BenchSlots[i]=0;HeldMask&=~(1<<i);cell.Clear();
            }
            foreach(var cell in side)
            {
                if(cell.Misses==0 || cell.Matches(cell.Id,now))continue;
                clone();next.Heroes.Remove(cell.Id);
                next.Sidebar=next.Sidebar.Where(a=>a.Id!=cell.Id).ToArray();
                cell.Clear();
            }
            if(centreUntil>0 && now>=centreUntil)
            {
                clone();next.Choices=Array.Empty<DraftLabel>();
                next.Heroes.RemoveAll(x=>inserted.Contains(x));centreUntil=0;
            }
            if(next!=null)view=next;
            return next;
        }
    }
}
