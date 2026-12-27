using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Entry = HexDesk.ArsenalData.Entry;
using Kind = HexDesk.ArsenalData.Kind;

namespace HexDesk
{
    public sealed class ArsenalPanel : UserControl
    {
        private static readonly Color Night = Color.FromArgb(12, 19, 31), Surface = Color.FromArgb(19, 32, 50),
            Stroke = Color.FromArgb(39, 59, 82), Active = Color.FromArgb(23, 67, 68),
            Mint = Color.FromArgb(89, 227, 197), Gold = Color.FromArgb(245, 210, 145),
            Pale = Color.FromArgb(239, 245, 251), Soft = Color.FromArgb(167, 188, 208);
        private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding
            | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
        private const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding
            | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
        private string assetDir;
        private readonly string optionFile;
        internal void RefreshRank(ArsenalData source,int id,int[] owned)
        {
            assetDir=RankData.Arsenal;
            if(data!=null) data.UseSource(source);
            heroId=0;
            Sync(id,owned);
        }
        private readonly Label context = new Label(), footer = new Label(), prompt = new Label(), count = new Label();
        private readonly TextBox search = new TextBox();
        private readonly ListBox listing = new ListBox();
        private readonly Button[] tabs = new Button[5];
        private readonly Button clear, priority, rarity;
        private readonly Reader reader;
        private readonly string[] queries = new string[5];
        private Font small, bold, heading, body;
        private float scale = 1;
        private ArsenalData data;
        private List<Entry> entries = new List<Entry>();
        private int currentTab, filter, heroId;
        private int[] selected = new int[0];
        private bool prefer = true, updating, ready, persistError;
        private string error;

        public ArsenalPanel() : this(RankData.Arsenal,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HexDesk", "arsenal.options")) { }

        internal ArsenalPanel(string assets, string options)
        {
            assetDir = assets;
            optionFile = options;
            LoadOptions();
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Night;
            ForeColor = Pale;
            DoubleBuffered = true;
            SuspendLayout();
            reader = new Reader(this) { BackColor = Surface, TabStop = true, AccessibleName = "详细资料" };
            foreach (var label in new[] { context, footer, prompt, count })
            {
                label.TextAlign = ContentAlignment.MiddleLeft;
                label.AutoEllipsis = true;
                label.UseMnemonic = false;
                label.ForeColor = Soft;
                Controls.Add(label);
            }
            context.ForeColor = Gold;
            count.ForeColor = Mint;
            count.TextAlign = ContentAlignment.MiddleRight;
            var captions = new[] { "核心路线", "热门装备", "双卡组合", "出装推导", "海克斯词典" };
            for (int i = 0; i < tabs.Length; i++)
            {
                int tab = i;
                tabs[i] = MakeButton(captions[i], () => Switch(tab));
            }
            priority = MakeButton("", () => { prefer = !prefer; SaveOptions(); Populate(); });
            rarity = MakeButton("", () => { filter = (filter + 1) % 4; SaveOptions(); FilterRows(); });
            prompt.Text = "检索";
            search.Name = "ArsenalSearch";
            search.MaxLength = 100;
            search.BorderStyle = BorderStyle.FixedSingle;
            search.ForeColor = Pale;
            search.BackColor = Stroke;
            search.AccessibleName = "在当前分类中搜索名称和说明";
            search.TextChanged += (s, e) => { if (!updating) FilterRows(); };
            search.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Escape) { search.Clear(); e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.Enter) { listing.Focus(); e.SuppressKeyPress = true; }
            };
            Controls.Add(search);
            clear = MakeButton("清空", () => { search.Clear(); search.Focus(); });
            listing.Name = "ArsenalResults";
            listing.AccessibleName = "匹配条目";
            listing.DrawMode = DrawMode.OwnerDrawFixed;
            listing.IntegralHeight = false;
            listing.BorderStyle = BorderStyle.None;
            listing.BackColor = Surface;
            listing.ForeColor = Pale;
            listing.DrawItem += DrawResult;
            listing.SelectedIndexChanged += (s, e) => { if (!updating) ShowDetail(); };
            Controls.Add(listing);
            Controls.Add(reader);
            ready = true;
            FitLayout();
            RefreshButtons();
            ResumeLayout(true);
        }

