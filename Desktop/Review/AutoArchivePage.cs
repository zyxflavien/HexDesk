using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    internal sealed class AutoArchivePage : UserControl
    {
        internal event Action<string> OutcomeEdited;
        readonly Rows list;
        readonly Detail detail;
        readonly Button refresh,remove,edit,undo;
        readonly Button[] outcomes=new Button[3];
        readonly AutoArchiveEdit editor;
        AutoArchive.Index index=new AutoArchive.Index();
        AutoRecord current,former;
        int undoMask;
        string confirming,notice;
        int pickId,pickRound;
        string pickKey;
        bool Asking => confirming!=null || pickKey!=null;
        bool pending,loaded;
        CancellationTokenSource reading;

        internal AutoArchivePage()
        {
            AutoScaleMode=AutoScaleMode.None;
            DoubleBuffered=ResizeRedraw=true;
            BackColor=Night;
            ForeColor=Ink.Text;
            list=Add(this,new Rows(65){AccessibleName="对局列表",EmptyText="正在读取…"});
            list.Draw=DrawGame;
            list.Choose=(i,x)=>{if(i>=0 && i<index.Games.Count)SelectGame(index.Games[i]);};
            detail=Add(this,new Detail());
            detail.Request=PreviewPick;
            refresh=Btn(this,"刷新",RefreshOrConfirm);
            remove=Btn(this,"删除本局",AskOrCancel);
            edit=Btn(this,"编辑本局",BeginEdit);
            undo=Btn(this,"撤销修改",Undo);
            outcomes[1]=Btn(this,"胜",()=>MarkResult(1));
            outcomes[2]=Btn(this,"负",()=>MarkResult(2));
            outcomes[0]=Btn(this,"未确认",()=>MarkResult(0));
            editor=Add(this,new AutoArchiveEdit(SaveEdit,CancelEdit){Visible=false});
            editor.BringToFront();
            ControlsState();
            Arrange();
        }
        internal void Arrange()
        {
            if(editor==null)return;
            int w=Width,top=D(52),height=Math.Max(1,Height-top-D(37));
            int split=Math.Min(D(284),Math.Max(D(208),w*27/100));
            int gap=D(12);
            PlaceActions();
            edit.SetBounds(w-D(106),D(7),D(106),D(34));
            undo.SetBounds(w-D(187),Height-D(32),D(89),D(30));
            outcomes[0].SetBounds(w-D(203),D(7),D(79),D(34));
            outcomes[2].SetBounds(w-D(258),D(7),D(53),D(34));
            outcomes[1].SetBounds(w-D(313),D(7),D(53),D(34));
            foreach(var b in outcomes)b.Font=Face(14,true);
            edit.Font=undo.Font=Face(14,true);
            editor.Bounds=ClientRectangle;
            editor.Arrange();
            remove.Font=refresh.Font=Face(14,true);
            int rows=Math.Max(1,height/D(61));
            list.HeightPerRow=Math.Max(1,height/rows);
            list.SetBounds(0,top,split,list.HeightPerRow*rows);
            list.RefreshRows(index.Games.Count,false);
            detail.SetBounds(split+gap,top,Math.Max(1,w-split-gap),height);
            detail.Arrange(false);
            Invalidate(true);
        }
        void PlaceActions()
        {
            if(Asking)
            {
                refresh.SetBounds(Width-D(190),D(7),D(103),D(34));
                remove.SetBounds(Width-D(80),D(7),D(80),D(34));
            }
            else
            {
                refresh.SetBounds(D(225),D(7),D(65),D(34));
                remove.SetBounds(Width-D(91),Height-D(32),D(91),D(30));
            }
        }
        protected override void OnResize(EventArgs e){base.OnResize(e);Arrange();}
        protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);Reload();}
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if(!Visible)Stop();else if(reading==null)Reload();
        }
        protected override void OnHandleDestroyed(EventArgs e){Stop();base.OnHandleDestroyed(e);}
        void Stop()
        {
            confirming=pickKey=null;
            if(reading!=null){reading.Cancel();reading=null;}
        }
        internal void Reload()
        {
            if(IsDisposed || Disposing || editor==null || editor.Editing)return;
            confirming=pickKey=null;
            pending=true;
            BeginRead();
        }
        void BeginRead()
        {
            if(!pending || reading!=null || !IsHandleCreated || !Visible || IsDisposed || Disposing)return;
            pending=false;
            var request=reading=new CancellationTokenSource();
            var token=request.Token;
            ControlsState();
            Task.Run(()=>{
                AutoArchive.Index result;
                try {result=AutoArchive.ReadIndex(token);}
                catch(OperationCanceledException){request.Dispose();return;}
                catch(Exception){result=new AutoArchive.Index{Failed=true};}
                try {BeginInvoke((Action)(()=>{
                    request.Dispose();
                    if(reading!=request || token.IsCancellationRequested || IsDisposed || Disposing)return;
                    reading=null;
                    if(pending){BeginRead();return;}
                    ShowIndex(result);
                }));}
                catch(InvalidOperationException){request.Dispose();}
            });
        }
        void ShowIndex(AutoArchive.Index result)
        {
            var keep=current==null || current==index.Games.FirstOrDefault()?null:
                result.Games.FirstOrDefault(g=>g.Key==current.Key);
            loaded=true;
            index=result;
            list.EmptyText=index.Failed?"暂时无法读取":"还没有对局";
            list.RefreshRows(index.Games.Count,keep==null);
            SelectGame(keep??index.Games.FirstOrDefault());
        }
        static string HeroName(int id)
        {
            if(id==0)return "英雄未确认";
            var hero=Book.Heroes.Find(h=>h.Id==id);
            return hero==null?"未知英雄 #"+id:hero.Name;
        }
        static string When(AutoRecord game,string format)
            =>new DateTime(game.StartUtc,DateTimeKind.Utc).ToLocalTime().ToString(format);
        static string ResultText(AutoRecord game)
            =>(game.Outcome==1?"胜利":game.Outcome==2?"失败":"未确认")+
                ((game.Manual&AutoArchive.Result)!=0?" · 手动":game.Outcome==0?"":" · 自动");
        static Color Tone(AutoRecord game)=>game.Outcome==1?Mint:game.Outcome==2?Alert:Gold;
        void DrawGame(Graphics g,int position,Rectangle r,bool hot)
        {
            var game=index.Games[position];
            bool active=current==game;
            if(active || hot)Fill(g,active?Selected:Hot,r);
            if(active)Fill(g,Mint,new Rectangle(0,r.Top,D(4),r.Height));
            int x=D(15),y=r.Top+(r.Height-D(47))/2;
            if(r.Width>=D(213) && Book.Portrait(game.Hero)!=null)
            {
                Avatar(g,game.Hero,new Rectangle(x,y+D(5),D(36),D(36)));
                x+=D(44);
            }
            int width=r.Width-x-D(12);
            Write(g,HeroName(game.Hero),new Rectangle(x,y,width-D(57),D(24)),active?Mint:Ink.Text,15,true);
            Write(g,When(game,"HH:mm"),new Rectangle(x,y,width,D(24)),active?Mint:Soft,14,false,true);
            Write(g,ResultText(game),new Rectangle(x,y+D(24),width-D(46),D(22)),Tone(game),13,true);
            Write(g,When(game,"MM-dd"),new Rectangle(x,y+D(24),width,D(22)),Soft,13,false,true);
        }
        void SelectGame(AutoRecord game)
        {
            if(current!=game)former=null;
            current=game;
            notice=confirming=pickKey=null;
            list.Invalidate();
            detail.ShowRecord(game,index.Failed?"复盘目录不可用，请稍后刷新":
                index.Enabled?"对局开始后，自动记录会显示在这里":"自动记录已关闭，可在设置中开启");
            ControlsState();
        }
        void ControlsState()
        {
            bool confirm=Asking;
            PlaceActions();
            detail.Preview(pickKey==null?0:pickId,pickRound);
            undo.Visible=former!=null && !confirm;
            edit.Visible=!confirm && current!=null;
            edit.BackColor=Selected;edit.ForeColor=Mint;
            edit.Enabled=undo.Enabled=current!=null && reading==null;
            for(int i=0;i<3;i++)
            {
                var b=outcomes[i];
                b.Visible=edit.Visible;
                b.Enabled=edit.Enabled;
                b.ForeColor=i==1?Mint:i==2?Alert:Gold;
                b.BackColor=current!=null && current.Outcome==i?
                    (i==1?Selected:i==2?C(0x482933):C(0x403427)):Ink.Panel;
            }
            remove.Enabled=current!=null && reading==null;
            refresh.Enabled=reading==null;
            remove.Text=confirm?"取消":"删除本局";
            remove.Visible=current!=null;
            remove.ForeColor=confirm?Ink.Text:Soft;
            remove.BackColor=confirm?Ink.Panel:Night;
            refresh.Text=pickKey!=null?"确认补记":confirm?"确认删除":reading!=null?"读取中":"刷新";
            refresh.ForeColor=confirming!=null?Alert:Mint;
            refresh.BackColor=pickKey!=null?Selected:Ink.Panel;
            Invalidate();
        }
        void BeginEdit()
        {
            if(current==null || reading!=null || Asking)return;
            foreach(Control c in Controls)if(c!=editor)c.Visible=false;
            editor.Open(current);
        }
        void CancelEdit()
        {
            editor.CloseEditor();
            list.Visible=detail.Visible=refresh.Visible=remove.Visible=true;
            ControlsState();
        }
        void MarkResult(int result)
        {
            if(current==null || reading!=null || Asking)return;
            var changed=AutoArchive.Copy(current);
            changed.Outcome=result;
            SaveChange(changed,AutoArchive.Result,false);
        }
        void SaveEdit(AutoRecord change)
        {
            if(current==null || change.Key!=current.Key)return;
            int mask=AutoArchive.Changes(current,change);
            if(mask!=0)SaveChange(change,mask,false);
        }
        void Undo()
        {
            if(former!=null && current!=null && !Asking)SaveChange(former,undoMask,true);
        }
        // Only a deliberate confirmation can add a candidate to a missing
        // round. An existing unplaced card may be assigned, never duplicated.
        static bool CanPick(AutoRecord g,int n,int id)
        {
            if(g==null || n<0 || n>4 || !g.Candidates[n].Contains(id) ||
                n>0 && g.PickRounds.Contains(n) || !Book.Augments.Exists(a=>a.Id==id))return false;
            int existing=Array.IndexOf(g.Picks,id);
            return existing<0?g.Picks.Length<Book.MaxOwned:
                n>0 && g.PickRounds[existing]==0 && g.Picks.Count(x=>x==id)==1;
        }
        void PreviewPick(int n,int id)
        {
            if(reading!=null || editor.Editing || confirming!=null || !CanPick(current,n,id))return;
            pickKey=current.Key;pickRound=n;pickId=id;
            notice="只更改本局复盘。确认后，本局已选海克斯以手动记录为准。";
            ControlsState();
        }
        void ConfirmPick()
        {
            string key=pickKey;
            pickKey=notice=null;
            ControlsState();
            if(current==null || key!=current.Key || !CanPick(current,pickRound,pickId))return;
            var live=AutoArchive.Load(key);
            if(!CanPick(live,pickRound,pickId) || live.StartUtc!=current.StartUtc)
            {
                notice="这局记录已变化或无法读取，请刷新后再核对。";Invalidate();return;
            }
            var next=AutoArchive.Copy(current);
            int old=Array.IndexOf(next.Picks,pickId);
            if(old>=0)next.PickRounds[old]=pickRound;
            else
            {
                int at=pickRound==0?-1:Array.FindIndex(next.PickRounds,n=>n>pickRound);
                if(at<0)at=next.Picks.Length;
                var ids=next.Picks.ToList();var rounds=next.PickRounds.ToList();
                ids.Insert(at,pickId);rounds.Insert(at,pickRound);
                next.Picks=ids.ToArray();next.PickRounds=rounds.ToArray();
            }
            SaveChange(next,AutoArchive.Cards,false);
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(keyData==Keys.Escape && Asking){AskOrCancel();return true;}
            return base.ProcessCmdKey(ref msg,keyData);
        }
        void SaveChange(AutoRecord change,int mask,bool reverting)
        {
            AutoRecord saved;
            bool ok=reverting?AutoArchive.Undo(current,change,mask,out saved):
                AutoArchive.Edit(current,change,mask,out saved);
            if(!ok)
            {
                notice=editor.Editing?"保存失败，草稿已保留。可重试，或取消后刷新并核对最新记录。":
                    "保存失败，记录可能已更新。请刷新后重新核对。";
                if(editor.Editing)editor.Warn(notice);
                Invalidate();return;
            }
            if((mask&AutoArchive.Result)!=0)OutcomeEdited?.Invoke(saved.Key);
            if(editor.Editing)CancelEdit();
            var old=current;
            index.Games[index.Games.IndexOf(current)]=saved;
            SelectGame(saved);
            if(!reverting){former=old;undoMask=mask;}
            notice=reverting?"已撤销上次修改。":mask==AutoArchive.Result && saved.Outcome==0?
                "本局已标记为未确认，自动记录不会改写此标记。":"已保存到本局复盘。自动记录会保留手动修改。";
            ControlsState();
        }
        void AskOrCancel()
        {
            if(current==null || reading!=null)return;
            notice=null;
            if(pickKey!=null)pickKey=null;
            else confirming=confirming==null?current.Key:null;
            ControlsState();
        }
        void RefreshOrConfirm()
        {
            if(pickKey!=null){ConfirmPick();return;}
            if(confirming==null){Reload();return;}
            string key=confirming;
            confirming=null;
            if(current==null || key!=current.Key || reading!=null){ControlsState();return;}
            if(!AutoArchive.Delete(key))
            {
                notice="删除失败，记录仍保留。请稍后重试。";
                ControlsState();
                return;
            }
            OutcomeEdited?.Invoke(key);
            int previous=index.Games.IndexOf(current);
            index.Games.Remove(current);
            list.RefreshRows(index.Games.Count,false);
            SelectGame(index.Games.Count==0?null:index.Games[Math.Min(previous,index.Games.Count-1)]);
            notice="已删除本局，本次运行不会再次保存它。";
            ControlsState();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            if(editor!=null && editor.Editing)return;
            Write(g,"对局复盘",new Rectangle(D(3),0,D(96),D(48)),Ink.Text,21,true);
            string status=!loaded?"读取中…":index.Failed?"暂时无法完整读取":
                index.Enabled?"自动记录已开":"自动记录已关";
            if(confirming!=null)status="删除 "+When(current,"MM-dd HH:mm")+" 的"+HeroName(current.Hero)+"对局？删除后无法恢复。";
            else if(pickKey!=null)status=(pickRound==0?"额外 / 待定":"第 "+pickRound+" 轮")+"   ·   "+
                (current.Picks.Contains(pickId)?"将待定卡归入本轮":"确认选了")+"「"+Detail.Card(pickId)+"」？";
            else if(current!=null)Write(g,"标记胜负",new Rectangle(Width-D(388),0,D(70),D(48)),Soft,13);
            Write(g,status,new Rectangle(D(102),0,Asking?Width-D(300):D(120),D(49)),
                confirming!=null || index.Failed?Alert:pickKey!=null?Gold:index.Enabled?Mint:Soft,14,Asking);
            string info=index.Games.Count+" 局    ·    按开始时间排列    ·    仅保存在本机";
            if(current!=null && index.Skipped==0 && !Asking)
                info=(current.Manual&AutoArchive.Result)!=0?"本局胜负由你标记，自动识别不会改写。":
                    current.Outcome==0?"胜负未确认，留在前台结算页可帮助识别。也可在上方手动标记。":
                    "胜负来自本局结算画面。如有误，可在上方手动更正。";
            if(index.Skipped>0)info+="    ·    "+index.Skipped+" 条无法读取，已跳过";
            Write(g,notice??info,new Rectangle(D(3),Height-D(33),Width-D(201),D(33)),notice!=null || index.Skipped>0?Gold:Soft,13);
        }

        sealed class Detail : Control
        {
            sealed class Part
            {
                internal string Title;
                internal Color Color;
                internal Rectangle Box;
                internal int Size;
                internal bool Bold;
            }
            sealed class Chip
            {
                internal Rectangle Box;
                internal int Round,Id;
                internal bool On,Active,More;
            }
            readonly Rail rail;
            readonly List<Part> parts=new List<Part>();
            readonly List<Chip> chips=new List<Chip>();
            readonly HashSet<int> expanded=new HashSet<int>();
            readonly Dictionary<string,int> widths=new Dictionary<string,int>();
            readonly Dictionary<int,string> names=new Dictionary<int,string>();
            AutoRecord game;
            string message="正在读取…";
            int right,first,second,preview,previewRound;
            float measured;
            Chip hot,keyboard;
            internal Action<int,int> Request;
            internal Detail()
            {
                DoubleBuffered=ResizeRedraw=true;
                BackColor=Ink.Panel;
                TabStop=true;
                AccessibleName="对局详情，左右键选择候选，回车核对";
                rail=Add(this,new Rail());
                rail.ValueChanged+=(s,e)=>{hot=null;Cursor=Cursors.Default;Invalidate();};
            }
            internal void Preview(int id,int round)
            {
                preview=id;previewRound=round;Invalidate();
            }
            internal void ShowRecord(AutoRecord record,string empty)
            {
                bool same=record!=null && game!=null && record.Key==game.Key;
                if(!same)expanded.Clear();
                game=record;message=empty;
                names.Clear();
                foreach(var a in Book.Augments)names[a.Id]=a.Name;
                Arrange(!same);
            }
            internal static string Card(int id)=>Book.Augments.Find(a=>a.Id==id)?.Name??"未知海克斯 #"+id;
            string TitleOf(int id)
            {
                string name;
                return names.TryGetValue(id,out name)?name:"未收录卡牌";
            }
            static string Item(int id)
            {
                string name=GearCatalog.Name(id);
                return string.IsNullOrEmpty(name)?"未知装备 #"+id:name;
            }
            void LabelAt(string text,int x,int y,int w,int h,Color c,int size=14,bool bold=false)
            {
                parts.Add(new Part{Title=text,Box=new Rectangle(x,y,w,h),Color=c,Size=size,Bold=bold});
            }
            void Rule(int y)=>LabelAt(null,D(16),y,right-D(16),1,Stroke);
            int Measure(string s)
            {
                int width;
                if(!widths.TryGetValue(s,out width))
                {
                    if(widths.Count>1024)widths.Clear();
                    widths[s]=width=TextRenderer.MeasureText(s,Face(14,true),Size.Empty,
                        TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width+D(3);
                }
                return width;
            }
            // Flow complete names whenever possible, wrapping very long titles
            // rather than clipping the suffix that distinguishes two cards.
            int Names(int x,int y,int edge,IEnumerable<string> values,Color color,bool inline)
            {
                int pos=x,line=D(25),limit=Math.Max(D(24),edge-x);
                foreach(string value in values)
                {
                    string left=value;
                    while(left.Length>0)
                    {
                        int n=left.Length;
                        while(n>1 && Measure(left.Substring(0,n))>limit)n--;
                        string segment=left.Substring(0,n);
                        int size=Measure(segment);
                        if(pos!=x && (!inline || pos+size>edge)){pos=x;y+=line;}
                        LabelAt(segment,pos,y,size,line,color,14,true);
                        pos+=size+D(14);
                        left=left.Substring(n);
                    }
                }
                return y+line;
            }
            int Candidates(int n,int top,int[] picked,bool missing)
            {
                var ids=game.Candidates[n];
                if(ids.Length==0)
                {
                    LabelAt("没有记录",second,top,right-second,D(26),Soft,13);
                    return top+D(26);
                }
                int x=second,y=top;
                bool many=ids.Length>6,open=expanded.Contains(n);
                var visible=many && !open?ids.Where((id,i)=>i<3 || picked.Contains(id)).ToArray():ids;
                many=many && (open || visible.Length<ids.Length);
                for(int i=0;i<visible.Length+(many?1:0);i++)
                {
                    bool more=i==visible.Length;
                    int id=more?0:visible[i];
                    bool selected=!more && picked.Contains(id);
                    bool canPick=!more && !selected && missing && CanPick(game,n,id);
                    string word=more?(open?"收起":"另 "+(ids.Length-visible.Length)+" 张"):
                        (canPick?(game.Picks.Contains(id)?"定轮 · ":"＋ "):"")+TitleOf(id);
                    int width=Math.Min(right-second,Measure(word)+D(14));
                    if(x>second && x+width>right){x=second;y+=D(31);}
                    var box=new Rectangle(x,y,width,D(26));
                    chips.Add(new Chip{Box=box,Round=n,Id=id,On=selected,Active=canPick || more,More=more});
                    LabelAt(word,x+D(7),y,width-D(14),box.Height,
                        selected?Mint:more?Soft:canPick?Gold:Ink.Text,14,selected || canPick);
                    x+=width+D(6);
                }
                return y+D(26);
            }
            int RoundRow(int n,int y)
            {
                int[] picks=game.Picks.Where((id,i)=>game.PickRounds[i]==n).ToArray();
                var row=game.Candidates[n];
                bool canAdd=(n==0 || picks.Length==0) && row.Any(id=>CanPick(game,n,id));
                int top=y+D(9);
                Rule(y);
                LabelAt(n==0?"未分轮":"第 "+n+" 轮",D(16),top,first-D(20),D(26),n==0?Gold:Soft,14,true);
                int left;
                if(picks.Length>0)
                    left=Names(first,top,second-D(13),picks.Select(TitleOf),Mint,false);
                else
                {
                    LabelAt(canAdd?"待补记":row.Length==0?"未记录":"未确认",first,top,second-first-D(8),D(26),canAdd?Gold:Soft,14,true);
                    left=top+D(26);
                }
                int end=Candidates(n,top,picks,canAdd);
                return Math.Max(end,left)+D(9);
            }
            internal void Arrange(bool reset)
            {
                parts.Clear();chips.Clear();hot=keyboard=null;
                if(measured!=Ink.Scale){measured=Ink.Scale;widths.Clear();}
                rail.SetBounds(Width-D(11),0,D(11),Height);
                right=Width-D(21);
                int y=D(10);
                if(game!=null && right>=D(400))
                {
                    first=D(83);second=Math.Max(D(205),Math.Min(D(258),right*38/100));
                    int titleX=Book.Portrait(game.Hero)!=null?D(75):D(16);
                    LabelAt(HeroName(game.Hero),titleX,y,right-titleX-D(152),D(27),Ink.Text,19,true);
                    LabelAt(ResultText(game),right-D(134),y,D(132),D(27),Tone(game),16,true);
                    LabelAt(When(game,"yyyy-MM-dd   HH:mm")+
                        ((game.Manual&AutoArchive.Champion)!=0?"    ·    英雄已更正":""),titleX,y+D(27),right-titleX-D(146),D(21),Soft,13);
                    LabelAt("已选 "+game.Picks.Length+"    已购 "+game.Items.Length,right-D(134),y+D(27),D(132),D(21),Soft,13);
                    y+=D(55);Rule(y);y+=D(8);
                    LabelAt((game.Manual&AutoArchive.Gear)!=0?"已购 · 手动":game.Items.Length==0?"已购装备":"已购 · 自动",D(16),y,D(83),D(25),Soft,13,true);
                    y=Names(D(104),y,right,game.Items.Length>0?game.Items.Select(Item):new[]{"未记录"},
                        game.Items.Length>0?Gold:Soft,true)+D(8);
                    Rule(y);
                    LabelAt("轮次",D(16),y,first-D(20),D(34),Soft,13);
                    LabelAt((game.Manual&AutoArchive.Cards)!=0?"已选 · 手动":game.Picks.Length==0?"已选海克斯":"已选 · 自动",first,y,second-first-D(8),D(34),Soft,13);
                    bool available=Enumerable.Range(0,5).Any(n=>game.Candidates[n].Any(id=>CanPick(game,n,id)));
                    LabelAt(available?"当轮候选（含刷新前）    点击 ＋ 补记":"当轮候选（含刷新前）",second,y,right-second,D(34),Soft,13);
                    y+=D(34);
                    for(int i=1;i<=4;i++)y=RoundRow(i,y);
                    if(game.Candidates[0].Length!=0 || game.PickRounds.Contains(0))
                    {
                        Rule(y);
                        LabelAt("额外或待定",D(16),y,D(114),D(33),Gold,13,true);
                        LabelAt("未归入常规轮次",D(135),y,right-D(135),D(33),Soft,13);
                        y=RoundRow(0,y+D(33));
                    }
                }
                rail.Maximum=Math.Max(0,y+D(5)-1);
                rail.LargeChange=Math.Max(1,Height);
                rail.Visible=rail.Maximum>=Height;
                rail.Value=reset?0:rail.Value;
                Invalidate();
            }
            Chip At(Point p)
            {
                p.Offset(0,rail.Value);
                return chips.Find(c=>c.Active && c.Box.Contains(p));
            }
            void Activate(Chip c)
            {
                if(c==null || !c.Active || game==null)return;
                if(!c.More){Request?.Invoke(c.Round,c.Id);return;}
                int anchor=chips.First(k=>k.Round==c.Round).Box.Top;
                if(!expanded.Remove(c.Round))expanded.Add(c.Round);
                Arrange(false);
                if(anchor<rail.Value)rail.Value=Math.Max(0,anchor-D(15));
            }
            protected override bool IsInputKey(Keys k)
                =>k==Keys.Left || k==Keys.Right || k==Keys.Enter || k==Keys.Space ||
                  k==Keys.Up || k==Keys.Down || k==Keys.PageUp || k==Keys.PageDown || k==Keys.Home || k==Keys.End || base.IsInputKey(k);
            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                switch(e.KeyCode)
                {
                    case Keys.Left:case Keys.Right:
                        var enabled=chips.Where(c=>c.Active).ToList();
                        if(enabled.Count==0)return;
                        int pos=enabled.IndexOf(keyboard);
                        keyboard=enabled[pos<0?0:(pos+(e.KeyCode==Keys.Right?1:enabled.Count-1))%enabled.Count];
                        if(keyboard.Box.Top<rail.Value)rail.Value=keyboard.Box.Top;
                        if(keyboard.Box.Bottom>rail.Value+Height)rail.Value=keyboard.Box.Bottom-Height;
                        Invalidate();break;
                    case Keys.Enter:case Keys.Space:Activate(keyboard);break;
                    case Keys.Up:rail.Value-=D(31);break;
                    case Keys.Down:rail.Value+=D(31);break;
                    case Keys.PageUp:rail.Value-=Height;break;
                    case Keys.PageDown:rail.Value+=Height;break;
                    case Keys.Home:rail.Value=0;break;
                    case Keys.End:rail.Value=rail.Maximum;break;
                }
            }
            protected override void OnMouseWheel(MouseEventArgs e){rail.Value-=Math.Sign(e.Delta)*D(93);}
            protected override void OnMouseMove(MouseEventArgs e)
            {
                var next=At(e.Location);
                if(next!=hot){hot=next;Cursor=hot==null?Cursors.Default:Cursors.Hand;Invalidate();}
            }
            protected override void OnMouseLeave(EventArgs e){hot=null;Cursor=Cursors.Default;Invalidate();}
            protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);keyboard=null;Invalidate();}
            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if(e.Button!=MouseButtons.Left)return;
                Focus();keyboard=null;
                Activate(At(e.Location));
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g=e.Graphics;
                if(game==null)
                {
                    Write(g,message,new Rectangle(D(22),D(14),Width-D(44),D(45)),Soft,15);
                    return;
                }
                int shift=rail.Value;
                if(shift<D(63) && Book.Portrait(game.Hero)!=null)
                    Avatar(g,game.Hero,new Rectangle(D(16),D(11)-shift,D(44),D(44)));
                foreach(var c in chips)
                {
                    if(c.Box.Top>=Height+shift)break;
                    if(c.Box.Bottom<=shift)continue;
                    var r=c.Box;r.Offset(0,-shift);
                    bool chosen=preview>0 && c.Round==previewRound && c.Id==preview;
                    if(c.On || c.Active)
                        Fill(g,c.On?Selected:c.More?Hot:chosen?C(0x5D462C):C(0x352F2B),r);
                    if(chosen || c==hot || c==keyboard)
                        ControlPaint.DrawBorder(g,r,c.More?Mint:Gold,ButtonBorderStyle.Solid);
                }
                foreach(var p in parts)
                {
                    var r=p.Box;r.Offset(0,-shift);
                    if(r.Bottom<=0 || r.Top>=Height)continue;
                    if(p.Title==null)Fill(g,p.Color,r);
                    else Write(g,p.Title,r,p.Color,p.Size,p.Bold);
                }
            }
        }
    }
}
