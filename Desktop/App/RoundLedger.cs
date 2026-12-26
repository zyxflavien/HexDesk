using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    // The four columns are observations, never a source of ownership.
    // Bucket zero is the unnumbered set, surfaced in the separate search column.
    internal sealed class RoundLedger : UserControl
    {
        private readonly Dictionary<int,Aug> cards=Book.Augments.ToDictionary(a=>a.Id);
        private readonly List<int>[] seen=Enumerable.Range(0,5).Select(i=>new List<int>()).ToArray();
        private readonly int[][] latest=Enumerable.Range(0,5).Select(i=>Array.Empty<int>()).ToArray();
        private readonly Dictionary<int,int> assigned=new Dictionary<int,int>();
        private readonly Label heading,help,summary;
        private readonly Label[] heads=new Label[5],notes=new Label[5];
        private readonly Rows[] choices=new Rows[5];
        private readonly Button[] undo=new Button[Book.MaxOwned];
        private readonly Button guide,back;
        private readonly TextBox search;
        private readonly Canvas searchBox;
        private readonly Label find;
        private int[] results=Array.Empty<int>(), held=Array.Empty<int>();
        private readonly QueryPane query;
        internal int Pending => Enumerable.Range(1,4).Count(i=>seen[i].Count>0 && !assigned.ContainsValue(i));
        internal int[] Candidates(int r)=>seen[r].ToArray();
        internal string Search { set=>search.Text=value; }
        internal int[] Matches => (int[])results.Clone();
        internal void Choose(int r,int i)
        {
            var ids=r==0?results:Candidates(r);
            if(i<0 || i>=ids.Length) return;
            query.ToggleOwned(ids[i],r);
        }

        internal RoundLedger(QueryPane query,Action openPlan,Action returnToQuery)
        {
            this.query=query;
            AutoScaleMode=AutoScaleMode.None;
            BackColor=Night;
            DoubleBuffered=true;
            heading=Caption(this,"按轮补记",Ink.Text,21,true);
            help=Caption(this,"轮次有误？已记轮仍可点其他卡，或在右侧找回。点已选可撤销。",Soft,13);
            summary=Caption(this,"",Gold,14,true);
            back=Btn(this,"返回对比",returnToQuery);
            guide=Btn(this,"查看出装与组合  ›",openPlan);
            guide.BackColor=Selected;guide.ForeColor=Mint;
            for(int i=0;i<5;i++)
            {
                int r=i;
                string title=r==0?"找回  /  额外卡":"第 "+r+" 轮";
                heads[r]=Caption(this,title,r==0?Gold:Ink.Text,16,true);
                notes[r]=Caption(this,"",Soft,13);
                var list=choices[r]=Add(this,new Rows(54){AccessibleName=title,EmptyText=r==0?"未找到，换个关键词":"尚无完整候选"});
                list.Draw=(g,j,area,over)=>DrawChoice(g,r,j,area,over);
                list.Choose=(j,x)=>Choose(r,j);
                list.Tip=j=>CardName(r==0?results[j]:seen[r][j])+"   ·   点击确认或撤销";
            }
            searchBox=Add(this,new Canvas { BackColor=Stroke });
            find=Caption(searchBox,"查找",Soft,13);
            search=Add(searchBox,new TextBox {Font=Face(),BorderStyle=BorderStyle.None,ForeColor=Ink.Text,
                BackColor=Stroke,MaxLength=64,AccessibleName="找回各轮候选或随机模式额外卡"});
            find.Click+=(s,e)=>search.Focus();
            search.TextChanged+=(s,e)=>Filter();
            for(int i=0;i<undo.Length;i++)
            {
                int index=i;
                undo[i]=Btn(this,"",()=>{ if(index<held.Length) query.ToggleOwned(held[index]); });
                undo[i].ForeColor=Mint;undo[i].AutoEllipsis=true;
            }
            Filter();
            Resize+=(s,e)=>Arrange();
        }
        private string CardName(int id)
        {
            string variant=Book.Variant(id);
            return cards[id].Name+(variant==""?"":" · "+variant);
        }
        private void Filter()
        {
            string key=search.Text.Trim();
            if(key=="命令武器" || key=="命运武器" || key=="命令之武器") key="命运之武器";
            // Cross-round recovery deliberately ignores ownership and inferred round.
            results=seen[0].Concat(Enumerable.Range(1,4).Reverse().SelectMany(r=>seen[r]))
                .Concat(cards.Keys.OrderBy(id=>cards[id].Name)).Distinct()
                .Where(id=>CardName(id).IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            choices[0].RefreshRows(results.Length);
        }
        internal Action SaveChoices()
        {
            var history=seen.Select(row=>row.ToArray()).ToArray();
            var groups=latest.Select(row=>row.ToArray()).ToArray();
            var mapping=assigned.ToArray();
            return ()=>{
                Interrupt();
                for(int r=0;r<5;r++)
                {
                    // A reconnect may already have seen another valid offer.
                    foreach(int id in history[r]) if(!seen[r].Contains(id)) seen[r].Add(id);
                    if(latest[r].Length==0) latest[r]=groups[r];
                }
                assigned.Clear();
                foreach(var pair in mapping) assigned[pair.Key]=pair.Value;
                search.Clear();Filter();
            };
        }
        internal void Reset()
        {
            for(int i=0;i<5;i++) {seen[i].Clear();latest[i]=Array.Empty<int>();}
            tentative=-1;before=previous=null;
            assigned.Clear();search.Clear();Filter();
        }
        // A tentative first frame can be moved by AutoRound's second-frame correction.
        // Keep only the immediately preceding snapshot, never pixels or OCR text.
        private int tentative=-1;
        private int[] before,previous;
        private long until;
        internal void Interrupt() { tentative=-1; }
        internal bool Record(int round,int[] ids,bool pending,long now)
        {
            if(round<0 || round>4 || (ids.Length!=3 && ids.Length!=4) || ids.Distinct().Count()!=ids.Length ||
                ids.Any(id=>!cards.ContainsKey(id))) return false;
            bool moved=false;
            if(tentative>=0 && now<until && round!=tentative && latest[tentative].SequenceEqual(ids)
                && !assigned.ContainsValue(tentative))
            {
                seen[tentative].Clear();seen[tentative].AddRange(before);
                latest[tentative]=previous;
                moved=true;
            }
            if(!pending || moved || now>=until) tentative=-1;
            if(latest[round].SequenceEqual(ids) && !moved) return false;
            if(pending)
            {
                tentative=round;until=now+6500;
                before=Candidates(round);previous=latest[round];
            }
            else tentative=-1;
            latest[round]=(int[])ids.Clone();
            seen[round].RemoveAll(ids.Contains);
            seen[round].InsertRange(0,ids);
            Filter();
            return true;
        }
        internal void Note(int id,int round)
        {
            assigned.Remove(id);
            if(round==-1)
            {
                // Manual list / explicit owned marker: credit a round only if unique.
                var matching=Enumerable.Range(1,4).Where(r=>seen[r].Contains(id)).ToArray();
                if(matching.Length==1) round=matching[0];
            }
            if(round>0 && round<=4 && seen[round].Contains(id)) assigned[id]=round;
        }
        internal void Sync()
        {
            held=query.Owned;
            heading.Text="按轮补记    /    "+query.Hero.Name;
            summary.Text="已选 "+held.Length+" / "+Book.MaxOwned+"    ·    "+(Pending>0?Pending+" 轮待补记":"点已选可撤销")+
                "     /     右侧找回或随机模式额外卡单独记入，不覆盖前四轮";
            for(int r=1;r<=4;r++)
            {
                int taken=assigned.Values.Count(x=>x==r);
                notes[r].Text=seen[r].Count==0?"等待识别":seen[r].Count+" 张候选    ·    "+(taken>0?"已记 "+taken:"待补记");
                notes[r].ForeColor=taken>0?Mint:seen[r].Count==0?Soft:Gold;
                choices[r].RefreshRows(seen[r].Count,false);
            }
            choices[0].Invalidate();
            for(int i=0;i<undo.Length;i++)
            {
                undo[i].Visible=i<held.Length;
                undo[i].Text=i<held.Length?"×  "+cards[held[i]].Name:"";
            }
        }
        internal void Arrange()
        {
            int w=Units(Width),h=Units(Height);
            if(w<850 || h<405) return;
            Put(heading,4,0,w-300,35);
            Put(help,4,34,w-280,28);
            Put(back,w-265,8,103,39);Put(guide,w-154,8,154,39);
            for(int i=0;i<5;i++)
            {
                int r=(i+1)%5;
                int left=(w+10)*i/5,width=(w+10)*(i+1)/5-left-10;
                Put(heads[r],left+6,72,width-8,28);
                Put(notes[r],left+6,101,width-8,29);
                Put(choices[r],left,136,width,h-221);
                if(r==0)
                {
                    Put(searchBox,left,101,width,30);
                    Put(find,8,0,36,30);
                    search.SetBounds(D(46),(D(30)-search.PreferredHeight)/2,D(width-54),search.PreferredHeight);
                }
            }
            Put(summary,4,h-78,w-8,32);
            for(int i=0;i<undo.Length;i++)
                Put(undo[i],w*i/undo.Length,h-42,w/undo.Length-6,37);
        }
        private void DrawChoice(Graphics g,int round,int i,Rectangle r,bool over)
        {
            int id=round==0?results[i]:seen[round][i];
            bool chosen=held.Contains(id),recent=latest[round].Contains(id);
            if(chosen || over) Fill(g,chosen?Selected:Hot,r);
            var tone=Rarity(cards[id].Rarity);
            Gem(g,new Rectangle(D(9),r.Y+D(12),D(10),D(13)),tone);
            Write(g,cards[id].Name,new Rectangle(D(25),r.Y+D(3),r.Width-D(29),D(26)),chosen?Mint:Ink.Text,14,true);
            string origin=recent?"最近":"较早";
            if(round==0)
            {
                int from=Enumerable.Range(1,4).LastOrDefault(bucket=>seen[bucket].Contains(id));
                origin=from>0?"第 "+from+" 轮见过":seen[0].Contains(id)?"未分轮":"手动";
            }
            if(chosen)
            {
                int credited;
                origin=assigned.TryGetValue(id,out credited)?"第 "+credited+" 轮":"单独记入";
            }
            if(Book.Variant(id)!="") origin=Book.Variant(id);
            Write(g,origin,new Rectangle(D(10),r.Y+D(27),r.Width-D(74),D(21)),Soft,12);
            Write(g,chosen?"✓ 撤销":"＋ 记入",new Rectangle(r.Right-D(69),r.Y+D(27),D(60),D(21)),chosen?Mint:Gold,12,true,true);
        }
    }
}
