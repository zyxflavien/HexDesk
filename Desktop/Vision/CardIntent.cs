using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace HexDesk
{
    // One foreground session, UI thread only. The caller owns authorization
    // and cancellation. Never retain a frame, input position or input history.
    internal sealed class CardIntent
    {
        private enum Phase { Idle, WaitUp, Ready, Press, Ignore, Review }
        private const int FreshMs=1800, ReviewMs=5500, MaxPressMs=420, SampleGapMs=110;
        private Phase phase;
        private int round, width, height, slot;
        private int[] ids, held;
        private double[] centers, titles;
        private long lastTime, lastStart, finished, sampled, pressed, released, refreshAt, barrier;

        internal CardIntent() { Reset(); }
        internal bool Armed => phase==Phase.WaitUp || phase==Phase.Ready || NeedsPoint;
        internal bool Pending => phase==Phase.Review;
        internal bool NeedsPoint => phase==Phase.Press || phase==Phase.Ignore;
        internal bool Wake { get; private set; }
        internal bool RefreshPending => refreshAt>=0;

        internal void Reset()
        {
            phase=Phase.Idle;
            round=width=height=0;
            slot=-1;
            ids=held=null;
            centers=titles=null;
            Wake=false;
            lastTime=lastStart=finished=sampled=pressed=released=refreshAt=barrier=-1;
        }

        // A worker already in flight before a rejected gesture cannot arm it.
        private void Stop(long now)
        {
            Reset();
            barrier=now;
        }

        private bool Advance(long now)
        {
            if(now<0 || now<lastTime) { Reset(); return false; }
            lastTime=now;
            if(Armed && !NeedsPoint && now-lastStart>=FreshMs)
            {
                // A fresh worker may still be completing a new panel. Disarm
                // input during the gap without invalidating that newer frame.
                Stop(Math.Max(refreshAt,Math.Max(lastStart,finished-1)));
                lastTime=now;
            }
            if((NeedsPoint && now-lastStart>=FreshMs) || (Pending && now-released>=ReviewMs))
            {
                Stop(now);
                return false;
            }
            if(phase==Phase.Press && (now-pressed>MaxPressMs || now-sampled>SampleGapMs))
                phase=Phase.Ignore;
            if(phase==Phase.Ready && now-sampled>SampleGapMs)phase=Phase.WaitUp;
            return true;
        }

        internal bool CanSample(long now) => Advance(now) && Armed;

        // Native panels have side edges .118-.143 frame heights from their
        // centres. Leave room for title jitter, the bottom strip and reroll.
        private int Hit(int x,int y)
        {
            if(x<0 || y<0 || x>=width || y>=height)return -1;
            for(int i=0;i<ids.Length;i++)
                if(Math.Abs(x-centers[i])<.084*height &&
                    y>titles[i]-.136*height && y<titles[i]+.122*height)return i;
            return -1;
        }

        internal void Sample(bool down,int x,int y,long now)
        {
            Wake=false;
            if(!Advance(now))return;
            if(Pending)
            {
                if(down)Stop(now);
                return;
            }
            if(!Armed)return;
            sampled=now;
            if(down || NeedsPoint)
            {
                if(x<0 || y<0 || x>=width || y>=height) { Stop(now);return; }
                // Guard a generous band around each reroll control, including
                // drags that enter it. Positions are consumed only in this call.
                for(int i=0;i<ids.Length;i++)
                    if(Math.Abs(x-centers[i])<.159*height && y>titles[i]+.14*height &&
                        y<titles[i]+.42*height)refreshAt=now;
            }
            if(phase==Phase.WaitUp)
            {
                if(!down)phase=Phase.Ready;
                else if(RefreshPending)phase=Phase.Ignore;
                return;
            }
            if(phase==Phase.Ready)
            {
                if(!down)return;
                Wake=true;
                slot=RefreshPending?-1:Hit(x,y);
                pressed=now;
                phase=slot<0?Phase.Ignore:Phase.Press;
                return;
            }
            if(RefreshPending || Hit(x,y)!=slot)phase=Phase.Ignore;
            if(down)return;
            if(phase==Phase.Ignore || now-pressed<12)
            {
                if(RefreshPending)refreshAt=now;
                slot=-1;
                pressed=-1;
                phase=Phase.Ready;
                return;
            }
            released=now;
            phase=Phase.Review;
        }

        private static string Key(string value)
        {
            var key=new StringBuilder(value.Length);
            foreach(char c in value)
                if(!char.IsWhiteSpace(c))key.Append(c=='！'?'!':char.ToUpperInvariant(c));
            return key.ToString();
        }

        private static bool Valid(ScanFrame f,Scene s,int r,int[] owned,bool inFlight)
        {
            if(f==null || s==null || r<1 || r>4 || owned==null || owned.Length>=6 ||
                owned.Any(id=>id<=0) || owned.Distinct().Count()!=owned.Length ||
                !string.IsNullOrEmpty(f.Error) || f.Height<640 || f.Height>32768 ||
                f.Width<1.5*f.Height || f.Width>2.5*f.Height || f.Width>32768 ||
                f.Lines==null || f.Lines.Count>1024 ||
                f.CardText==null || f.CardText.Count>256 || f.IconScores==null ||
                f.Bench==null || f.Bench.Count!=0 || f.BenchSlots.Any(id=>id!=0) ||
                f.OutcomeText.Count!=0 || f.SkinText.Count!=0 || f.SelfSource==SelfEvidence.Conflict ||
                s.Cards==null || s.Owned==null || s.Heroes==null || s.Heroes.Count!=0 ||
                s.Shop || s.Partial!=null || s.PracticeSurface || s.PresentationOnly || s.DraftContext ||
                s.DraftEstimate || s.Choosing || s.LockedDraft || s.Status==null ||
                s.Status.Contains("冲突") || s.Status.Contains("异常") || s.Status.Contains("演示") ||
                s.Status.Contains("近似") || s.Status.Contains("标点"))return false;
            bool readable=false;
            foreach(var l in f.Lines)
            {
                if(l==null || l.Text==null || l.Text.Length>256 || l.X<0 || l.Y<0 ||
                    l.Width<=0 || l.Height<=0 || l.Width>f.Width-l.X || l.Height>f.Height-l.Y)return false;
                string t=Key(l.Text);
                if(t.Length==0)continue;
                readable=true;
                if(t=="TAB" || t=="SHOP" || t=="胜利" || t=="失败" || t=="继续" ||
                    t=="VICTORY" || t=="DEFEAT" || t=="CONTINUE" || t.Contains("商店") ||
                    t.Contains("ITEMSHOP") || t.Contains("SCOREBOARD") || t.Contains("计分板") ||
                    t.Contains("记分板") || t.Contains("双方战绩") || t.Contains("对战信息") ||
                    t.Contains("比分板") || t.Contains("战绩面板") || t.Contains("对战面板") ||
                    t.Contains("所有物品") || t.Contains("推荐装备") || t.Contains("退出游戏") ||
                    t.Contains("选择英雄") || t.Contains("选择皮肤") || t.Contains("备战席") ||
                    t.Contains("游戏结束") || t.Contains("对局结算") || t.Contains("再来一局") ||
                    t.Contains("返回大厅") || t=="CONTINUEGAME" || t=="EXITGAME" || t.Contains("RETURNTOLOBBY") ||
                    t.Contains("模拟卡面") || t.Contains("重新连接") || t.Contains("游戏已暂停") ||
                    t.Contains("正在重连") || t.Contains("断开连接") || t.Contains("RECONNECT") ||
                    t.Contains("GAMEPAUSED") || t=="设置" || t=="选项" || t=="OPTIONS" ||
                    t=="继续游戏" || t=="游戏菜单" || t=="遮挡")return false;
            }
            return (readable || inFlight) && f.CardText.All(l=>l!=null && l.Text!=null && l.Text.Length<=256 &&
                l.X>=0 && l.Y>=0 && l.Width>0 && l.Height>0 && l.Width<=f.Width-l.X && l.Height<=f.Height-l.Y);
        }

        // VisionService can join a split dictionary title. Recheck the entire
        // aligned run against the actual centre without substring matching.
        private static bool LiteralTitle(ScanFrame f,SeenCard c)
        {
            double h=f.Height,cx=c.X*f.Width,cy=c.TitleCenter*h;
            var run=f.Lines.Where(l=>Math.Abs(l.Y+.5*l.Height-cy)<=.014*h &&
                Math.Abs(l.X+.5*l.Width-cx)<=.14*h).OrderBy(l=>l.X).ToArray();
            if(run.Length==0 || run.Length>12)return false;
            var first=run[0];
            int left=first.X,top=first.Y,right=left,bottom=top;
            var text=new StringBuilder();
            foreach(var l in run)
            {
                if(l.Height<.011*h || l.Height>.039*h || l.Width<2 ||
                    Math.Abs(l.Y+.5*l.Height-cy)>.008*h ||
                    Math.Abs(l.Y+.5*l.Height-first.Y-.5*first.Height)>.48*Math.Min(first.Height,l.Height) ||
                    l.X<right || l.X-right>.85*first.Height)return false;
                right=l.X+l.Width;top=Math.Min(top,l.Y);bottom=Math.Max(bottom,l.Y+l.Height);
                text.Append(Key(l.Text));
            }
            return right-left>=.02*h && right-left<=.28*h && bottom-top<=.039*h &&
                Math.Abs((left+right)*.5-cx)<=.009*h && Math.Abs((top+bottom)*.5-cy)<=.008*h &&
                text.ToString()==Key(c.Label);
        }

        // exactOffer includes the caller's dictionary, identity and round checks.
        // Independently bind every position to one literal title on this frame.
        private static bool ClearRow(ScanFrame f,Scene s,int[] owned)
        {
            int n=s.Cards.Count;
            if((n!=3 && n!=4) || f.CardLayout!=n || s.Status.Contains("未确认") ||
                s.Status.Contains("仅识别") || s.Status.Contains("待核") || s.Owned.Except(owned).Any() ||
                f.IconScores.Keys.Any(k=>k<n*10 || k>=n*10+n))return false;
            double h=f.Height,w=f.Width;
            for(int i=0;i<n;i++)
            {
                var c=s.Cards[i];
                if(c==null || c.Id<=0 || string.IsNullOrWhiteSpace(c.Label) || c.Label.Length>256 ||
                    owned.Contains(c.Id) || s.Cards.Take(i).Any(p=>p.Id==c.Id || p.Label==c.Label) ||
                    !(c.TitleCenter>=.382 && c.TitleCenter<=.438) ||
                    !(Math.Abs(c.X*w-w*.5-(i-(n-1)*.5)*.34*h)<=.027*h))return false;
                if(i>0 && Math.Abs((c.X-s.Cards[i-1].X)*w-.34*h)>.036*h)return false;
                if(f.IconScores.TryGetValue(n*10+i,out var icons))
                {
                    if(icons==null || icons.Count>512 ||
                        icons.Any(x=>x.Key<=0 || !(x.Value>=0 && x.Value<=1)))return false;
                    icons.TryGetValue(c.Id,out float own);
                    if(icons.Any(x=>x.Key!=c.Id && x.Value>=.70f && x.Value>own+.10f))return false;
                }
                if(!LiteralTitle(f,c))return false;
            }
            return s.Cards.Max(c=>c.TitleCenter)-s.Cards.Min(c=>c.TitleCenter)<=.018;
        }

        private bool SameRow(ScanFrame f,Scene s)
        {
            if(ids.Length!=s.Cards.Count)return false;
            for(int i=0;i<ids.Length;i++)
            {
                var c=s.Cards[i];
                if(c.Id!=ids[i] || Math.Abs(c.X*f.Width-centers[i])>.015*height ||
                    Math.Abs(c.TitleCenter*f.Height-titles[i])>.012*height)return false;
            }
            return true;
        }

        private void Arm(ScanFrame f,Scene s,int r,int[] owned)
        {
            Reset();
            round=r;
            width=f.Width;
            height=f.Height;
            held=(int[])owned.Clone();
            ids=s.Cards.Select(c=>c.Id).ToArray();
            centers=s.Cards.Select(c=>(double)c.X*width).ToArray();
            titles=s.Cards.Select(c=>(double)c.TitleCenter*height).ToArray();
            phase=Phase.WaitUp;
        }

        private static readonly Regex Kda=new Regex(@"^[0-9]{1,3}/[0-9]{1,3}/[0-9]{1,3}$");
        private static readonly Regex Clock=new Regex(@"^[0-9]{1,3}[:：][0-5][0-9]$");
        private static readonly Regex Resource=new Regex(@"^([0-9]{1,6})/([0-9]{2,6})$");

        private bool Opposed(ScanFrame f,Scene scene)
        {
            int pick=ids[slot];
            return f.HudAdded!=0 || f.HudIds==null || f.HeldAugments==null || f.HudBeforeFilter==null ||
                f.HudIds.Concat(f.HeldAugments).Concat(f.HudBeforeFilter).Concat(scene.Owned)
                    .Any(id=>id!=pick && !held.Contains(id));
        }

        private bool Battle(ScanFrame f,Scene scene,bool inFlight,out bool proof)
        {
            proof=false;
            if(f.CardLayout!=0 || f.CardText.Count!=0 || f.IconScores.Count!=0 || scene.Cards.Count!=0 ||
                Opposed(f,scene) || f.HeldItems==null || f.HudRaw<0 || f.HudRaw>64 ||
                f.Level<0 || f.Level>18)return false;
            switch(f.HudState)
            {
                case InventoryState.None: case InventoryState.Off: case InventoryState.Throttled:
                case InventoryState.NoHit: case InventoryState.Ambiguous: case InventoryState.Confirming:
                case InventoryState.AlreadyHeld:break;
                case InventoryState.Blank:if(!inFlight)return false;break;
                default:return false;
            }
            int rows=0;
            bool clock=false;
            foreach(var l in f.Lines)
            {
                string t=Key(l.Text);
                if(t.Length==0)continue;
                if(t.Contains("重随") || t.Contains("刷新") || t.Contains("重新随机") ||
                    t.Contains("选择强化") || t.Contains("选择海克斯") || t.Contains("强化符文") ||
                    t.Contains("选择一个海克斯") || t.Contains("REROLL") || t.Contains("正在选用") ||
                    t.Contains("CHOOSEANAUGMENT") || t.Contains("SELECTANAUGMENT"))return false;
                double x=l.X+.5*l.Width,y=l.Y+.5*l.Height;
                for(int i=0;i<ids.Length;i++)
                    if(Math.Abs(x-centers[i])<.102*height && Math.Abs(y-titles[i])<.024*height &&
                        l.Height>=.009*height && l.Height<=.055*height)return false;
                bool kda=Kda.IsMatch(t);
                if(kda && ++rows>1)return false;
                if(l.Height<.006*height || l.Height>.05*height || l.Width<.012*height || l.Width>.30*height)continue;
                if(l.X>=.58*width && l.Y<.16*height)
                {
                    if(kda)proof=true;
                    if(Clock.IsMatch(t))clock=true;
                }
                if(l.Y<.68*height)continue;
                if(t=="冷却时间" || t=="技能急速" || t=="攻击速度" ||
                    t=="COOLDOWN" || t=="ABILITYHASTE" || t=="ATTACKSPEED")proof=true;
                if(l.X>=.22*width && l.X<=.74*width)
                {
                    var m=Resource.Match(t);
                    if(m.Success)
                    {
                        int current=int.Parse(m.Groups[1].Value),limit=int.Parse(m.Groups[2].Value);
                        if(limit>=10 && current<=limit)proof=true;
                    }
                }
            }
            // A clear HUD label stands on its own. Scan all other lines before
            // accepting it: a later scoreboard row or panel veto still wins.
            proof=proof || f.Level>0 || (f.SelfHero>0 && f.SelfSource!=SelfEvidence.None) ||
                (f.HudScanned && f.HudChecked &&
                ((clock && f.HudRaw>0) || f.HeldItems.Any(id=>id>0) || f.HeldAugments.Length>0));
            return true;
        }

        // start is the monotonic scan-start time, not the OCR completion.
        // The serialized caller submits each verified foreground frame once.
        internal int Observe(ScanFrame f,Scene scene,int round,long start,long now,
            bool exactOffer,bool liveHud,int[] owned)
        {
            if(!Advance(now))return 0;
            bool inFlight=(Pending && start<=released) || phase==Phase.Press;
            if(start<0 || start>now || now-start>=FreshMs || start<=barrier ||
                start<=lastStart || start<finished || (exactOffer && liveHud) ||
                !Valid(f,scene,round,owned,inFlight))
            { Stop(now);return 0; }
            if(phase!=Phase.Idle && (this.round!=round || width!=f.Width || height!=f.Height ||
                !held.SequenceEqual(owned))) { Stop(now);return 0; }
            if(exactOffer)
            {
                if(!ClearRow(f,scene,owned)) { Stop(now);return 0; }
                bool same=phase!=Phase.Idle && SameRow(f,scene);
                if(RefreshPending)
                {
                    // A scan taken just after the reroll release can still show
                    // the old row during its exit transition. A changed, exact
                    // row is usable immediately. Unchanged IDs need a later read.
                    if(NeedsPoint || start<=refreshAt ||
                        (start-refreshAt<300 && ids.SequenceEqual(scene.Cards.Select(c=>c.Id))))
                    {
                        // Pre-release reads neither unlock nor extend the old row.
                        finished=now;
                        return 0;
                    }
                    long up=phase==Phase.Ready?sampled:-1;
                    Arm(f,scene,round,owned);
                    if(up>=0)phase=Phase.Ready;
                    sampled=up;
                    lastTime=finished=now;
                    lastStart=start;
                    return 0;
                }
                if(Pending && start<=released)
                {
                    if(!same)Stop(now);
                    else { finished=now;lastStart=start; }
                    return 0;
                }
                if(NeedsPoint && !same) { Stop(now);return 0; }
                if(!same || Pending)Arm(f,scene,round,owned);
                lastTime=finished=now;
                lastStart=start;
                return 0;
            }
            if((!Pending && !inFlight) || !Battle(f,scene,inFlight,out bool proof)) { Stop(now);return 0; }
            finished=now;
            // Neutral or in-flight frames never count, renew the offer or
            // move the original review deadline. A single fresh proof suffices.
            if(inFlight || !liveHud || !proof)return 0;
            int id=ids[slot];
            Stop(now);
            return id;
        }
    }
}
