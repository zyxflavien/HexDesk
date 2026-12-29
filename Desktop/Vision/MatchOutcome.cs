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

        // A receipt is owned by the caller. Never return an outcome here:
        // 0 wait without votes, 1 leave, 2 run ObserveClient on this same frame.
        internal static int ClientPhase(ScanFrame f)
        {
            Box title;
            bool strong,left;
            int result=Read(f,true,out title,out strong,out left);
            return left?1:result!=0?2:0;
        }

        private int Vote(ScanFrame frame,long now,bool client)
        {
            if (client != clientVote) Reset();
            Box title;
            bool strong,left;
            int result = Read(frame,client,out title,out strong,out left);
            if (result == 0 || now < 0 || (candidate != 0 && now < since))
            {
                Reset();
                return 0;
            }
            if(client && waiting && candidate!=result && now-since<=4000)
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

        // A persistent navigation tab is not evidence that the player used it.
        // Only positive evidence of a different match/surface ends the receipt.
        private static readonly string[] ExitPhrases = {
            "历史战绩","历史记录","对局历史","历史对局","对战历史","比赛历史","战绩查询","我的战绩",
            "战绩详情","比赛记录","对局记录","对战记录","最近对局","近期对局","最近比赛",
            "比赛详情","对局详情","查看回放","观看回放","下载回放","录像回放","观战模式",
            "正在观战","观战中","观战视角","正在旁观","旁观模式","旁观者","观战者","正在回放",
            "正在观看回放","观看比赛","重开对局","重新开始对局","重新开始比赛","对局取消","比赛取消","对局已取消",
            "比赛已取消","无效对局","对局重开","重新连接","选择你的英雄","正在进入游戏",
            "选择你的皮肤","英雄选择","正在排队","正在匹配","进入队列","匹配成功","接受对局",
            "歷史戰績","對戰紀錄","對戰記錄","對戰歷史","對局紀錄","最近對戰","觀看重播","下載重播",
            "觀戰模式","正在觀戰","觀戰者","旁觀模式","旁觀者","重新連線","重新開始對局",
            "無效對局","對局已取消","選擇英雄","英雄選擇","找到對戰",
            "MATCHHISTORY","GAMEHISTORY","RECENTGAMES","RECENTMATCHES","GAMEDETAILS","MATCHDETAILS",
            "VIEWREPLAY","WATCHREPLAY","WATCHINGREPLAY","DOWNLOADREPLAY","SPECTATING","SPECTATORMODE",
            "SPECTATEMODE","SPECTATORVIEW","SPECTATEGAME","MATCHREMAKE","REMAKEGAME","/REMAKE",
            "GAMECANCELLED","GAMECANCELED","MATCHCANCELLED","MATCHCANCELED","MATCHREMADE",
            "CHAMPIONSELECT","CHAMPSELECT","CHOOSEYOURCHAMPION","MATCHFOUND","ACCEPTMATCH",
            "FINDINGMATCH","FINDINGAMATCH","QUEUEPOPPED","READYCHECK"
        };
        private static readonly HashSet<string> ExitLabels=new HashSet<string>(StringComparer.Ordinal){
            "旁观","旁觀","观战","观赛","觀戰","觀賽","回放","重播","战绩","历史","戰績","歷史","重开","重開",
            "大廳","大厅","组队大厅","组队房间","房间设置","准备就绪","排队中","取消匹配",
            "寻找对局","寻找比赛","选择英雄","锁定英雄","选择皮肤","更换皮肤","选择强化",
            "备战席","英雄禁用","禁用英雄","玩家资料","搜索召唤师","召唤师资料","召唤师搜索",
            "重新比赛","LOBBY","PARTYLOBBY","HISTORY","SPECTATE","SPECTATOR","REPLAY","PLAYBACK",
            "RECONNECT","REMAKE","REMADE","FINDMATCH","FINDAMATCH","INQUEUE","LOCKIN",
            "SELECTCHAMPION","SELECTSKIN","SUMMONERSEARCH","OTHERPLAYER"
        };
        private static readonly HashSet<string> ExitStarts=Starts();
        private static HashSet<string> Starts()
        {
            var set=new HashSet<string>(StringComparer.Ordinal);
            foreach(var text in ExitPhrases)for(int n=1;n<text.Length;n++)set.Add(text.Substring(0,n));
            foreach(var text in ExitLabels)for(int n=1;n<text.Length;n++)set.Add(text.Substring(0,n));
            return set;
        }
        private static bool Leaves(string key)
        {
            if(ExitLabels.Contains(key))return true;
            foreach(var phrase in ExitPhrases)
                if(key.Length>=phrase.Length && key.IndexOf(phrase,StringComparison.Ordinal)>=0)return true;
            return false;
        }
        private static bool Edge(Box a,ScanFrame f)
        {
            return a.H<=.033*f.Height && (a.L>=.84*f.Width ||
                a.Right<=.22*f.Width && a.T>=.70*f.Height);
        }
        private static bool Navigation(string k,Box a,ScanFrame f)
        {
            if(k!="生涯" && k!="个人资料" && k!="PROFILE" && k!="商店" &&
                k!="开始游戏" && k!="任务" && k!="MISSIONS")return false;
            return a.Bottom<=.115*f.Height && a.H<=.034*f.Height;
        }
        private static bool Sidebar(string k,Box a,ScanFrame f)
        {
            if(!Edge(a,f))return false;
            return k.Contains("聊天") || k.Contains("私聊") || k.Contains("好友") ||
                k.Contains("榮譽") || k.Contains("任務") || k.Contains("點讚") ||
                k.Contains("任务") || k.Contains("成就进度") || k.Contains("荣誉") || k.Contains("点赞") ||
                k.Contains("表彰") || k.Contains("认可队友") || k.Contains("投票") ||
                k.Contains("CHAT") || k.Contains("HONOR") || k.Contains("HONOUR") ||
                k.Contains("MISSION") || k.Contains("QUEST") || k.Contains(":") ||
                k.StartsWith("[",StringComparison.Ordinal);
        }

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
            "对局概览","概览","总览","SUMMARY","MATCHSUMMARY","GAMESUMMARY","POSTGAME","OVERVIEW",
            "赛后概览","对战概览","游戏概览","比赛概览","對戰總結","比賽總結","對局總結","賽後總結",
            "POSTGAMESUMMARY","POSTGAMEOVERVIEW","MATCHOVERVIEW","GAMEOVERVIEW"
        };
        private static readonly string[] Details = {
            "进阶数据","進階數據","高级数据","详细数据","进阶详情","高级详情","进阶统计","详细统计",
            "数据统计","高级统计","更多数据","ADVANCEDDETAILS","ADVANCEDSTATS","ADVANCEDSTATISTICS",
            "进阶统计数据","详细统计数据","查看进阶数据","查看高级详情","進階統計","詳細數據","進階詳情","進階統計數據",
            "ADVANCEDDATA","DETAILEDSTATS","DETAILEDSTATISTICS","SHOWADVANCEDDETAILS","VIEWADVANCEDDETAILS"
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
            if(key=="重开" || key=="重開" || key=="REMAKE" || key=="REMADE" ||
                key=="旁观" || key=="观战" || key=="回放" || key=="SPECTATE" || key=="REPLAY" ||
                key.Contains("观战模式") || key.Contains("旁观模式") || key.Contains("历史战绩") ||
                key.Contains("SPECTATING") || key.Contains("SPECTATORMODE") || key.Contains("MATCHHISTORY"))return true;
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

        // A split "RETURN TO LOBBY" button is not a lobby heading.
        private static bool InsideReturn(ScanFrame f,string[] keys,Box word)
        {
            for(int i=0;i<keys.Length;i++)
            {
                if(!Prefix(keys[i]))continue;
                Box a;string k;bool isolated;
                if(Label(f.Lines,keys,i,out a,out k,out isolated)==Lobby && isolated &&
                    a.L<=word.L && a.Right>=word.Right && a.T<=word.T && a.Bottom>=word.Bottom &&
                    a.Y>=.66*f.Height && a.Y<=.985*f.Height)return true;
            }
            return false;
        }

        // A single small sidebar label can persist through honor/transition.
        // It vetoes this frame. A return button belongs to the summary itself.
        private static bool LobbyExit(ScanFrame f,string[] keys,Box a,ref int sidebarLabels)
        {
            if(InsideReturn(f,keys,a))return false;
            if(!Edge(a,f) || a.W>.12*f.Width || ++sidebarLabels>1)return true;
            foreach(var line in f.Lines)
            {
                var b=new Box(line);
                if(b.L>=a.L && b.Right<=a.Right && b.T>=a.T && b.Bottom<=a.Bottom)continue;
                if(Neighbour(a,b))return true;
            }
            return false;
        }

        private static bool SplitExit(ScanFrame f,string[] keys,int i,Box a,ref int sidebarLabels)
        {
            string start=keys[i];
            // Fragments must be on the same baseline. Do not join remote
            // navigation controls, reverse order, or skip intervening words.
            for(int step=0;step<4 && ExitStarts.Contains(start);step++)
            {
                int next=-1;
                for(int j=0;j<keys.Length;j++)
                {
                    if(keys[j].Length==0)continue;
                    var b=new Box(f.Lines[j]);
                    if(b.L<a.Right-.07*a.H || b.L<=a.L || b.Right<=a.Right ||
                        Math.Abs(a.Y-b.Y)>.26*a.H || Math.Abs(a.H-b.H)>.36*a.H ||
                        !Neighbour(a,b))continue;
                    if(next<0 || b.L<f.Lines[next].X)next=j;
                }
                if(next<0)return false;
                start+=keys[next];
                a.Extend(new Box(f.Lines[next]));
                if(start=="大厅" || start=="大廳" || start=="LOBBY")return LobbyExit(f,keys,a,ref sidebarLabels);
                if(Leaves(start))return true;
            }
            return false;
        }
        private static bool ClientAllowed(ScanFrame f,string[] keys,out bool left,out bool noise)
        {
            left=noise=false;
            bool blocked=false;
            int sidebarLabels=0;
            for(int i=0;i<keys.Length;i++)
            {
                var a=new Box(f.Lines[i]);string k=keys[i];
                if(k.Length==0)continue;
                if(k=="LOBBY" || k=="大厅" || k=="大廳")
                {
                    if(LobbyExit(f,keys,a,ref sidebarLabels)){left=true;return false;}
                    continue;
                }
                if(Leaves(k) || SplitExit(f,keys,i,a,ref sidebarLabels))
                {
                    // A chat quote or friend's status is neither an exit event nor a usable vote.
                    if(Edge(a,f) && (k.Contains(":") || k.StartsWith("[",StringComparison.Ordinal) ||
                        k.StartsWith("好友",StringComparison.Ordinal) || k.StartsWith("FRIEND",StringComparison.Ordinal)))
                    {blocked=true;continue;}
                    left=true;
                    return false;
                }
                if(k.Contains("历史") || k.Contains("战绩") || k.Contains("歷史") || k.Contains("戰績") ||
                    k.Contains("觀戰") || k.Contains("旁觀") || k.Contains("重开") ||
                    k.Contains("重開") || k.Contains("观战") || k.Contains("旁观") ||
                    k.Contains("回放") || k.Contains("重播") || k.Contains("HISTORY") ||
                    k.Contains("REMAKE") || k.Contains("REMADE") || k.Contains("SPECTAT") ||
                    k.Contains("REPLAY")){blocked=true;continue;}
                if(Navigation(k,a,f) || Sidebar(k,a,f))
                {
                    noise=true;
                    continue;
                }
                if(k=="开始游戏" || k=="个人资料" || k=="生涯" || k=="PROFILE")
                {
                    // Weak navigation without an active page is a veto for
                    // this frame, not proof the player left the result flow.
                    if(a.Y>=.12*f.Height && a.H>=.035*f.Height){left=true;return false;}
                    blocked=true;
                }
                if(k.Contains("榮譽") || k.Contains("任務") || k.Contains("點讚") || Blocked(k,a,f,true))blocked=true;
            }
            if(sidebarLabels!=0)
            {
                // Preserve the hard conflict on an otherwise usable summary.
                // This probe can only close the receipt, never yield a vote.
                left=ReadClient(f,keys,noise,out _,out _)!=0;
                return false;
            }
            return !blocked;
        }

        private static int Read(ScanFrame f,bool client,out Box title,out bool strong,out bool left)
        {
            title=default(Box);
            strong=left=false;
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
                if(!client && Blocked(keys[i],new Box(l),f,false))return 0;
            }
            if(client)
            {
                bool noise;
                if(!ClientAllowed(f,keys,out left,out noise))return 0;
                return ReadClient(f,keys,noise,out title,out strong);
            }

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

        private static int ReadClient(ScanFrame f,string[] keys,bool noise,out Box title,out bool strong)
        {
            title=default(Box);
            strong=false;
            if(f.OutcomeText.Count!=0)return 0;
            double w=f.Width,h=f.Height;
            int result=0,seen=0;
            bool recap=false,details=false,score=false,growth=false,compact=false;
            Box board=default(Box),progress=default(Box);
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
                        a.H<.0125*h || a.H>.16*h || (a.H<.023*h && a.Y>.16*h) ||
                        !Aspect(a,key))return 0;
                    if(a.H<.015*h)
                    {
                        if(a.X>.30*w || a.Y>.125*h)return 0;
                        compact=true;
                    }
                    title=a;result=value;
                    continue;
                }
                if(value==Action && key!="继续" && key!="繼續" && key!="CONTINUE")return 0;
                if(a.H<.011*h || a.H>.068*h || a.W<a.H || a.W>.47*w)
                {
                    if(value<=Lobby)return 0;
                    continue;
                }
                if(value==Again || value==Lobby || value==Action)
                {
                    if(!isolated || a.X<.22*w || a.X>.69*w || a.Y<.66*h || a.Y>.985*h ||
                        a.W<1.8*a.H || action!=0)return 0;
                    action=value;button=a;
                    continue;
                }
                if(!isolated || a.X<.025*w || a.X>.839*w || a.Y<.012*h || a.Y>.57*h)continue;
                if(value==Recap)recap=true;
                if(value==Data)details=true;
                if(value==Score){score=true;board=a;}
                if(value==Growth){growth=true;progress=a;}
            }
            if(result==0 || action==0 || button.Y-title.Y<.38*h)return 0;
            // Do not infer the result from a replay CTA or a heading alone.
            // A plain lobby return needs two distinct summary controls and a
            // second stable frame. It can otherwise be a generic exit dialog.
            bool tabs=score && growth && Math.Abs(board.Y-progress.Y)<=.06*h &&
                Math.Abs(board.X-progress.X)>.055*w;
            bool multiple=details && (recap || score) || tabs;
            if(compact && !multiple)return 0;
            if(action==Action)
            {
                // A continue button by itself also occurs on rewards and
                // honor pages. Require the complete client tab strip twice.
                if(title.X>.35*w || title.Y>.16*h || !tabs || !(details || recap) ||
                    button.Y<.78*h || button.X>.63*w)return 0;
            }
            else if(action==Again && (recap || details || tabs))strong=!compact && (!noise || multiple);
            else if(action==Again ? !score : !(details && (recap || score)))return 0;
            return result;
        }
    }
}
