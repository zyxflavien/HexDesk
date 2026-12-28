using System;
using System.Collections.Generic;
using System.Text;

namespace HexDesk
{
    // One instance per verified, foreground match. No OCR lines survive Observe.
    internal sealed class MatchOutcome
    {
        private int candidate, width, height;
        private long since;
        private Box previous;
        private bool waiting, clientVote;

        internal MatchOutcome() { }
        internal bool Pending => waiting;

        internal void Reset()
        {
            waiting = false;
            clientVote = false;
            candidate = width = height = 0;
            since = 0;
            previous = default(Box);
        }

        internal int Observe(ScanFrame frame, long now)
        {
            return Vote(frame,now,false);
        }

        internal int ObserveClient(ScanFrame f, long now)
        {
            return Vote(f,now,true);
        }

        private int Vote(ScanFrame frame,long now,bool client)
        {
            if (client != clientVote) Reset();
            Box title;
            bool strong;
            int result = Read(frame,client,out title,out strong);
            if (result == 0 || now < 0 || (candidate != 0 && now < since))
            {
                Reset();
                return 0;
            }
            if (strong)
            {
                Reset();
                return result;
            }

            // Default polling is 2500 ms plus OCR latency. Never carry a vote
            // over a blank, another layout, a different result or a long gap.
            if (candidate == result && width == frame.Width && height == frame.Height &&
                now - since <= 4000 && Math.Abs(previous.X - title.X) <= .028 * height &&
                Math.Abs(previous.Y - title.Y) <= .028 * height &&
                Math.Abs(previous.H - title.H) <= .25 * previous.H &&
                Math.Abs(previous.W - title.W) <= .25 * previous.W)
            {
                if (now - since < 100) return 0;
                waiting = false;
                since = now;
                return result;
            }
            width = frame.Width;
            height = frame.Height;
            previous = title;
            candidate = result;
            clientVote = client;
            waiting = true;
            since = now;
            return 0;
        }

        private struct Box
        {
            internal int L, T, W, H;
            internal double X => L + W * .5;
            internal double Y => T + H * .5;
            internal int Right => L + W;
            internal int Bottom => T + H;

            internal Box(OcrLine line)
            {
                L = line.X; T = line.Y; W = line.Width; H = line.Height;
            }

            internal void Extend(Box b)
            {
                W = b.Right - L;
                H = Math.Max(Bottom,b.Bottom) - Math.Min(T,b.T);
                T = Math.Min(T,b.T);
            }
        }

        private static readonly string[] OtherScenes = {
            "商店", "推荐装备", "所有装备", "全部物品", "可合成为", "装备方案",
            "选择英雄", "英雄选择", "选择你的英雄", "锁定英雄", "备战席", "选择皮肤",
            "强化符文", "海克斯强化", "选择强化", "选择海克斯", "选择你的强化", "选择你的海克斯",
            "选择一个强化", "选择一个海克斯", "重随", "重新随机",
            "刷新强化", "模拟卡面", "计分板", "记分板", "公告", "投降投票", "发起投降",
            "重新连接", "断开连接", "连接失败", "网络错误", "游戏已暂停", "确认退出", "确定要退出",
            "ITEMSHOP", "ALLITEMS", "RECOMMENDEDITEMS", "CHAMPIONSELECT", "CHOOSEANAUGMENT",
            "SELECTANAUGMENT", "CHOOSEYOURAUGMENT", "REROLL", "SCOREBOARD", "SURRENDERVOTE", "ANNOUNCEMENT",
            "RECONNECT", "CONNECTIONFAILED", "GAMEPAUSED", "CONFIRMEXIT",
            "重开", "重開", "重新开始对局", "对局取消", "比赛取消", "REMAKE", "REMADE", "GAMECANCELLED"
        };


        private static readonly string[] ClientBlocks = {
            "历史","生涯","战绩","比赛记录","对局记录","最近对局","近期对局","最近比赛",
            "对局详情","比赛详情","查看回放","下载回放","其他玩家","其他召唤师","玩家资料",
            "召唤师资料","搜索召唤师","召唤师搜索","个人资料","任务","成就进度",
            "荣誉","投票","点赞","表彰","认可队友","为队友","选择英雄","英雄选择","备战席","锁定英雄",
            "点击锁定","选择皮肤","正在选用","选择你的英雄","接受对局","寻找对局","正在匹配",
            "装备商店","道具商店","物品商店","选择强化","选择海克斯","重新随机","重随",
            "排队","队列","取消匹配","匹配成功","寻找比赛","组队大厅","组队房间","开始游戏","房间设置","准备就绪",
            "聊天","私聊","重开","重開","对局取消","比赛取消","重新开始对局","重新比赛","无效对局",
            "HISTORY","RECENTGAMES","RECENTMATCHES","PROFILE","MATCHDETAILS","GAMEDETAILS",
            "VIEWREPLAY","DOWNLOADREPLAY","OTHERPLAYER","SUMMONERSEARCH","MISSION","QUESTS","HONOR",
            "CHOOSEANAUGMENT","SELECTANAUGMENT","REROLL",
            "HONOUR","CHAMPIONSELECT","CHAMPSELECT","CHOOSEYOURCHAMPION","LOCKIN","FINDMATCH","FINDINGMATCH",
            "MATCHFOUND","ACCEPTMATCH","QUEUE","PARTYLOBBY","CHAT","REMAKE","REMADE","READYCHECK",
            "GAMECANCELLED","GAMECANCELED","MATCHCANCELLED","MATCHCANCELED"
        };

