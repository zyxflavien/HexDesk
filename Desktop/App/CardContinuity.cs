using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;

namespace HexDesk
{
    // This path accepts neither a hero ID nor a plan. Until identity is confirmed
    // the only content is a current-frame card name and an explicit short prompt.
    internal static partial class OverlayLayout
    {
        internal static System.Collections.Generic.List<Strip> PendingIdentity(Size size, Scene scene,int hits)
        {
            var empty=new System.Collections.Generic.List<Strip>();
            if (size.Width<480 || size.Height<270 || scene==null || scene.Shop || scene.PracticeSurface ||
                scene.Heroes.Count!=0 || scene.Cards.Count<1 || scene.Cards.Count>4 ||
                (scene.Partial==null?scene.Cards.Count<3:!scene.Partial.Valid(scene,size.Width,size.Height))) return empty;
            var cards=scene.Cards.OrderBy(c=>c.X).ToArray();
            if (cards.Select(c=>c.Id).Distinct().Count()!=cards.Length ||
                cards.Any(c=>!(c.X>.04f && c.X<.96f && c.Y>.04f && c.Y<.84f) ||
                    !Book.Augments.Any(a=>a.Id==c.Id && a.Name==c.Label))) return empty;
            float pitch=(scene.Partial==null?cards.Zip(cards.Skip(1),(a,b)=>b.X-a.X).Min():scene.Partial.Pitch)*size.Width;
            int width=(int)Math.Min(Math.Min(.86f*pitch,.40f*size.Height),
                1.95f*size.Width*Math.Min(cards[0].X,1-cards.Last().X));
            if (width<112) return empty;
            float scale=Math.Min(2.6f,width/184f);
            int height=(int)Math.Ceiling(56*scale);
            int y=(int)((cards.Min(c=>c.Y)+.025f)*size.Height)-height;
            if (y<3) return empty;
            string hint=hits<0?"请手选英雄":hits==0?"英雄待认 · 可手选":"头像 "+hits+"/3 · 可手选";
            bool near=scene.Status.Contains("近似");
            return cards.Select(card=>new Strip {
                Area=new Rectangle((int)(card.X*size.Width-width/2f),y,width,height),
                Scale=scale, Lines=new[]{card.Label,near?"近似 · 可手选英雄":hint}
            }).ToList();
        }
    }

