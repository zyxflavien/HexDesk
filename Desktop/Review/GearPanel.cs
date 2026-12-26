using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static HexDesk.Ink;

namespace HexDesk
{
    // All game state is owned by the host. A click only requests a change.
    internal sealed class GearPanel : UserControl
    {
        internal event Action<int> ToggleBought;
        internal event Action<int> FocusChanged;
        internal event Action ResetBought;

        private const int Fate = 3081;
        private readonly ArsenalData data;
        private readonly Button[] filters = new Button[5];
        private readonly Slot[] slots = new Slot[6];
        private readonly Button buy, clear, alternative;
        private readonly ScrollText detail = new ScrollText(), guide = new ScrollText();
        private readonly ToolTip hint = new ToolTip { InitialDelay = 300, AutoPopDelay = 15000 };
        private readonly Label cards, route, start, boots, advice, caution, goal, substitution, itemTitle;
        private static readonly string[] Modes = { "常规", "抗物理", "抗魔法", "重伤", "打前排" };
        private static readonly Color Sea = C(0x12313A), Brass = C(0x342E28);
        private GearPlan plan = new GearPlan();
        private GearStep[] steps = new GearStep[0], options = new GearStep[0];
        private ComboRow[] pairs = new ComboRow[0];
        private GearStep selected, next, first;
        private Hero hero;
        private int[] held = new int[0];
        private int mode = -1, split, top, band, tiles, inner;
        private bool fate, confirming;
        private string guideSource = "";

        internal GearPanel(ArsenalData data)
        {
            this.data = data;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = ResizeRedraw = true;
            BackColor = Night;
            ForeColor = Ink.Text;
            SuspendLayout();
            for (int i = 0; i < filters.Length; ++i)
            {
                int index = i;
                filters[i] = Btn(this, Modes[i], () => {
                    CancelReset();
                    if (index != mode) FocusChanged?.Invoke(index);
                });
                filters[i].AccessibleName = "情境 " + Modes[i];
            }

            cards = Caption(this,"",Soft);
            route = Caption(this,"",Ink.Text,18,true);
            goal = Caption(this,"",Ink.Text,21,true);
            advice = Caption(this,"",Soft);
            caution = Caption(this,"",Gold,14,true);
            start = Caption(this,"",Ink.Text);
            boots = Caption(this,"",Ink.Text);
            substitution = Caption(this,"",Soft,13);
            itemTitle = Caption(this,"",Ink.Text,16,true);

            for (int i = 0; i < slots.Length; ++i)
            {
                int index = i;
                var slot = slots[i] = Add(this,new Slot(data, i));
                slot.Click += (s,e) => { if (index < steps.Length) Inspect(steps[index]); };
            }

            alternative = Btn(this,"看备选",CycleOption);
            buy = Btn(this,"标记已购",() => {
                CancelReset();
                if (selected != null && selected.Id > 0) ToggleBought?.Invoke(selected.Id);
            });
            clear = Btn(this,"清空已购",() => {
                if (!confirming)
                {
                    confirming = true;
                    clear.Text = "确认清空";
                    clear.ForeColor = Alert;
                    return;
                }
                CancelReset();
                ResetBought?.Invoke();
            });
            clear.Leave += (s,e) => CancelReset();
            hint.SetToolTip(clear,"点击两次清空本局的购买记录，不影响游戏。");
            buy.FlatAppearance.MouseOverBackColor = Gold;
            buy.FlatAppearance.MouseDownBackColor = Soft;
            Add(this,detail).AccessibleName = "装备说明与小件";
            Add(this,guide).AccessibleName = "海克斯组合列表";
            Size = new Size(D(912),D(530));
            Arrange();
            ResumeLayout(true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) hint.Dispose();
            base.Dispose(disposing);
        }

        private void CancelReset()
        {
            confirming = false;
            clear.Text = "清空已购";
            clear.ForeColor = Soft;
        }