        // These are whole UI labels. Substrings such as victory points, a failed
        // mission, a player name, or a chat message are never positive evidence.
        private static readonly string[] Won = { "胜利","勝利","VICTORY" };
        private static readonly string[] Lost = { "失败","失敗","DEFEAT" };
        private static readonly string[] Continue = {
            "继续","繼續","继续游戏","繼續遊戲","退出游戏","退出遊戲","CONTINUE","EXITGAME"
        };
        private static readonly string[] Replay = { "再来一局","再來一局","PLAYAGAIN" };
        private static readonly string[] Back = { "返回大厅","返回大廳","RETURNTOLOBBY" };
        private static readonly string[] Summary = {
            "总结","總結","对局总结","赛后总结","游戏总结","对战总结","对局结算","比赛总结",
            "对局概览","概览","总览","SUMMARY","MATCHSUMMARY","GAMESUMMARY","POSTGAME","OVERVIEW"
        };
        private static readonly string[] Details = {
            "进阶数据","進階數據","高级数据","详细数据","进阶详情","高级详情","进阶统计","详细统计",
            "数据统计","高级统计","更多数据","ADVANCEDDETAILS","ADVANCEDSTATS","ADVANCEDSTATISTICS"
        };
        private static readonly string[] Board = {
            "计分板","记分板","計分板","記分板","SCOREBOARD","PROGRESSIONSCOREBOARD","进度计分板","进度记分板"
        };
        private static readonly string[] Progress = { "进度","進度","成长进度","PROGRESSION" };
        private static readonly string[][] Labels = { Won,Lost,Continue,Replay,Back,Summary,Details,Board,Progress };
        private const int Action=3, Again=4, Lobby=5, Recap=6, Data=7, Score=8, Growth=9;

        private static int Meaning(string key)
        {
            for(int i=0;i<Labels.Length;i++)
                if(Array.IndexOf(Labels[i],key)>=0)return i+1;
            return 0;
        }

        private static bool Prefix(string key)
        {
            if(key.Length==0 || key.Length>20)return false;
            foreach(var group in Labels)
                foreach(var word in group)
                    if(word.Length>key.Length && word.StartsWith(key,StringComparison.Ordinal))return true;
            return false;
        }

        private static bool Valid(ScanFrame f,OcrLine l)
        {
            return l!=null && l.Text!=null && l.Text.Length<=256 && l.X>=0 && l.Y>=0 &&
                l.Width>0 && l.Height>0 && l.Width<=f.Width-l.X && l.Height<=f.Height-l.Y;
        }

        private static string Key(string value)
        {
            var key=new StringBuilder(value.Length);
            foreach(char c in value)
            {
                if(char.IsWhiteSpace(c))continue;
                char ch=c>='\uFF01' && c<='\uFF5E' ? (char)(c-0xFEE0) : c;
                key.Append(char.ToUpperInvariant(ch));
            }
            return key.ToString();
        }

        private static bool Blocked(string key,Box a,ScanFrame f,bool client)
        {
            if(client)
            {
                if(key=="大厅" || key=="好友资料" || key=="匹配" || key=="好友对话" ||
                    key=="LOBBY" || key=="商店" || key=="ITEMSHOP" || key=="QUEST")return true;
                foreach(var word in ClientBlocks)if(key.Contains(word))return true;
                return false;
            }
            // Small peripheral HUD and chat lines cannot cancel a central
            // result. Real card/bench evidence is rejected separately.
            if(key=="重开" || key=="重開" || key=="REMAKE" || key=="REMADE")return true;
            if(a.H<.045*f.Height && (a.X<.22*f.Width || a.X>.78*f.Width || a.Y>.75*f.Height ||
                (a.Y<.10*f.Height && Math.Abs(a.X-f.Width*.5)>.22*f.Height) ||
                key.Contains(":") || key.StartsWith("[",StringComparison.Ordinal)))return false;
            if(key=="SHOP" || key=="投降" || key=="SURRENDER" || key=="重试" || key=="RETRY")return true;
            foreach(var word in OtherScenes)if(key.Contains(word))return true;
            return false;
        }

