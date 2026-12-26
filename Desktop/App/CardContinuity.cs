using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;

namespace HexDesk
{
    // One missed observation may shorten, but never extend, the lifetime of a
    // confirmed automatic card overlay. No image or OCR text is kept here.
    internal sealed class CardContinuity
    {
        internal const int PollMs=550, RetryMs=180, LifeMs=3000, BridgeMs=1100, DisplayMs=4500;
        private WindowTarget owner;
        private Rectangle area;
        private long deadline,fullUntil,pairUntil;
        private int layout;
        private int[] pairSlots;
        private bool bridged,partialShown;
        private SeenCard[] cards;
        private readonly HashSet<string> labels=new HashSet<string>(Book.Augments.Select(a=>Key(a.Name)));

        private static string Key(string value)
        {
            return new string((value??"").Normalize(NormalizationForm.FormKC).Where(c=>char.IsLetterOrDigit(c)||c=='!').ToArray());
        }
        internal void Clear()
        {
            owner=null; cards=null; pairSlots=null; layout=0;
            deadline=fullUntil=pairUntil=0; bridged=partialShown=false;
        }
        internal long Confirm(WindowTarget source,Rectangle bounds,ScanFrame frame,Scene scene,long now)
        {
            Clear();
            owner=source; area=bounds; layout=scene.Cards.Count;
            bool exact=!source.Synthetic && scene.Partial==null && layout==3 &&
                scene.Owned.Count==0 && !scene.Shop && scene.Heroes.Count==0 && frame.Bench.Count==0 &&
                !scene.Status.Contains("近似") && !scene.Status.Contains("演示") &&
                frame.Width==bounds.Width && frame.Height==bounds.Height;
            cards=exact?scene.Cards.Select(Clone).ToArray():null;
            fullUntil=now+LifeMs;
            return deadline=now+DisplayMs;
        }
        private static SeenCard Clone(SeenCard c)
        {
            return new SeenCard {Id=c.Id,X=c.X,Y=c.Y,Label=c.Label,TitleCenter=c.TitleCenter};
        }
        internal Scene Anchor(WindowTarget source,Rectangle bounds,long now)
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
                if (slot<0 || slots[slot]!=0) return false;
                slots[slot]=hit.Id;
            }
            if (now>=fullUntil && (f.CardLayout!=3 || pairSlots==null || !pairSlots.SequenceEqual(slots))) return false;
            pairSlots=slots;
            partialShown=true;
            pairUntil=f.CardLayout==3?now+LifeMs:fullUntil;
            expiry=deadline=pairUntil;
            return true;
        }
        internal static bool Ambiguous(Scene scene)
        {
            return scene!=null && scene.Cards.Count==0 && scene.Owned.Count==0 && scene.Heroes.Count==0 && !scene.Shop &&
                (scene.Status=="画面中未识别到文字" || scene.Status=="未确认场景，请手动核对");
        }
        internal bool CanRetry(WindowTarget source,Rectangle bounds,bool front,long now)
        {
            return owner!=null && owner==source && front && area==bounds && !bridged && now<deadline;
        }

        // An incomplete reroll can still contain a recognizable new title.
        // Never paint a guessed replacement. Drop the previous overlay immediately.
        private bool Changed(ScanFrame f)
        {
            if (f.Width!=area.Width || f.Height!=area.Height || f.Lines==null) return true;
            foreach (var line in f.Lines)
            {
                if (line==null) return true;
                string token=Key(line.Text);
                if (token=="胜利" || token=="失败" || token=="购买" || token=="对局结算" ||
                    token=="再来一局" || token=="接受对局" || token=="商店" || token.Contains("重新抽取")) return true;
                if (labels.Contains(token)) return true;
            }
            return false;
        }
        internal bool Bridge(WindowTarget source,Rectangle bounds,bool front,ScanFrame frame,Scene scene,long now,ref long expiry)
        {
            if (partialShown || !CanRetry(source,bounds,front,now) || expiry<=now) return false;
            if (frame.CardLayout!=layout || !Ambiguous(scene) || Changed(frame)) return false;
            bridged=true;
            expiry=Math.Min(Math.Min(deadline,expiry),now+BridgeMs);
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