        private Button MakeButton(string title, Action run)
        {
            var b = new Button { Text = title, FlatStyle = FlatStyle.Flat, BackColor = Surface,
                ForeColor = Soft, Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Stroke;
            b.Click += (s, e) => run();
            Controls.Add(b);
            return b;
        }

        private void LoadOptions()
        {
            try
            {
                if (!File.Exists(optionFile)) return;
                var parts = File.ReadAllText(optionFile).Split(',');
                int tab, grade;
                if (parts.Length != 3 || !int.TryParse(parts[0], out tab) || tab < 0 || tab > 4
                    || !int.TryParse(parts[2], out grade) || grade < 0 || grade > 3
                    || (parts[1] != "0" && parts[1] != "1")) return;
                currentTab = tab;
                prefer = parts[1] == "1";
                filter = grade;
            }
            catch (IOException) { persistError = true; }
            catch (UnauthorizedAccessException) { persistError = true; }
        }

        private void SaveOptions()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(optionFile));
                File.WriteAllText(optionFile, currentTab + "," + (prefer ? "1" : "0") + "," + filter);
                persistError = false;
            }
            catch (IOException) { persistError = true; }
            catch (UnauthorizedAccessException) { persistError = true; }
        }

        public void Sync(int heroId, int[] owned)
        {
            var ids = (owned ?? new int[0]).Distinct().OrderBy(i => i).ToArray();
            if (heroId == this.heroId && selected.SequenceEqual(ids) && data != null && error == null) return;
            this.heroId = heroId;
            selected = ids;
            error = null;
            var hero = Book.Heroes.FirstOrDefault(x => x.Id == heroId);
            var names = ids.Select(i => Book.Augments.FirstOrDefault(x => x.Id == i))
                .Select(x => x == null ? "未知卡" : x.Name);
            context.Text = hero == null ? "请先在海克斯对比页选择英雄" :
                hero.Name + "    /    " + (ids.Length == 0 ? "未选海克斯" : "已选  " + string.Join("、", names));
            try
            {
                if (data == null) data = new ArsenalData(assetDir);
                if (hero == null || !data.Select(heroId, ids)) error = "暂无此英雄的资料，请重新选择英雄。";
            }
            catch (Exception) { Unavailable(); }
            Populate();
        }

        private void Unavailable()
        {
            if (data != null) data.Dispose();
            data = null;
            error = "离线装备数据缺失、损坏或版本不一致，请检查 ARAMKit 数据库。";
        }

        private void Switch(int tab)
        {
            if (tab == currentTab) return;
            queries[currentTab] = search.Text;
            currentTab = tab;
            updating = true;
            search.Text = queries[tab] ?? "";
            updating = false;
            SaveOptions();
            Populate();
        }

        private void Populate()
        {
            entries.Clear();
            if (data != null && error == null)
            {
                try { entries = data.Entries(currentTab, prefer); }
                catch (Exception) { Unavailable(); }
            }
            FilterRows();
        }

        private void RefreshButtons()
        {
            for (int i = 0; i < tabs.Length; i++)
            {
                tabs[i].BackColor = currentTab == i ? Active : Surface;
                tabs[i].ForeColor = currentTab == i ? Mint : Soft;
            }
            priority.Text = prefer ? "已选优先  ✓" : "默认排序";
            priority.ForeColor = prefer ? Mint : Soft;
            rarity.Visible = currentTab == 4;
            rarity.Text = new[] { "全部品质", "银", "金", "棱彩" }[filter] + "  ↻";
            Arrange();
        }

        private void FilterRows()
        {
            RefreshButtons();
            string query = search.Text.Trim();
            var matches = entries.Where(x => (currentTab != 4 || filter == 0 || x.Rarity == filter)
                && x.Contains(query)).ToArray();
            updating = true;
            listing.BeginUpdate();
            try
            {
                listing.Items.Clear();
                listing.Items.AddRange(matches);
                if (matches.Length != 0) listing.SelectedIndex = 0;
            }
            finally { listing.EndUpdate(); updating = false; }
            int matched = matches.Count(x => x.Match > 0);
            count.Text = matches.Length + " 条" + (selected.Length > 0 ? "  ·  关联 " + matched : "");
            footer.Text = (persistError ? "选项未保存  ·  " : "") + "ARAMKit " + Book.Patch + "  /  " + Book.Date
                + "    " + (currentTab == 0 ? "仅统计已成型路线。关联按装备交集推导，胜率不随已选改变。"
                : currentTab == 1 ? "单件按选取率排列。已选关联仅影响排序，胜率为英雄单件汇总。"
                : currentTab == 2 ? "双卡按实际样本展示。没有单件装备与单卡的联合统计。"
                : currentTab == 3 ? "按同分段路线和机制推导，不代表卡装联合胜率。"
                : "可检索效果关键词。单卡胜率按当前英雄的全部轮次汇总。");
            ShowDetail();
        }

        private void ShowDetail()
        {
            reader.Set(listing.SelectedItem as Entry, error ?? (entries.Count == 0
                ? "暂无可用记录" : "没有匹配条目，请清空搜索或调整品质筛选。"));
        }

        private void DrawResult(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= listing.Items.Count) return;
            var entry = (Entry)listing.Items[e.Index];
            var r = e.Bounds;
            bool chosen = (e.State & DrawItemState.Selected) != 0;
            using (var fill = new SolidBrush(chosen ? Active : Surface)) e.Graphics.FillRectangle(fill, r);
            using (var line = new Pen(Stroke)) e.Graphics.DrawLine(line, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
            if (chosen) using (var brush = new SolidBrush(Mint))
                e.Graphics.FillRectangle(brush, r.Left, r.Top, D(3), r.Height);
            int x = r.Left + D(12);
            if (entry.Icons != null && entry.Icons.Length > 0 && data != null)
            {
                data.DrawIcon(e.Graphics, entry.Icons[0], new Rectangle(x, r.Top + D(8), D(21), D(21)));
                x += D(27);
            }
            TextRenderer.DrawText(e.Graphics, (entry.Match > 0 ? "◆ " : "") + entry.Title, bold,
                new Rectangle(x, r.Top + D(6), r.Right - x - D(6), D(24)),
                entry.Match > 0 ? Gold : chosen ? Mint : Pale, One);
            TextRenderer.DrawText(e.Graphics, entry.Sub, small, new Rectangle(r.Left + D(12),
                r.Top + D(31), r.Width - D(17), D(22)), Soft, One);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private int D(int value) { return (int)Math.Round(value * scale); }
        internal void FitLayout()
        {
            if (!ready) return;
            scale = Ink.Scale;
            // Controls may retain an equal Font after assignment, including across
            // WM_DPICHANGED_AFTERPARENT. Borrow stable pixel fonts from Ink.
            body = Ink.Face(14);
            small = Ink.Face(13);
            bold = Ink.Face(14,true);
            heading = Ink.Face(19,true);
            Font = body;
            foreach (var button in Controls.OfType<Button>()) button.Font = bold;
            context.Font = bold;
            footer.Font = count.Font = small;
            listing.ItemHeight = D(59);
            Arrange();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            FitLayout();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (ready) Arrange(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var brush = new SolidBrush(Stroke))
                e.Graphics.FillRectangle(brush, search.Left - D(2), D(42), search.Width + D(4), D(30));
        }

        private void Arrange()
        {
            int w = Width, gap = D(8), left = Math.Max(D(260), Math.Min(D(390), w * 39 / 100));
            int step = (w - D(126)) / 5;
            for (int i = 0; i < tabs.Length; i++)
                tabs[i].SetBounds(i * step, 0, Math.Max(1, step - D(4)), D(36));
            priority.SetBounds(w - D(118), 0, D(118), D(36));
            prompt.SetBounds(0, D(42), D(36), D(30));
            int clearX = left - D(54);
            search.SetBounds(D(38), D(45), Math.Max(1, clearX - D(44)), D(26));
            clear.SetBounds(clearX, D(43), D(54), D(28));
            rarity.SetBounds(left + gap, D(43), D(104), D(28));
            int start = left + gap + (currentTab == 4 ? D(110) : 0);
            context.SetBounds(start, D(42), Math.Max(0, w - start - D(125)), D(30));
            count.SetBounds(w - D(125), D(42), D(125), D(30));
            int h = Math.Max(1, Height - D(110));
            listing.SetBounds(0, D(78), left, h);
            reader.SetBounds(left + gap, D(78), Math.Max(1, w - left - gap), h);
            footer.SetBounds(0, Height - D(30), w, D(30));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ready = false;
                if (data != null) data.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class Reader : Control
        {
            private readonly ArsenalPanel host;
            private readonly VScrollBar scroll = new VScrollBar();
            private List<ArsenalData.Line> lines = new List<ArsenalData.Line>();
            private readonly List<Rectangle> boxes = new List<Rectangle>();
            private readonly List<Rectangle> metrics = new List<Rectangle>();
            private int D(int n) { return host.D(n); }

            internal Reader(ArsenalPanel host)
            {
                this.host = host;
                DoubleBuffered = ResizeRedraw = true;
                scroll.Dock = DockStyle.Right;
                scroll.ValueChanged += (s, e) => Invalidate();
                Controls.Add(scroll);
            }

            internal void Set(Entry entry, string message)
            {
                scroll.Value = 0;
                lines = entry == null ? new List<ArsenalData.Line> {
                    new ArsenalData.Line { Text = message, Kind = Kind.Muted } } : entry.Lines;
                AccessibleDescription = string.Join("\n", lines.Select(l => l.Text + (l.Metrics == null ? "" : "    " + l.Metrics)));
                Measure();
            }

            private Font Face(Kind kind)
            {
                return kind == Kind.Heading ? host.heading : kind == Kind.Section ? host.bold :
                    kind == Kind.Muted ? host.small : host.body;
            }

            private int IconSize(ArsenalData.Line line)
            {
                return line.Icons == null || line.Icons.Length == 0 ? 0 :
                    line.Kind == Kind.Highlight || line.Kind == Kind.Heading ? D(34) : D(24);
            }

            private void Measure()
            {
                boxes.Clear();
                metrics.Clear();
                int y = D(12);
                foreach (var line in lines)
                {
                    if (line.Kind == Kind.Section) y += D(8);
                    int size = IconSize(line);
                    int x = D(15) + (size == 0 ? 0 : (size + D(3)) * line.Icons.Length + D(6));
                    int w = Math.Max(1, Width - x - scroll.Width - D(12));
                    var metric = Rectangle.Empty;
                    if (line.Metrics != null)
                    {
                        int right = Width - scroll.Width - D(12);
                        int column = TextRenderer.MeasureText(line.Metrics, host.small,
                            new Size(int.MaxValue, int.MaxValue), One).Width + D(2);
                        if (w >= column + D(92))
                        {
                            w -= column + D(6);
                            metric = new Rectangle(right - column, y, column, D(22));
                        }
                        else metric = new Rectangle(D(15), y, right - D(15), D(22));
                    }
                    int h = TextRenderer.MeasureText(line.Text, Face(line.Kind), new Size(w, int.MaxValue), Wrap).Height;
                    h = Math.Max(h, size);
                    boxes.Add(new Rectangle(x, y, w, h));
                    if (!metric.IsEmpty && metric.Left == D(15))
                    {
                        metric.Y += h;
                        h += metric.Height;
                    }
                    metrics.Add(metric);
                    y += h + D(8);
                }
                y += D(8);
                scroll.Maximum = Math.Max(0, y - 1);
                scroll.LargeChange = Math.Max(1, Height);
                scroll.SmallChange = D(32);
                scroll.Visible = y > Height;
                MoveTo(scroll.Value);
                Invalidate();
            }

            private void MoveTo(int y)
            {
                scroll.Value = Math.Max(0, Math.Min(y, scroll.Maximum - scroll.LargeChange + 1));
            }
            protected override void OnResize(EventArgs e) { base.OnResize(e); if (host != null) Measure(); }
            protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
            protected override void OnMouseWheel(MouseEventArgs e) { MoveTo(scroll.Value - Math.Sign(e.Delta) * D(85)); }
            protected override bool IsInputKey(Keys k)
            {
                return k == Keys.Up || k == Keys.Down || k == Keys.Home || k == Keys.End
                    || k == Keys.PageUp || k == Keys.PageDown || base.IsInputKey(k);
            }
            protected override void OnKeyDown(KeyEventArgs e)
            {
                switch (e.KeyCode)
                {
                    case Keys.Up: MoveTo(scroll.Value - D(32)); break;
                    case Keys.Down: MoveTo(scroll.Value + D(32)); break;
                    case Keys.PageUp: MoveTo(scroll.Value - Height); break;
                    case Keys.PageDown: MoveTo(scroll.Value + Height); break;
                    case Keys.Home: MoveTo(0); break;
                    case Keys.End: MoveTo(scroll.Maximum); break;
                    default: base.OnKeyDown(e); break;
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                for (int i = 0; i < boxes.Count; i++)
                {
                    var r = boxes[i];
                    r.Offset(0, -scroll.Value);
                    var line = lines[i];
                    if (line.Metrics != null)
                    {
                        var m = metrics[i];
                        m.Offset(0, -scroll.Value);
                        TextRenderer.DrawText(e.Graphics, line.Metrics, host.small, m, Soft, One | TextFormatFlags.Right);
                    }
                    if (r.Bottom < 0 || r.Top > Height) continue;
                    int size = IconSize(line);
                    if (size > 0 && host.data != null)
                    {
                        int x = D(15);
                        foreach (var icon in line.Icons)
                        {
                            host.data.DrawIcon(e.Graphics, icon, new Rectangle(x, r.Top, size, size));
                            x += size + D(3);
                        }
                    }
                    Color color = line.Kind == Kind.Section ? Gold : line.Kind == Kind.Highlight ? Mint :
                        line.Kind == Kind.Muted ? Soft : line.Kind == Kind.Warn ? Color.LightSalmon : Pale;
                    TextRenderer.DrawText(e.Graphics, line.Text, Face(line.Kind), r, color, Wrap);
                }
            }
        }
    }
}