        private static string Or(string value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        private void SetLabel(Label label, string value)
        {
            label.Text = value ?? "";
            hint.SetToolTip(label,label.Text);
        }

        internal void Present(int heroId, int[] held, GearPlan plan, int focus)
        {
            int[] confirmed = (held ?? new int[0]).Where(id => id > 0).Distinct().ToArray();
            bool changed = hero == null || hero.Id != heroId || !confirmed.SequenceEqual(this.held);
            bool refresh = changed || mode != focus;
            if (changed)
            {
                this.held = confirmed;
                hero = Book.Heroes.FirstOrDefault(x => x.Id == heroId);
                pairs = hero == null ? new ComboRow[0] :
                    (ComboGuide.Build(heroId, (int[])confirmed.Clone()) ?? new ComboRow[0])
                        .Where(x => x != null).ToArray();
                UpdateGuide();
            }
            mode = focus;
            this.plan = plan ?? new GearPlan();
            steps = (this.plan.Steps ?? new GearStep[0]).Where(x => x != null && x.Id > 0).Take(6).ToArray();
            options = (this.plan.Options ?? new GearStep[0]).Where(x => x != null && x.Id > 0 &&
                steps.All(y => y.Id != x.Id)).GroupBy(x => x.Id).Select(x => x.First()).ToArray();
            fate = confirmed.Contains(Fate);
            first = !fate ? null : steps.FirstOrDefault(x => x.Locked)
                ?? steps.FirstOrDefault(x => GearCatalog.Legendary(x.Id));
            next = steps.FirstOrDefault(x => !x.Bought && x.Name == this.plan.Next)
                ?? steps.FirstOrDefault(x => !x.Bought);
            int oldId = selected == null ? 0 : selected.Id;
            GearStep keep = !refresh ? steps.Concat(options).FirstOrDefault(x => x.Id == oldId) : null;
            if (keep != null && selected.Bought != keep.Bought) keep = null;

            string names = string.Join("、",confirmed.Select(id => Book.Augments.FirstOrDefault(a => a.Id == id))
                .Where(a => a != null).Select(a => a.Name));
            SetLabel(route, (hero == null ? "未选择英雄" : hero.Name + "出装") + "   /   " + Or(this.plan.Summary,"路线建议"));
            SetLabel(cards, confirmed.Length == 0 ? "未选海克斯 · 展示英雄常规出装与热门双卡"
                : "已选  " + Or(names,Or(this.plan.Cards,"暂无可用卡名")));
            cards.ForeColor = confirmed.Length == 0 ? Soft : Mint;
            SetLabel(goal,Or(this.plan.Next,next != null ? next.Name : steps.Length == 0 ? "暂无出装建议" : "已完成规划"));
            SetLabel(advice,Or(this.plan.Reason,Or(next?.Reason,"仅记录你的选择，不会操作游戏")));
            SetLabel(caution, fate ? "命运之武器   ·   " +
                (first == null ? "首件传说无法售出" : (first.Locked ? "已锁定 " : "首件传说建议 ") + first.Name + "，无法售出")
                : Or(this.plan.Warning,"路线按离线快照推导，单件数据不代表整套胜率"));
            SetLabel(start,Or(this.plan.Start,"暂无出门样本"));
            SetLabel(boots,Or(this.plan.Boots,"暂无鞋子样本"));
            SetLabel(substitution, Or(this.plan.Alternative, Or(next?.Alternative,
                options.Length == 0 ? "暂无备选" : string.Join("、",options.Select(x => x.Name)))));
            for (int i = 0; i < filters.Length; i++) Mark(filters[i],i == focus);
            clear.Visible = clear.Enabled = steps.Any(x => x.Bought);
            alternative.Visible = alternative.Enabled = options.Length > 0;
            Inspect(keep ?? next ?? steps.FirstOrDefault() ?? options.FirstOrDefault(), !refresh && keep != null);
            Invalidate(true);
        }

        private static string StepName(GearStep s)
        {
            return s == null ? "" : Or(s.Name,"装备 " + s.Id);
        }

        private void CycleOption()
        {
            if (options.Length == 0) return;
            int index = Array.IndexOf(options, selected);
            Inspect(options[(index + 1) % options.Length]);
        }

        private void Inspect(GearStep step, bool preserve = false)
        {
            if (!preserve) CancelReset();
            selected = step;
            for (int i = 0; i < slots.Length; i++)
            {
                var item = i < steps.Length ? steps[i] : null;
                var slot = slots[i];
                slot.Set(item,item != null && step == item,item != null && item == next);
                hint.SetToolTip(slot,item == null ? "" : item.Name + "\n" + item.Reason);
            }

            bool bought = step != null && step.Bought;
            int option = Array.IndexOf(options,step);
            alternative.Text = option < 0 ? "看备选 " + options.Length : "备选 " + (option+1) + "/" + options.Length;
            hint.SetToolTip(alternative, "逐件查看备选，点击上方六格返回路线。");
            SetLabel(itemTitle, step == null ? "出装说明" : (option < 0 ? "" : "备选 · ") + StepName(step));
            buy.Visible = buy.Enabled = step != null && (bought || steps.Count(x => x.Bought) < 6);
            buy.BackColor = bought ? Gold : Mint;
            buy.ForeColor = Night;
            buy.Text = bought ? "撤销误记" : "标记已购";
            hint.SetToolTip(buy,"仅更正本机记录，不会购买或出售游戏装备。");

            detail.Begin();
            if (step != null)
            {
                if (step.Locked)
                    detail.Field("已锁定","命运之武器无法售出。撤销仅用于更正误记。",Gold);
                detail.Field("小件",Or(step.Parts, "暂无合成路径"),Mint);
                detail.Field("理由",Or(step.Reason,step.Stage),Ink.Text);
                detail.Field("备选",step.Alternative,Gold);
                detail.Field("样本",step.Evidence,Soft);
                detail.Field("阶段",step.Stage,Soft);
            }
            if (fate)
                detail.Field("机制","第一件传说装备成为命运之武器，无法售出。你造成伤害后 3 秒内该英雄阵亡，武器获得属性提升。",Gold);
            detail.Field("注意",plan.Warning,Gold);
            detail.Field("下一件",plan.Next,Ink.Text);
            detail.Field("依据",plan.Reason,Soft);
            detail.Field("替换",plan.Alternative,Ink.Text);
            detail.Field("路线",plan.Summary,Mint);
            detail.Field("统计",plan.Evidence,Soft);
            detail.Field("出门",plan.Start,Ink.Text);
            detail.Field("鞋子",plan.Boots,Ink.Text);
            detail.Field("已选",plan.Cards,Soft);
            detail.Field("说明","价格与小件为快照参考，以游戏商店为准。已购只作本机标记。",Soft);
            detail.End(preserve);
            Invalidate();
        }

        private void UpdateGuide()
        {
            guide.Begin();
            guideSource = held.Length == 0 ? "英雄热门双卡   ·   已选后查看可补组合" :
                pairs.Length == 0 ? "当前英雄暂无已选搭配" :
                pairs.All(IsExternal) ? "其他英雄参考   ·   本英雄无记录，不列胜率" :
                pairs.All(r => r.Count == 0) ? "流派参考   ·   无双卡样本，不列胜率" :
                "已选联动   ·   双卡胜率仅对应这一对";
            if (pairs.Length == 0)
            {
                guide.Field("",hero == null ? "请先选择英雄。" : "当前没有可展示的双卡或流派记录。",Soft);
            }
            foreach (var row in pairs)
            {
                bool near = held.Contains(row.A) || held.Contains(row.B);
                string badge = IsExternal(row) ? "跨英雄" : row.Count == 0 ? "流派" :
                    row.Complete ? "已成型" : near ? "可补" : "热门";
                Color tone = row.Count == 0 ? Gold : row.Complete ? Mint : near ? Gold : Soft;
                guide.Heading(badge,Or(row.Title,"双卡组合"),tone);
                guide.Field("",Or(row.Detail,row.Count > 0 ? "双卡胜率 " + Rate(row.Win) + "   " +
                    Sample(row.Count) : "流派思路 · 无双卡样本"),row.Count > 0 ? Mint : Gold);
                guide.Field("",row.Note,Soft,13);
                guide.Divider();
            }
            guide.End(false);
        }

        private static bool IsExternal(ComboRow row)
        {
            return (row.Detail ?? "").Contains("其他英雄参考");
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (clear != null) Arrange();
        }

        internal void Arrange()
        {
            int w = Math.Max(1,Units(Width)), h = Math.Max(1,Units(Height));
            int extra = Math.Max(0, Math.Min(190,h-530));
            split = Math.Max(1, w - Math.Max(314, w*37/100) - 12);
            top = 72 + extra/16;
            band = 158 + extra/5;
            tiles = 108 + extra/7;
            inner = top + band + tiles + 16;
            int fw = Math.Max(52,Math.Min(79,(w-466)/5));
            int fx = w - fw*5 - 10;
            Put(route,76,(top-66)/2+4,Math.Max(1,fx-84),26);
            Put(cards,76,(top-66)/2+31,Math.Max(1,fx-84),23);
            for (int i=0;i<filters.Length;i++) Put(filters[i], fx+i*fw,(top-44)/2,fw-4,36);

            int margin = (band-158)/5;
            int y = top + 8 + margin;
            Put(goal,142,y,Math.Max(1,split-156),30);
            Put(advice,84,y+32,Math.Max(1,split-98),23);
            Put(caution,16,y+60+margin,Math.Max(1,split-32),24);
            int half = split*57/100;
            y = top + band - 58 - margin;
            Put(start,59,y,Math.Max(1,half-64),24);
            Put(boots,half+47,y,Math.Max(1,split-half-60),24);
            Put(substitution,59,y+25,Math.Max(1,split-75),22);
            for (int i=0;i<6;i++)
            {
                int left = (split+5)*i/6;
                int right = (split+5)*(i+1)/6;
                Put(slots[i],left,top+band+8,Math.Max(1,right-left-5),tiles);
            }
            Put(itemTitle,16,inner+6,Math.Max(1,split-315),36);
            Put(alternative,split-282,inner+8,87,32);
            Put(clear,split-189,inner+8,82,32);
            Put(buy,split-101,inner+8,89,32);
            Put(detail,12,inner+50,Math.Max(1,split-20),Math.Max(1,h-inner-55));
            Put(guide,split+23,top+69,Math.Max(1,w-split-30),Math.Max(1,h-top-76));
            Invalidate(true);
        }

        private static Rectangle Box(int x, int y, int w, int h)
        {
            return new Rectangle(D(x),D(y),D(Math.Max(0,w)),D(Math.Max(0,h)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (clear == null) return;
            Graphics g = e.Graphics;
            int w = Units(Width), h = Units(Height);
            Fill(g,Ink.Panel,Box(0,0,w,top-8));
            Fill(g,Mint,Box(0,0,3,top-8));
            if (hero != null) Avatar(g,hero.Id,Box(16,(top-52)/2,44,44));
            Fill(g,Ink.Panel,Box(0,top,split,band));
            int margin = (band-158)/5;
            int y = top+8+margin;
            Fill(g,Sea,Box(0,top,split,62+margin));
            Fill(g,Selected,Box(13,y,56,54));
            if (next != null) data?.DrawIcon(g,next.Id,Box(15,y+1,52,52));
            Write(g,next == null && steps.Length > 0 ? "路线" : "下一件",Box(84,y,56,30),Mint,15,true);
            Fill(g,fate ? Brass : Ink.Panel,Box(0,y+57+margin,split,30));
            y = top + band - 58 - margin;
            Write(g,"出门",Box(16,y,40,24),Mint,14,true);
            Write(g,"鞋子",Box(split*57/100+4,y,40,24),Mint,14,true);
            Write(g,"备选",Box(16,y+25,40,22),Gold,14,true);
            Fill(g,Ink.Panel,Box(0,inner,split,h-inner));
            Fill(g,Stroke,Box(12,inner+45,split-24,1));
            if (!clear.Visible) Write(g,"已购 0/6",Box(split-178,inner+8,78,32),Soft,13);
            if (!buy.Visible) Write(g,selected == null ? "暂无装备" : "六格已满",
                Box(split-94,inner+8,87,32),Soft,13);

            int x = split+12, rw = w-x;
            Fill(g,Ink.Panel,Box(x,top,rw,h-top));
            Gem(g,Box(x+16,top+12,22,22),Gold);
            Write(g,"海克斯组合",Box(x+48,top+6,rw-140,32),Ink.Text,19,true);
            Write(g,pairs.Length + " 组",Box(w-90,top+6,72,32),Mint,15,true,true);
            Write(g,guideSource,Box(x+16,top+37,rw-28,22),Soft,13);
            Fill(g,Stroke,Box(x+14,top+64,rw-28,1));
        }

        private sealed class Slot : Button
        {
            private readonly ArsenalData data;
            private readonly int number;
            private GearStep item;
            private bool picked, target, over;

            internal Slot(ArsenalData data, int index)
            {
                this.data = data;
                number = index+1;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                DoubleBuffered = ResizeRedraw = true;
                Cursor = Cursors.Hand;
            }

            internal void Set(GearStep value, bool selected, bool next)
            {
                item = value;
                picked = selected;
                target = next;
                Enabled = item != null;
                AccessibleName = "第 " + number + " 格 " + StepName(item) +
                    (item != null && item.Bought ? " 已购" : "");
                Invalidate();
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); over = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = false; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color tone = item != null && item.Locked ? Gold : Mint;
                g.Clear(picked ? Selected : over && Enabled ? Hot : Ink.Panel);
                int wide = Units(Width), tall = Units(Height);
                if (picked || Focused)
                {
                    using (var p = new Pen(Focused ? Gold : tone,Math.Max(1,D(2))))
                        g.DrawRectangle(p,1,1,Math.Max(1,Width-3),Math.Max(1,Height-3));
                }
                Write(g,number.ToString("00"),Box(7,3,24,20),Soft,12,true);
                if (item == null) return;
                string state = item.Locked ? "已锁定" : item.Bought ? "已购" : target ? "下一件" : "";
                Write(g,state,Box(26,3,wide-32,20),tone,12,true,true);
                int size = Math.Min(58,Math.Min(wide-12,tall-67));
                if (size > 0) data?.DrawIcon(g,item.Id,Box((wide-size)/2,24,size,size));
                var area = Box(4,26+size,wide-8,tall-29-size);
                var flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                    TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis;
                var font = Face(wide < 100 ? 13 : 14,true);
                int th = TextRenderer.MeasureText(g,item.Name,font,area.Size,flags).Height;
                area.Y += Math.Max(0,(area.Height-th)/2);
                TextRenderer.DrawText(g,item.Name,font,area,Ink.Text,flags);
            }
        }

        // Height is measured with the same font and flags used for painting. Both
        // variable-length planner prose and combo notes remain scrollable at any DPI.
        private sealed class ScrollText : Control
        {
            private sealed class Line
            {
                internal string Key, Value;
                internal Color Color;
                internal int Size, Y, Height;
                internal bool Title;
            }

            private readonly List<Line> lines = new List<Line>();
            private readonly Rail bar = new Rail();
            private bool measure = true;
            private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                TextFormatFlags.WordBreak | TextFormatFlags.PreserveGraphicsClipping;

            internal ScrollText()
            {
                BackColor = Ink.Panel;
                DoubleBuffered = ResizeRedraw = TabStop = true;
                Controls.Add(bar);
                bar.Dock = DockStyle.Right;
                bar.ValueChanged += (s,e) => Invalidate();
            }

            internal void Begin() { lines.Clear(); }
            internal void Field(string key,string text,Color color,int size = 14)
            {
                if (!string.IsNullOrWhiteSpace(text))
                    lines.Add(new Line { Key=key, Value=text.Trim(), Size=size, Color=color });
            }
            internal void Heading(string key,string text,Color color)
            {
                lines.Add(new Line { Key=key, Value=text, Size=15, Title=true, Color=color });
            }
            internal void Divider() { lines.Add(new Line()); }
            internal void End(bool preserve)
            {
                if (!preserve) bar.Value = 0;
                measure = true;
                Invalidate();
            }

            protected override void OnResize(EventArgs e) { base.OnResize(e); measure = true; }
            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); }
            protected override void OnMouseWheel(MouseEventArgs e)
            {
                bar.Value -= Math.Sign(e.Delta)*D(61);
            }
            protected override bool IsInputKey(Keys key)
            {
                return key==Keys.Up || key==Keys.Down || key==Keys.PageUp || key==Keys.PageDown
                    || key==Keys.Home || key==Keys.End || base.IsInputKey(key);
            }
            protected override void OnKeyDown(KeyEventArgs e)
            {
                switch (e.KeyCode)
                {
                    case Keys.Up: bar.Value -= D(25); break;
                    case Keys.Down: bar.Value += D(25); break;
                    case Keys.PageUp: bar.Value -= Height; break;
                    case Keys.PageDown: bar.Value += Height; break;
                    case Keys.Home: bar.Value = 0; break;
                    case Keys.End: bar.Value = bar.Maximum; break;
                    default: base.OnKeyDown(e); return;
                }
                e.Handled = true;
            }

            private int LeftEdge(Line l) { return D(l.Key.Length == 0 ? 5 : 63); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                int right = Width - bar.Width - D(5);
                if (right < D(100) || Height < 1) return;
                if (measure)
                {
                    int y = D(3);
                    foreach (var l in lines)
                    {
                        l.Y = y;
                        l.Height = l.Value == null ? D(13) : Math.Max(D(l.Title ? 22 : 18),
                            TextRenderer.MeasureText(g,l.Value,Face(l.Size,l.Title),
                            new Size(right-LeftEdge(l),int.MaxValue),Flags).Height);
                        y += l.Height + D(6);
                    }
                    bar.Maximum = Math.Max(0,y-1);
                    bar.LargeChange = Height;
                    bar.Visible = y > Height;
                    bar.Value = bar.Value;
                    measure = false;
                }
                foreach (var l in lines)
                {
                    int y = l.Y - bar.Value;
                    if (y+l.Height <= 0) continue;
                    if (y >= Height) break;
                    if (l.Value == null)
                    {
                        Fill(g,Stroke,new Rectangle(D(5),y+D(4),right-D(5),Math.Max(1,D(1))));
                        continue;
                    }
                    if (Height-y < D(l.Title ? 22 : 20)) break;
                    if (l.Title)
                    {
                        var r = new Rectangle(D(4),y,D(51),D(22));
                        Fill(g,l.Color == Gold ? Brass : l.Color == Mint ? Selected : Hot,r);
                        TextRenderer.DrawText(g,l.Key,Face(13,true),r,l.Color,TextFormatFlags.NoPadding |
                            TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
                    }
                    else if (l.Key != "")
                        Write(g,l.Key,new Rectangle(D(4),y,D(56),D(20)),Soft,13,true);
                    int left = LeftEdge(l);
                    TextRenderer.DrawText(g,l.Value,Face(l.Size,l.Title),
                        new Rectangle(left,y,right-left,Math.Min(Height-y,l.Height)),
                        l.Title ? Ink.Text : l.Color,Flags | TextFormatFlags.TextBoxControl);
                }
            }
        }
    }
}
