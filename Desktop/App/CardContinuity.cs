using System;
using System.Drawing;
using System.Linq;

namespace HexDesk
{
    // Geometry is short lived. No result or score may be repainted on a miss.
    internal sealed class CardContinuity
    {
        internal const int PollMs=550, RetryMs=180, LifeMs=3000, DisplayMs=4500;
        private WindowTarget owner;
        private Rectangle area;
        private long deadline,fullUntil,pairUntil;
        private int layout;
        private int[] pairSlots;
        private bool geometryOnly,noticeAllowed;
        private int misses;
        private SeenCard[] cards;
        internal void Clear()
        {
            owner=null; cards=null; pairSlots=null; layout=0;
            deadline=fullUntil=pairUntil=0; geometryOnly=noticeAllowed=false; misses=0;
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
            cards=safe && layout==3 && (!geometryOnly || noticeAllowed)?scene.Cards.Select(Clone).ToArray():null;
            fullUntil=now+LifeMs;
            return deadline=now+DisplayMs;
        }
        private static SeenCard Clone(SeenCard c)
        {
            return new SeenCard {Id=c.Id,X=c.X,Y=c.Y,Label=c.Label,TitleCenter=c.TitleCenter};
        }
        internal Scene Anchor(WindowTarget source,Rectangle bounds,long now)
        {
            return geometryOnly?null:PairReference(source,bounds,now);
        }
        // A previous approximate read is only positional context. Both titles
        // must now be exact matches at the original locations in a real layout.
        internal Scene PairReference(WindowTarget source,Rectangle bounds,long now)
        {
            if (owner==null || owner!=source || bounds!=area || now>=Math.Max(fullUntil,pairUntil) || cards==null) return null;
            return new Scene { Cards=cards.Select(Clone).ToList() };
        }
        // A fresh pair can re-confirm itself, not a missing card. Once the full
        // offer expires its geometry is only valid for those same two slots.
        internal bool AcceptPartial(ScanFrame f,Scene pair,long now,out long expiry)
        {
            expiry=0;
            if (cards==null || now>=Math.Max(fullUntil,pairUntil) ||
                (f.CardLayout!=0 && f.CardLayout!=3) || pair.Partial==null ||
                !pair.Partial.Valid(pair,f.Width,f.Height)) return false;
            int[] slots=new int[3];
            foreach (var hit in pair.Cards)
            {
                int slot=Array.FindIndex(cards,c=>Math.Abs(c.X-hit.X)<=.0181f);
                if (slot<0 || slots[slot]!=0 || (geometryOnly && (f.CardLayout!=3 || cards[slot].Id!=hit.Id))) return false;
                slots[slot]=hit.Id;
            }
            if (now>=fullUntil && (f.CardLayout!=3 || pairSlots==null || !pairSlots.SequenceEqual(slots))) return false;
            pairSlots=slots;
            misses=0;
            pairUntil=f.CardLayout==3?now+LifeMs:fullUntil;
            expiry=deadline=pairUntil;
            return true;
        }
        internal static bool Ambiguous(Scene scene)
        {
            return scene!=null && scene.Cards.Count==0 && scene.Owned.Count==0 && scene.Heroes.Count==0 && !scene.Shop &&
                (scene.Status=="画面中未识别到文字" || scene.Status=="未确认场景，请手动核对");
        }
        internal bool Current(WindowTarget source,Rectangle bounds,long now)
        {
            return owner!=null && owner==source && area==bounds && now<deadline;
        }
        internal bool Rechecking(WindowTarget source,Rectangle bounds,ScanFrame f,Scene scene,long now,out int delay)
        {
            delay=RetryMs;
            if (!Current(source,bounds,now) || !noticeAllowed || f.CardLayout!=layout ||
                f.Width!=bounds.Width || f.Height!=bounds.Height || !Ambiguous(scene) ||
                !VisionService.SafeRefresh(f)) return false;
            // Do not renew deadline from layout alone, even for identical frames.
            if (++misses>3) delay=PollMs;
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