        private static bool Neighbour(Box a,Box b)
        {
            return Math.Abs(a.Y-b.Y)<=.45*Math.Max(a.H,b.H) &&
                Math.Max(a.L,b.L)-Math.Min(a.Right,b.Right)<=Math.Max(a.H,b.H);
        }

        // Join only successive aligned fragments. Do not skip a nearer word.
        // A merged title must still be isolated from speakers and suffixes.
        private static int Label(List<OcrLine> lines,string[] keys,int first,out Box a,out string key,out bool isolated)
        {
            a=new Box(lines[first]);
            key=keys[first];
            isolated=false;
            int value=Meaning(key);
            if(value==0 && !Prefix(key))return 0;
            List<int> parts=null;
            while(Prefix(key))
            {
                int next=-1;
                for(int j=0;j<lines.Count;j++)
                {
                    Box b=new Box(lines[j]);
                    if(b.L<a.Right-.07*a.H || b.L<=a.L || b.Right<=a.Right ||
                        Math.Abs(a.Y-b.Y)>.26*a.H || Math.Abs(a.H-b.H)>.36*a.H ||
                        !Neighbour(a,b) || keys[j].Length==0)continue;
                    if(next<0 || b.L<lines[next].X)next=j;
                }
                if(next<0)break;
                string joined=key+keys[next];
                int v=Meaning(joined);
                if(v==0 && !Prefix(joined))break;
                if(parts==null)parts=new List<int>();
                parts.Add(next);
                a.Extend(new Box(lines[next]));
                key=joined;value=v;
            }
            if(value==0)return 0;
            for(int j=0;j<lines.Count;j++)
                if(j!=first && (parts==null || !parts.Contains(j)) && Neighbour(a,new Box(lines[j])))return value;
            isolated=true;
            return value;
        }

        private static bool Aspect(Box a,string key)
        {
            bool english=key=="VICTORY" || key=="DEFEAT";
            return a.W>=(english?2.3:1.10)*a.H && a.W<=(english?11.5:5.2)*a.H;
        }

        private static bool SameTitle(Box a,Box b)
        {
            return Math.Abs(a.X-b.X)<=.45*Math.Max(a.H,b.H) &&
                Math.Abs(a.Y-b.Y)<=.42*Math.Max(a.H,b.H) &&
                Math.Min(a.H,b.H)>=.42*Math.Max(a.H,b.H) &&
                Math.Min(a.W,b.W)>=.44*Math.Max(a.W,b.W);
        }

        private static bool Banner(Box a,string key,double mid,double h)
        {
            return Math.Abs(a.X-mid)<=.125*h && a.Y>=.24*h && a.Y<=.635*h &&
                a.H>=.031*h && a.H<=.225*h && a.W<=1.28*h && Aspect(a,key);
        }

        // A crop can repair a missed glyph, never crop a result word out of a
        // longer sentence. Any opposite reading across either source vetoes it.
        private static bool CropClear(ScanFrame f,string[] keys,Box a)
        {
            for(int i=0;i<keys.Length;i++)
            {
                Box b=new Box(f.Lines[i]);
                if(!Neighbour(a,b))continue;
                if(b.L<a.L-.38*a.H || b.Right>a.Right+.38*a.H)return false;
                string text=keys[i];
                if(Meaning(text)!=0)continue;
                if(text.Length>7 || text.Contains(":") || text.Contains("[") ||
                    text.Contains("胜利") || text.Contains("失败") ||
                    text.Contains("勝利") || text.Contains("失敗") ||
                    text.Contains("VICTORY") || text.Contains("DEFEAT"))return false;
            }
            return true;
        }

