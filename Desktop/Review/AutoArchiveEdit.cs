using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    // A detached draft. Name searches never leave this control.
    internal sealed class AutoArchiveEdit : UserControl
    {
        sealed class Entry
        {
            internal int Id;
            internal string Name,Search;
        }
        readonly Button save,back,undo,add,remove,up,down;
        readonly Button[] tabs=new Button[3],rounds=new Button[5];
        readonly TextBox search;
        readonly Rows chosen,results;
        readonly List<AutoRecord> history=new List<AutoRecord>();
        readonly Action<AutoRecord> commit;
        AutoRecord original,draft;
        Entry[] catalogue=Array.Empty<Entry>(),hits=Array.Empty<Entry>();
        int tab,slot=-1,round,split;
        string warning;
        internal bool Editing=>draft!=null;

        internal AutoArchiveEdit(Action<AutoRecord> commit,Action cancel)
        {
            this.commit=commit;
            BackColor=Night;
            AutoScaleMode=AutoScaleMode.None;
            DoubleBuffered=ResizeRedraw=true;
            save=Btn(this,"保存修改",()=>{if(Editing)commit(draft);});
            save.BackColor=Selected;save.ForeColor=Mint;
            back=Btn(this,"取消",cancel);
            undo=Btn(this,"撤销",Undo);
            string[] names={"英雄","已选海克斯","已购装备"};
            for(int i=0;i<tabs.Length;i++){int n=i;tabs[i]=Btn(this,names[i],()=>Switch(n));}
            chosen=Add(this,new Rows(36){AccessibleName="当前记录"});
            chosen.Draw=DrawChosen;
            chosen.Choose=(i,x)=>SelectSlot(i);
            chosen.EmptyText="暂无记录，可从右侧添加";
            search=Add(this,new TextBox{AccessibleName="搜索名称或编号",BackColor=Ink.Panel,ForeColor=Ink.Text,
                BorderStyle=BorderStyle.FixedSingle,MaxLength=50,ShortcutsEnabled=true});
            search.TextChanged+=(s,e)=>Filter();
            search.KeyDown+=(s,e)=>{
                if(e.KeyCode!=Keys.Enter)return;
                e.SuppressKeyPress=true;
                if(hits.Length==1)Choose(0);else Warn("请点击结果，按名称和编号核对。");
            };
            results=Add(this,new Rows(36){AccessibleName="可选名称与编号"});
            results.Draw=DrawHit;
            results.Choose=(i,x)=>Choose(i);
            add=Btn(this,"＋ 添加",()=>SelectSlot(-1));
            remove=Btn(this,"移除",Remove);remove.ForeColor=Alert;
            up=Btn(this,"前移",()=>MoveBy(-1));down=Btn(this,"后移",()=>MoveBy(1));
            for(int i=0;i<5;i++)
            {
                int n=i;
                rounds[i]=Btn(this,i==0?"额外 / 未定":i+" 轮",()=>ChangeRound(n));
            }
        }
        internal void Open(AutoRecord game)
        {
            original=game;draft=AutoArchive.Copy(game);
            history.Clear();
            Visible=true;Arrange();Switch(0);
        }
        internal void CloseEditor()
        {
            Visible=false;
            draft=original=null;history.Clear();search.Clear();
            catalogue=hits=Array.Empty<Entry>();
        }
        internal void Warn(string message){warning=message;Invalidate();}
        static string Number(int n)=>n==0?"额外 / 未定":"第 "+n+" 轮";
        int[] Values=>tab==0?(draft.Hero==0?Array.Empty<int>():new[]{draft.Hero}):tab==1?draft.Picks:draft.Items;
        static Entry Row(int id,string name,string alias="")
            =>new Entry{Id=id,Name=name,Search=name+" "+alias+" "+id};
        void Switch(int n)
        {
            if(!Editing)return;
            tab=n;
            for(int i=0;i<3;i++)Mark(tabs[i],i==n);
            if(tab==0)catalogue=Book.Heroes.Select(h=>Row(h.Id,h.Name+"  "+h.Title,h.Alias)).ToArray();
            else if(tab==1)
            {
                var known=new HashSet<int>(draft.Candidates.SelectMany(r=>r));
                catalogue=Book.Augments.OrderByDescending(a=>known.Contains(a.Id))
                    .Select(a=>Row(a.Id,a.Name+(Book.Variant(a.Id)==""?"":" · "+Book.Variant(a.Id))+
                        (known.Contains(a.Id)?"   · 候选":""))).ToArray();
            }
            else catalogue=HudItems.EquipmentIds().Select(id=>Row(id,GearCatalog.Name(id))).ToArray();
            search.Clear();
            Filter();
            SelectSlot(tab==0 && draft.Hero>0?0:-1);
            search.Focus();
        }
        void Filter()
        {
            string key=search.Text.Trim();
            hits=key.Length==0?catalogue:catalogue.Where(c=>c.Search.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            results.EmptyText=catalogue.Length==0?"本地资料不可用":"未找到，可尝试简称或编号";
            results.RefreshRows(hits.Length);
        }
        void SelectSlot(int n)
        {
            slot=n;
            round=tab==1 && slot>=0?draft.PickRounds[slot]:0;
            warning=null;UpdateState();
        }
        void UpdateState()
        {
            if(!Editing)return;
            int count=Values.Length;
            save.Enabled=AutoArchive.Changes(draft,original)!=0;
            undo.Enabled=history.Count!=0;
            add.Visible=up.Visible=down.Visible=tab!=0;
            remove.Enabled=slot>=0;remove.Text=tab==0?"清除英雄":"移除";
            up.Enabled=slot>0;down.Enabled=slot>=0 && slot<count-1;
            Mark(add,slot<0);
            for(int i=0;i<5;i++){rounds[i].Visible=tab==1;Mark(rounds[i],round==i);}
            chosen.RefreshRows(count,false);
            Invalidate();
        }
        void Remember()
        {
            if(history.Count>=64)history.RemoveAt(0);
            history.Add(AutoArchive.Copy(draft));
        }
        void Undo()
        {
            if(history.Count==0)return;
            draft=history.Last();history.RemoveAt(history.Count-1);
            SelectSlot(tab==0 && draft.Hero>0?0:-1);
        }
        bool Taken(int n)=>n!=0 && draft.PickRounds.Where((v,i)=>i!=slot).Contains(n);
        void ChangeRound(int n)
        {
            if(tab!=1 || !Editing)return;
            if(Taken(n)){Warn("这轮已有海克斯。请选中原卡替换，或选「额外 / 未定」。");return;}
            if(slot>=0 && round!=n){Remember();draft.PickRounds[slot]=n;}
            warning=null;round=n;UpdateState();
        }
        void Choose(int i)
        {
            if(!Editing || i<0 || i>=hits.Length)return;
            int id=hits[i].Id;
            if(tab==0)
            {
                if(draft.Hero!=id){Remember();draft.Hero=id;}
                SelectSlot(0);return;
            }
            var ids=Values.ToList();
            if(ids.Where((v,k)=>k!=slot).Contains(id)){Warn("已在本局记录中，请在左侧选中更正。");return;}
            if(slot<0 && ids.Count>=(tab==1?Book.MaxOwned:6)){Warn("已达上限，请先选中一项替换或移除。");return;}
            if(tab==1 && Taken(round)){Warn("这轮已有海克斯，请先核对轮次。");return;}
            if(slot>=0 && ids[slot]==id)return;
            Remember();
            if(slot<0)ids.Add(id);else ids[slot]=id;
            if(tab==1)
            {
                draft.Picks=ids.ToArray();
                if(slot<0)draft.PickRounds=draft.PickRounds.Concat(new[]{round}).ToArray();
            }
            else draft.Items=ids.ToArray();
            SelectSlot(-1);search.SelectAll();search.Focus();
        }
        void Remove()
        {
            if(!Editing || slot<0)return;
            Remember();
            if(tab==0)draft.Hero=0;
            else if(tab==1)
            {
                draft.Picks=draft.Picks.Where((v,i)=>i!=slot).ToArray();
                draft.PickRounds=draft.PickRounds.Where((v,i)=>i!=slot).ToArray();
            }
            else draft.Items=draft.Items.Where((v,i)=>i!=slot).ToArray();
            SelectSlot(-1);
        }
        static void Swap(int[] a,int i,int j){int x=a[i];a[i]=a[j];a[j]=x;}
        void MoveBy(int delta)
        {
            int target=slot+delta;
            if(!Editing || tab==0 || slot<0 || target<0 || target>=Values.Length)return;
            Remember();Swap(Values,slot,target);
            if(tab==1)Swap(draft.PickRounds,slot,target);
            SelectSlot(target);
        }
        void DrawHit(Graphics g,int i,Rectangle r,bool hot)
        {
            if(i>=hits.Length)return;
            if(hot)Fill(g,Hot,r);
            Write(g,hits[i].Name,new Rectangle(D(12),r.Y,r.Width-D(100),r.Height),Ink.Text);
            Write(g,"#"+hits[i].Id,new Rectangle(0,r.Y,r.Width-D(12),r.Height),Soft,13,false,true);
        }
        void DrawChosen(Graphics g,int i,Rectangle r,bool hot)
        {
            if(!Editing || i>=Values.Length)return;
            int id=Values[i];
            var match=catalogue.FirstOrDefault(c=>c.Id==id);
            if(hot || slot==i)Fill(g,slot==i?Selected:Hot,r);
            string label=match==null?"未知 #"+id:match.Name;
            int width=tab==1?D(106):D(85);
            Write(g,label,new Rectangle(D(12),r.Y,r.Width-width-D(12),r.Height),slot==i?Mint:Ink.Text,14,true);
            Write(g,tab==1?Number(draft.PickRounds[i]):"#"+id,new Rectangle(0,r.Y,r.Width-D(12),r.Height),Soft,13,false,true);
        }
        internal void Arrange()
        {
            if(rounds[4]==null)return;
            int w=Units(Width),h=Units(Height);
            split=(w-14)*47/100;
            int x=split+14;
            foreach(var b in Controls.OfType<Button>())b.Font=Face(14,true);
            search.Font=Face(16);
            Put(save,w-112,6,112,35);Put(back,w-198,6,80,35);Put(undo,w-284,6,80,35);
            for(int i=0;i<3;i++)Put(tabs[i],i*(split+5)/3,53,(split+5)/3-5,36);
            search.SetBounds(D(x+136),D(56),Math.Max(1,Width-D(x+136)),D(30));
            int top=129,foot=h-39;
            results.HeightPerRow=chosen.HeightPerRow=D(34);
            results.SetBounds(D(x),D(top),Math.Max(1,Width-D(x)),D(Math.Max(1,foot-top)));
            Put(chosen,0,top,split,Math.Max(1,foot-top-84));
            int width=(split+5)/4;
            Put(add,0,foot-78,width-5,34);Put(up,width,foot-78,width-5,34);
            Put(down,width*2,foot-78,width-5,34);Put(remove,width*3,foot-78,split-width*3,34);
            int rw=(split-100)/4;
            for(int i=1;i<=4;i++)Put(rounds[i],(i-1)*rw,foot-37,rw-5,34);
            Put(rounds[0],rw*4,foot-37,split-rw*4,34);
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);if(!Editing)return;
            var g=e.Graphics;
            Write(g,"更正本局   ·   "+new DateTime(original.StartUtc,DateTimeKind.Utc).ToLocalTime().ToString("MM-dd  HH:mm"),
                new Rectangle(0,0,Width-D(290),D(47)),Ink.Text,18,true);
            Write(g,"搜索名称或编号",new Rectangle(D(split+14),D(52),D(130),D(37)),Soft,14);
            Write(g,tab==0?"目前记录的英雄":slot<0?"点击左侧条目可更正或移除":"已选中第 "+(slot+1)+" 项，可更正或移除",
                new Rectangle(0,D(90),D(split),D(38)),Soft,14);
            string action=tab==0?"更正英雄":slot<0?"添加":"替换第 "+(slot+1)+" 项";
            Write(g,"点击右侧结果"+action+(tab==1?"   ·   "+Number(round):""),new Rectangle(D(split+14),D(90),Width-D(split+14),D(38)),Mint,14,true);
            Write(g,warning??"只修改这局复盘。手动修改的项目会保留，不影响实时识别。",
                new Rectangle(0,Height-D(38),Width,D(38)),warning==null?Soft:Gold,13);
        }
    }
}