    // Geometry is short lived. No result or score may be repainted on a miss.
    internal sealed class CardContinuity
    {
        internal const int PollMs=550, RetryMs=180, LifeMs=3000, DisplayMs=4500, PartialMs=1500, HoldMs=950;
        private static List<Aug> labelSource;
        private static HashSet<string> allLabels;
        private WindowTarget owner;
        private Rectangle area;
        private long deadline,fullUntil,pairUntil,neutralUntil;
        private int layout;
        private int[] pairSlots;
        private bool geometryOnly,noticeAllowed;
        private int misses,holdMisses,quickMisses;
        private SeenCard[] cards;
        private static string Key(string value)
        {
            return new string((value??"").Normalize(NormalizationForm.FormKC).Where(c=>char.IsLetterOrDigit(c)||c=='!').ToArray());
        }
        private static HashSet<string> Labels()
        {
            var src=Book.Augments;
            if (!ReferenceEquals(labelSource,src))
            {
                allLabels=new HashSet<string>(src.Select(a=>Key(a.Name)).Where(k=>k.Length>0));
                labelSource=src;
            }
            return allLabels;
        }
        internal void Clear()
        {
            owner=null; cards=null; pairSlots=null; layout=0;
            deadline=fullUntil=pairUntil=neutralUntil=0; geometryOnly=noticeAllowed=false; misses=holdMisses=quickMisses=0;
        }
        internal long Confirm(WindowTarget source,Rectangle bounds,ScanFrame frame,Scene scene,long now)
        {
            Clear();
            owner=source; area=bounds; layout=scene.Cards.Count;
            bool safe=!source.Synthetic && !scene.PracticeSurface && scene.Partial==null && (layout==3 || layout==4) &&
                scene.Owned.Count==0 && !scene.Shop && scene.Heroes.Count==0 && frame.Bench.Count==0 &&
                !scene.Status.Contains("冲突") && !scene.Status.Contains("演示") &&
                frame.Width==bounds.Width && frame.Height==bounds.Height;
            geometryOnly=scene.Status.Contains("近似");
            noticeAllowed=safe && source.MatchClient && frame.CardLayout==layout;
            cards=safe && (!geometryOnly || noticeAllowed)?scene.Cards.OrderBy(c=>c.X).Select(Clone).ToArray():null;
            fullUntil=now+LifeMs;
            return deadline=now+DisplayMs;
        }
        private static SeenCard Clone(SeenCard c)
        {
            return new SeenCard {Id=c.Id,X=c.X,Y=c.Y,Label=c.Label,TitleCenter=c.TitleCenter};
        }
        internal Scene Anchor(WindowTarget source,Rectangle bounds,long now)
        {
            return geometryOnly || pairSlots!=null?null:PairReference(source,bounds,now);
        }
        // A previous approximate read is only positional context. Both titles
        // must now be exact matches at the original locations in a real layout.
        internal Scene PairReference(WindowTarget source,Rectangle bounds,long now)
        {
            if (!Current(source,bounds,now) || now>=Math.Max(fullUntil,pairUntil) || cards==null) return null;
            return new Scene { Cards=cards.Select(Clone).ToList() };
        }
        // Only titles verified by VisionService in this frame may change the
        // private slot reference. Positions always stay at the original full row.
        // Never reconstruct a display scene or start a new lifetime from this map.
        private int[] Map(Scene pair)
        {
            var slots=new int[layout];
            bool same=false;
            foreach(var hit in pair.Cards)
            {
                int i=Array.FindIndex(cards,c=>Math.Abs(c.X-hit.X)<=.0181f);
                if(i<0 || slots[i]!=0 || hit.Id<=0 || Math.Abs(cards[i].Y-hit.Y)>.0121f) return null;
                bool matches=cards[i].Id==hit.Id;
                if(!matches && (geometryOnly || cards.Any(c=>c.Id==hit.Id))) return null;
                if(matches && (pairSlots==null || pairSlots[i]==hit.Id)) same=true;
                slots[i]=hit.Id;
            }
            return same?slots:null;
        }
        private void Remember(Scene pair,int[] slots,long now)
        {
            foreach(var hit in pair.Cards)
            {
                int i=Array.IndexOf(slots,hit.Id);
                cards[i].Id=hit.Id;
                cards[i].Label=hit.Label;
            }
            pairSlots=slots;
            misses=holdMisses=quickMisses=0;
            neutralUntil=now+HoldMs;
        }
        // A fresh pair can re-confirm itself, not a missing card. Once the full
        // offer expires its geometry is only valid for those same two slots.
        internal bool AcceptPartial(ScanFrame f,Scene pair,long now,out long expiry)
        {
            expiry=0;
            if (cards==null || now>=deadline || now>=Math.Max(fullUntil,pairUntil) ||
                f==null || area.Size!=new Size(f.Width,f.Height) || !VisionService.SafeRefresh(f) ||
                (f.CardLayout!=0 && f.CardLayout!=layout) || pair==null || pair.Partial==null ||
                pair.Partial.Columns!=layout || pair.Partial.Independent || pair.Cards.Count<2 || pair.Cards.Count>=layout ||
                !pair.Partial.Valid(pair,f.Width,f.Height)) return false;
            var slots=Map(pair);
            if(slots==null || (geometryOnly && f.CardLayout!=layout)) return false;
            if (now>=fullUntil && (f.CardLayout!=layout || pairSlots==null || !pairSlots.SequenceEqual(slots))) return false;
            Remember(pair,slots,now);
            pairUntil=f.CardLayout==layout?now+LifeMs:fullUntil;
            expiry=deadline=pairUntil;
            return true;
        }
        // Absorb a single transient OCR/layout dropout without blinking the overlay,
        // provided no shop, scoreboard, match-end marker or new card title appeared.
        internal bool Hold(WindowTarget source,Rectangle bounds,ScanFrame f,Scene scene,long now,out long expiry)
        {
            expiry=0;
            if (holdMisses>=1 || now>=fullUntil || source==null || !source.MatchClient || pairSlots!=null || cards==null || geometryOnly || !Current(source,bounds,now) ||
                f==null || !string.IsNullOrEmpty(f.Error) || f.Width!=bounds.Width || f.Height!=bounds.Height ||
                !Ambiguous(scene) || scene.Status.Contains("标点") || !VisionService.SafeRefresh(f)) return false;
            // A live but unreadable panel can already be a new roll. The old
            // all-column score layer is unsafe; let WatchLayout show a notice.
            if(f.CardLayout!=0 || f.CardText.Count!=0 || (f.IconScores!=null && f.IconScores.Count!=0)) return false;
            var known=Labels();
            if (f.Lines!=null)
            {
                foreach (var line in f.Lines)
                {
                    if (line==null || string.IsNullOrEmpty(line.Text)) continue;
                    string token=Key(line.Text);
                    // A lone old title proves nothing about the unseen slots.
                    if(cards.Any(c=>Math.Abs((line.X+line.Width*.5)/f.Width-c.X)<.12*f.Height/f.Width &&
                        Math.Abs((line.Y+line.Height*.5)/f.Height-c.TitleCenter)<=.026)) return false;
                    if (token.Contains("选择皮肤") || token.Contains("皮肤选择") || token.Contains("选择你的皮肤") ||
                        token.Contains("更换皮肤") || token=="已锁定" || token=="调整符文") return false;
                    if (token.Length>0 && known.Contains(token)) return false;
                }
            }
            holdMisses++;
            quickMisses++;
            expiry=neutralUntil=deadline=Math.Min(fullUntil,Math.Min(deadline,now+HoldMs));
            return expiry>now;
        }
        internal bool KeepQuickRetry(WindowTarget source,Rectangle bounds,long now)
        {
            return KeepQuickRetry(source,bounds,now,null,null);
        }
        internal bool KeepQuickRetry(WindowTarget source,Rectangle bounds,long now,ScanFrame frame,Scene scene)
        {
            if (source==null || !source.MatchClient || !Current(source,bounds,now) || quickMisses>=3) return false;
            // OnGap has rechecked foreground and bounds. It clears the overlay
            // on this path. One transient drop may retain geometry, never scores.
            if(quickMisses==0 && cards!=null && !geometryOnly && now<fullUntil &&
                scene==null && frame!=null && ErrorPolicy.Classify(frame.Error)==CaptureFault.Drop)
            {
                holdMisses=quickMisses=1;
                neutralUntil=0;
                deadline=Math.Min(deadline,fullUntil);
                return true;
            }
            cards=null;pairSlots=null;fullUntil=pairUntil=0;
            neutralUntil=0;
            quickMisses++;
            return true;
        }
        internal static bool Ambiguous(Scene scene)
        {
            return scene!=null && scene.Cards.Count==0 && scene.Owned.Count==0 && scene.Heroes.Count==0 && !scene.Shop &&
                (scene.Status=="画面中未识别到文字" || scene.Status=="未确认场景，请手动核对" ||
                    scene.Status=="同名卡标点未确认，请手动核对");
        }
        internal bool Current(WindowTarget source,Rectangle bounds,long now)
        {
            return owner!=null && owner==source && area==bounds && now<deadline;
        }
        internal bool AcceptCurrent(WindowTarget source,Rectangle bounds,ScanFrame f,Scene partial,long now,out long expiry)
        {
            expiry=0;
            if(source==null || !source.MatchClient || !VisionService.SafeRefresh(f) ||
                f.Width!=bounds.Width || f.Height!=bounds.Height ||
                (f.CardLayout!=3 && f.CardLayout!=4) || partial==null || partial.Partial==null ||
                !partial.Partial.Independent || partial.Partial.Columns!=f.CardLayout ||
                (partial.Partial.Isolated && !partial.Partial.From(f)) ||
                !partial.Partial.Valid(partial,f.Width,f.Height))
                return false;
            // A matching independent pair should not destroy a still-valid
            // full grid just because the next frame may miss the native layout.
            if(!partial.Partial.Isolated && Current(source,bounds,now) && now<fullUntil && cards!=null &&
                !geometryOnly && f.CardLayout==layout)
            {
                var slots=Map(partial);
                if(slots!=null)
                {
                    Remember(partial,slots,now);
                    pairUntil=0;
                    expiry=deadline=now+PartialMs;
                    return true;
                }
            }
            // A new batch or a cold pair cannot seed geometry on its own.
            Clear();
            owner=source;area=bounds;layout=f.CardLayout;noticeAllowed=true;
            neutralUntil=now+HoldMs;
            expiry=deadline=now+PartialMs;
            return true;
        }