        private static int Read(ScanFrame f,bool client,out Box title,out bool strong)
        {
            title=default(Box);
            strong=false;
            if(f==null || !string.IsNullOrEmpty(f.Error) ||
                f.Height<320 || f.Height>32768 || f.Width<f.Height || f.Width>32768 ||
                f.Lines==null || f.Lines.Count>1024 || f.OutcomeText.Count>16 ||
                (f.Lines.Count==0 && f.OutcomeText.Count==0) ||
                f.CardLayout!=0 || f.CardText==null || f.CardText.Count!=0 ||
                f.IconScores==null || f.IconScores.Count!=0 || f.SkinText.Count!=0 ||
                f.Bench==null || f.Bench.Count!=0 || Array.Exists(f.BenchSlots,id=>id!=0))return 0;

            var lines=f.Lines;
            var keys=new string[lines.Count];
            for(int i=0;i<lines.Count;i++)
            {
                var l=lines[i];
                if(!Valid(f,l))return 0;
                keys[i]=Key(l.Text);
                if(Blocked(keys[i],new Box(l),f,client))return 0;
            }
            if(client)return ReadClient(f,keys,out title,out strong);

            double h=f.Height,mid=f.Width*.5;
            Box button=default(Box);
            int seen=0,result=0;
            for(int i=0;i<lines.Count;i++)
            {
                Box a;string key;bool isolated;
                int value=Label(lines,keys,i,out a,out key,out isolated);
                if(value==0 || value>Lobby)continue;
                if(value>=Action)
                {
                    if(isolated && Math.Abs(a.X-mid)<=.12*h && a.Y>=.50*h && a.Y<=.94*h &&
                        a.H>=.009*h && a.H<=.068*h && a.W>=1.05*a.H && a.W<=.48*h)
                    {
                        if(button.H!=0)return 0;
                        button=a;
                    }
                    continue;
                }
                if(a.H<.031*h && (a.X<.22*f.Width || a.X>.78*f.Width || a.Y>.75*h || a.Y<.10*h ||
                    (a.X<.40*f.Width && a.Y>.58*h)))continue;
                seen|=value;
                if(seen==3)return 0;
                if(!Banner(a,key,mid,h))continue;
                if(!isolated || result!=0)return 0;
                result=value;title=a;
            }
            foreach(var l in f.OutcomeText)
            {
                if(!Valid(f,l))return 0;
                string key=Key(l.Text);
                int value=Meaning(key);
                if(value!=1 && value!=2)return 0;
                seen|=value;
                if(seen==3)return 0;
                Box a=new Box(l);
                if(!Banner(a,key,mid,h))continue;
                if(result!=0 && !SameTitle(title,a))return 0;
                if(result==0 && !CropClear(f,keys,a))return 0;
                if(result==0)title=a;
                result=value;
            }
            if(result==0)return 0;
            strong=button.H>0 && button.H<=.87*title.H &&
                Math.Abs(button.X-title.X)<=.14*h && button.Y-title.Y>=.085*h &&
                button.Y-title.Y<=.57*h && button.T>title.Bottom;
            if(!strong && (title.H<.046*h || Math.Abs(title.X-mid)>.08*h ||
                title.Y<.285*h || title.Y>.58*h))return 0;
            return result;
        }

        private static int ReadClient(ScanFrame f,string[] keys,out Box title,out bool strong)
        {
            title=default(Box);
            strong=false;
            if(f.OutcomeText.Count!=0)return 0;
            double w=f.Width,h=f.Height;
            int result=0,seen=0;
            bool recap=false,details=false,score=false,growth=false;
            int action=0;
            Box button=default(Box);
            for(int i=0;i<keys.Length;i++)
            {
                Box a;string key;bool isolated;
                int value=Label(f.Lines,keys,i,out a,out key,out isolated);
                if(value==0)continue;
                if(value<=2)
                {
                    seen|=value;
                    if(seen==3 || result!=0)return 0;
                    // Post-game headings may be small and left-aligned above
                    // the tabs. Never read a score table row or social sidebar.
                    if(!isolated || a.X<.025*w || a.X>.68*w || a.Y<.015*h || a.Y>.34*h ||
                        a.H<.015*h || a.H>.16*h || (a.H<.023*h && a.Y>.16*h) ||
                        !Aspect(a,key))return 0;
                    title=a;result=value;
                    continue;
                }
                if(value==Action)return 0;
                if(a.H<.011*h || a.H>.068*h || a.W<a.H || a.W>.47*w)continue;
                if(value==Again || value==Lobby)
                {
                    if(!isolated || a.X<.22*w || a.X>.69*w || a.Y<.66*h || a.Y>.985*h ||
                        a.W<1.8*a.H || action!=0)return 0;
                    action=value;button=a;
                    continue;
                }
                if(!isolated || a.X<.025*w || a.X>.839*w || a.Y<.012*h || a.Y>.57*h)continue;
                if(value==Recap)recap=true;
                if(value==Data)details=true;
                if(value==Score)score=true;
                if(value==Growth)growth=true;
            }
            if(result==0 || action==0 || button.Y-title.Y<.38*h)return 0;
            // Do not infer the result from a replay CTA or a heading alone.
            // A plain lobby return needs two distinct summary controls and a
            // second stable frame. It can otherwise be a generic exit dialog.
            if(action==Again && (recap || details || (score && growth)))strong=true;
            else if(action==Again ? !score : !(details && (recap || score)))return 0;
            return result;
        }
    }
}