        // A fresh native layout can support a text-only notice. A lone cold
        // layout gets one quick rescan first, never a score or an inferred name.
        internal bool WatchLayout(WindowTarget source,Rectangle bounds,ScanFrame f,Scene scene,long now,
            out long expiry,out int delay)
        {
            expiry=0;delay=RetryMs;
            if (source==null || !source.MatchClient || !Ambiguous(scene) || f==null || f.IconScores==null ||
                f.Width!=bounds.Width ||
                f.Height!=bounds.Height || !VisionService.SafeRefresh(f))
                return false;
            bool text=f.CardText.Any(s=>!string.IsNullOrWhiteSpace(s.Text));
            int columns=f.CardLayout;
            if(columns==0 && !text && f.IconScores.Count==0 &&
                Current(source,bounds,now) && noticeAllowed)
            {
                bool lone=f.Lines.Count==1 && cards!=null && now<fullUntil &&
                    Labels().Contains(Key(f.Lines[0].Text)) && cards.Any(c=>
                        Math.Abs((f.Lines[0].X+f.Lines[0].Width*.5)/f.Width-c.X)<=.0181 &&
                        Math.Abs((f.Lines[0].Y+f.Lines[0].Height*.5)/f.Height-c.TitleCenter)<=.025);
                if(lone && neutralUntil==0) neutralUntil=Math.Min(fullUntil,now+HoldMs);
                if((lone || f.Lines.Count==0) && now<neutralUntil)
                {
                    // Only a scoreless notice, bounded by the first occlusion.
                    // Monitor replaces the entire previous layer on this path.
                    holdMisses=1;
                    expiry=deadline=Math.Min(deadline,neutralUntil);
                    return true;
                }
            }
            if(columns==0 && text)
            {
                // This may justify a retry notice only. Never infer the actual card layout for matching.
                var supported=f.IconScores.Where(p=>p.Value!=null && p.Value.Values.Any(x=>x>=.80f && x<=1))
                    .GroupBy(p=>p.Key/10).Where(g=>g.Count()>=2).Select(g=>g.Key).ToArray();
                if(supported.Length==1) columns=supported[0];
            }
            if(columns!=3 && columns!=4) return false;
            bool repeat=Current(source,bounds,now) && layout==columns && noticeAllowed;
            if (!repeat)
            {
                Clear();
                owner=source;area=bounds;layout=columns;noticeAllowed=true;
            }
            if (++misses>3) delay=PollMs;
            bool evidence=text ||
                f.IconScores.Any(p=>p.Key/10==layout && p.Value!=null && p.Value.Values.Any(x=>x>=.80f && x<=1));
            // Expiry here belongs only to a scoreless strip. Neither fullUntil
            // nor pairUntil can be extended by a sequence of unreadable frames.
            holdMisses=1;
            neutralUntil=0;
            deadline=now+PartialMs;
            if (repeat || evidence) expiry=deadline;
            return true;
        }
    }

    internal enum CaptureFault { Stop, Drop, Retry }
    internal static class ErrorPolicy
    {
        // Only known transient failures are retryable. Explicit denial, closed
        // windows, protected content, missing components and unknown errors stop.
        internal static CaptureFault Classify(string reason)
        {
            switch(reason)
            {
                case "没有收到 GPU 帧，请检查窗口状态与捕获权限。":
                case "无法读取 GPU 纹理。":
                case "上次识别尚未结束，请稍后重试。":
                    return CaptureFault.Drop;
                case "识别超时，请重试。":
                case "中文 OCR 超时，请尝试较小的窗口。":
                case "系统捕获或识别超时，请稍后重试。":
                case "窗口边界或缩放已改变，请待窗口稳定后重试。":
                case "窗口尺寸变化，请重试。":
                case "客户区尺寸变化，请重试。":
                case "窗口不可见或已最小化，请还原后重试。":
                case "GPU 帧尺寸或格式无效。":
                    return CaptureFault.Retry;
                default: return CaptureFault.Stop;
            }
        }
    }
}
