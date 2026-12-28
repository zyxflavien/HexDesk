using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace HexDesk
{
    public sealed partial class ReviewPanel : UserControl
    {
        public event Action<int> HeroRequested;

        static readonly Color Night = Color.FromArgb(12,19,31), Card = Color.FromArgb(19,32,50),
            InkText = Color.FromArgb(239,245,251), Muted = Color.FromArgb(167,188,208),
            Mint = Color.FromArgb(89,227,197), Gold = Color.FromArgb(245,210,145),
            Raised = Color.FromArgb(33,54,76), Selected = Color.FromArgb(23,67,68);

        readonly Dictionary<int, Hero> heroes;
        readonly Dictionary<int, Aug> augs;
        readonly Font face;
        readonly Label status, context;
        readonly Button[] tabs = new Button[4];
        readonly Panel pages;
        readonly Control[] views;
        readonly string historyPath;
        int heroId;
        int[] owned = new int[0], visible = new int[0];
        readonly List<int> manual = new List<int>();
        DataGridView pool, bench;
        TextBox findHero, pickInfo;
        ComboBox sort;
        bool rebuilding;

        public ReviewPanel() : this(Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "HexDesk", "reviews-v1.json")) { }

        internal ReviewPanel(string path)
        {
            historyPath = path;
            heroes = Book.Heroes.ToDictionary(h => h.Id);
            augs = Book.Augments.ToDictionary(a => a.Id);
            AutoScaleMode = AutoScaleMode.None;
            AutoScroll = true;
            BackColor = Night;
            ForeColor = InkText;
            Font = face = new Font("Microsoft YaHei UI", 10f);
            SuspendLayout();
            Size = new Size(U(850), U(530));
            var shell = RowsOf(45, 0, 31);
            shell.MinimumSize = new Size(U(808), U(500));
            shell.Padding = new Padding(U(6));
            Controls.Add(shell);
            var menu = ColumnsOf(14, 15, 15, 15, 41);
            string[] names = { "选人对比", "阵容与组队", "对局复盘", "历史档案" };
            for (int i = 0; i < tabs.Length; ++i)
            {
                int page = i;
                menu.Controls.Add(tabs[i] = Btn(names[i], () => OpenPage(page)));
            }
            menu.Controls.Add(context = Caption("", Gold));
            context.TextAlign = ContentAlignment.MiddleRight;
            shell.Controls.Add(menu);
            shell.Controls.Add(pages = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty });
            shell.Controls.Add(status = Caption("", Muted));
            views = new[] { PickPage(), TeamPage(), MatchPage(), ArchivePage() };
            foreach (var view in views)
            {
                view.Visible = false;
                pages.Controls.Add(view);
            }
            ResetDraft(null);
            OpenPage(0);
            BuildPool();
            Sync(0, null, null);
            ResumeLayout(true);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && face != null) face.Dispose();
        }

        int U(int n) { return Ink.D(n); }

        TableLayoutPanel RowsOf(params int[] sizes)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                ColumnCount = 1, RowCount = sizes.Length };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach (int h in sizes)
                t.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent,100)
                                         : new RowStyle(SizeType.Absolute,U(h)));
            return t;
        }

        TableLayoutPanel ColumnsOf(params int[] weights)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                ColumnCount = weights.Length, RowCount = 1 };
            t.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            foreach (int w in weights) t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,w));
            return t;
        }

        TableLayoutPanel Block(params int[] heights)
        {
            var t = RowsOf(heights);
            t.BackColor = Card;
            t.Padding = new Padding(U(9));
            t.Margin = new Padding(U(4));
            return t;
        }

        Label Caption(string text, Color color)
        {
            return new Label { Text = text, AutoEllipsis = true, Dock = DockStyle.Fill, ForeColor = color,
                UseMnemonic = false, Margin = new Padding(U(5), 0, U(4), 0), TextAlign = ContentAlignment.MiddleLeft };
        }

        Button Btn(string text, Action run, bool main = false)
        {
            var b = new Button { Text = text, ForeColor = main ? Night : InkText,
                BackColor = main ? Mint : Raised, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand, UseVisualStyleBackColor = false, AutoEllipsis = true };
            b.FlatAppearance.BorderSize = 0;
            b.Click += delegate { Guard(run); };
            return b;
        }

        TextBox Input(int limit, bool multi = false, bool readOnly = false)
        {
            return new TextBox { Dock = DockStyle.Fill, MaxLength = limit, Multiline = multi,
                ScrollBars = multi ? ScrollBars.Vertical : ScrollBars.None,
                ReadOnly = readOnly, BackColor = Night, ForeColor = InkText,
                BorderStyle = readOnly ? BorderStyle.None : BorderStyle.FixedSingle,
                Margin = new Padding(U(4), multi ? U(4) : U(6), U(4), U(3)) };
        }

        // Keep native list navigation and paint the closed selection in the panel theme.
        sealed class ChoiceBox : ComboBox
        {
            public ChoiceBox()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                SelectedIndexChanged += delegate { Invalidate(); };
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Focused ? Selected : Night);
                int gap = Height;
                var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
                TextRenderer.DrawText(e.Graphics, SelectedIndex < 0 ? "暂无可见" : Text, Font,
                    new Rectangle(2,0,Math.Max(0,Width-gap),Height), Enabled ? InkText : Muted, flags);
                TextRenderer.DrawText(e.Graphics, "▾", Font, new Rectangle(Width-gap,0,gap,Height),
                    Mint,flags | TextFormatFlags.HorizontalCenter);
            }

            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        }

        ComboBox Options(IEnumerable<string> names, bool typed = false)
        {
            var box = typed ? new ComboBox() : new ChoiceBox();
            box.Dock = DockStyle.Fill;
            box.FlatStyle = FlatStyle.Flat;
            box.BackColor = Night;
            box.ForeColor = InkText;
            box.DropDownStyle = typed ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            box.Margin = new Padding(U(4), U(5), U(4), U(2));
            box.MaxDropDownItems = 12;
            box.Items.AddRange(names.Cast<object>().ToArray());
            if (!typed && box.Items.Count > 0) box.SelectedIndex = 0;
            if (typed)
            {
                box.AutoCompleteSource = AutoCompleteSource.ListItems;
                box.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            }
            else
            {
                box.DrawMode = DrawMode.OwnerDrawFixed;
                box.ItemHeight = U(22);
                box.DrawItem += (s,e) => {
                    bool highlight = (e.State & DrawItemState.Selected) != 0;
                    using (var fill = new SolidBrush(highlight ? Selected : Night))
                        e.Graphics.FillRectangle(fill,e.Bounds);
                    string value = e.Index < 0 ? "暂无可见" : (string)box.Items[e.Index];
                    TextRenderer.DrawText(e.Graphics, value, box.Font, e.Bounds, highlight ? Mint : InkText,
                        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                };
            }
            return box;
        }

        DataGridView Grid(string names, params int[] weights)
        {
            var g = new DataGridView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
                BackgroundColor = Card, GridColor = Raised, ReadOnly = true, MultiSelect = false,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                RowHeadersVisible = false, EnableHeadersVisualStyles = false, ColumnHeadersHeight = U(32),
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
            g.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Card, ForeColor = InkText,
                SelectionBackColor = Selected, SelectionForeColor = Mint, Padding = new Padding(U(3),0,0,0) };
            g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Night, ForeColor = Muted,
                SelectionBackColor = Night, SelectionForeColor = Muted, Padding = new Padding(U(3),0,0,0) };
            g.RowTemplate.Height = U(34);
            int i = 0;
            foreach (var name in names.Split('|'))
                g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = weights[i++],
                    SortMode = DataGridViewColumnSortMode.NotSortable });
            return g;
        }

        void Guard(Action run)
        {
            try { run(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is FormatException ||
                ex is InvalidDataException || ex is OverflowException || ex is NotSupportedException ||
                ex is System.Runtime.InteropServices.ExternalException || ex is System.Security.SecurityException)
            {
                Notice(ex is InvalidDataException || ex is IOException ? ex.Message :
                    "操作未完成，请检查文件格式、权限或剪贴板可用性。", true);
            }
        }

        void Notice(string message, bool warn = false)
        {
            status.ForeColor = warn ? Gold : Muted;
            status.Text = message;
        }

        bool Confirm(string message)
        {
            return MessageBox.Show(this, message, "海斗助手 · 本机战绩", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        void OpenPage(int page)
        {
            if (page == 3) EnsureHistory();
            for (int i = 0; i < views.Length; ++i)
            {
                views[i].Visible = i == page;
                tabs[i].BackColor = i == page ? Selected : Card;
                tabs[i].ForeColor = i == page ? Mint : Muted;
            }
            Notice(new[] {
                "ARAMKit  " + Book.Patch + "  ·  " + Book.Date + "    胜率与出场率为历史汇总，样本少时请谨慎参考。",
                "仅手记可见信息。队伍标签由你指定，阵容随本局保存，未保存时只留在当前窗口。",
                "仅点击保存时写入本机。填写的卡牌与装备按原文存档，顶部英雄变化不会改写草稿。",
                "个人记录 · 胜率只计胜负局。用空格隔开多个名称，全部字段支持模糊查询。导出含代号和笔记。"
            }[page]);
            if (page == 3) ShowHistory();
            if (page == 1) UpdateParty();
        }

        public void Sync(int heroId, int[] owned, int[] visibleHeroes)
        {
            int[] cards = (owned ?? new int[0]).Where(augs.ContainsKey).Distinct().ToArray();
            int[] seen = (visibleHeroes ?? new int[0]).Where(heroes.ContainsKey).Distinct().ToArray();
            if (this.heroId == heroId && this.owned.SequenceEqual(cards) && visible.SequenceEqual(seen)
                && context.Text.Length != 0) return;
            this.heroId = heroId;
            this.owned = cards;
            visible = seen;
            context.Text = "主面板   " + (heroes.ContainsKey(heroId) ? heroes[heroId].Name : "未选")
                + "    已选 " + cards.Length + "    可见 " + seen.Length;
            BuildBench();
            UpdateVisibleNames();
        }

        Control PickPage()
        {
            var split = ColumnsOf(51,49);
            var left = Block(35,40,0,42);
            left.Controls.Add(Caption("英雄池    /    按公开统计排序", Mint));
            var search = ColumnsOf(19,44,37);
            search.Controls.Add(Caption("搜索", Muted));
            search.Controls.Add(findHero = Input(60));
            search.Controls.Add(sort = Options(new[] { "胜率优先", "出场率优先", "样本优先", "英雄名" }));
            left.Controls.Add(search);
            left.Controls.Add(pool = Grid("英雄|胜率|出场率|样本",34,21,21,24));
            var actions = ColumnsOf(34,32,34);
            actions.Controls.Add(Btn("加入备战席", Pin, true));
            actions.Controls.Add(Btn("查本机历史", () => {
                var id = SelectedId(pool);
                if (heroes.ContainsKey(id)) SearchHistory(3,heroes[id].Name);
                else Notice("请在左侧选择英雄。",true);
            }));
            actions.Controls.Add(Btn("主面板查看", () => Request(pool)));
            left.Controls.Add(actions);
            split.Controls.Add(left);
            var right = Block(35,0,41,108);
            right.Controls.Add(Caption("备战席    /    手选保留，可见随识别刷新", Gold));
            right.Controls.Add(bench = Grid("英雄|来源|胜率|出场率|样本",26,14,18,20,22));
            var benchActions = ColumnsOf(32,32,36);
            benchActions.Controls.Add(Btn("取消手选", Unpin));
            benchActions.Controls.Add(Btn("固定可见", PinVisible));
            benchActions.Controls.Add(Btn("主面板查看", () => Request(bench), true));
            right.Controls.Add(benchActions);
            right.Controls.Add(pickInfo = Input(0,true,true));
            split.Controls.Add(right);
            findHero.TextChanged += delegate { BuildPool(); };
            sort.SelectedIndexChanged += delegate { BuildPool(); };
            pool.Columns[0].DefaultCellStyle.Padding = new Padding(U(33),0,0,0);
            pool.CellPainting += PaintHero;
            pool.CellPainting += PaintRate;
            bench.CellPainting += PaintRate;
            pool.CellDoubleClick += (s,e) => { if (e.RowIndex >= 0) Pin(); };
            bench.CellDoubleClick += (s,e) => { if (e.RowIndex >= 0) Request(bench); };
            bench.SelectionChanged += delegate { if (!rebuilding) PreviewPick(); };
            return split;
        }

        static string Rate(double value) { return (100 * value).ToString("0.0") + "%"; }

        void PaintRate(object sender, DataGridViewCellPaintingEventArgs e)
        {
            var grid=(DataGridView)sender;
            if(e.RowIndex<0 || e.ColumnIndex!=(grid==pool?1:2) || !(grid.Rows[e.RowIndex].Tag is int id))return;
            if(!heroes.TryGetValue(id,out var h) || !HeroStanding.Has(h))return;
            e.PaintBackground(e.CellBounds,true);
            var box=Rectangle.Inflate(e.CellBounds,-U(2),-U(1));
            HeroStanding.Draw(e.Graphics,h,Rate(h.Win),box,U(14),Color.FromArgb(116,235,213),Muted,box.Width<U(69));
            e.Handled=true;
        }

        void PaintHero(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 0 || !(pool.Rows[e.RowIndex].Tag is int)) return;
            Image icon = Book.Portrait((int)pool.Rows[e.RowIndex].Tag);
            if (icon == null) return;
            e.Paint(e.ClipBounds,DataGridViewPaintParts.All);
            int edge = U(26);
            e.Graphics.DrawImage(icon, e.CellBounds.Left + U(3), e.CellBounds.Top +
                (e.CellBounds.Height - edge) / 2, edge, edge);
            e.Handled = true;
        }

        internal void RefreshRank()
        {
            foreach(var h in Book.Heroes) heroes[h.Id]=h;
            BuildPool();
            BuildBench();
            reference.Text="分段已切换，请重新对比当前出装。";
        }

        void BuildPool()
        {
            string q = findHero.Text.Trim();
            var matches = heroes.Values.Where(h => string.Join(" ",h.Name,h.Alias,h.Title)
                .IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            var ordered = sort.SelectedIndex == 3 ? matches.OrderBy(h => h.Name) :
                matches.OrderByDescending(h => sort.SelectedIndex == 1 ? h.Pick :
                    sort.SelectedIndex == 2 ? h.Count : h.Win).ThenByDescending(h => h.Count);
            pool.Rows.Clear();
            foreach (var h in ordered)
            {
                var row = pool.Rows[pool.Rows.Add(h.Name,HeroStanding.Label(h,Rate(h.Win)),Rate(h.Pick),h.Count.ToString("N0"))];
                row.Tag = h.Id;
                row.Cells[0].ToolTipText = h.Title + " · " + h.Alias;
            }
        }

        int SelectedId(DataGridView g) { return (int)(g.CurrentRow?.Tag ?? 0); }

        void BuildBench(int select = 0)
        {
            if (select == 0) select = SelectedId(bench);
            rebuilding = true;
            bench.Rows.Clear();
            foreach (var h in manual.Union(visible).Select(i => heroes[i]).OrderByDescending(h => h.Win))
            {
                string source = manual.Contains(h.Id) ? "手选" : "可见";
                string count = h.Count < 10000 ? h.Count.ToString("N0") : (h.Count / 10000.0).ToString("0.#") + "万";
                var row = bench.Rows[bench.Rows.Add(h.Name,source,HeroStanding.Label(h,Rate(h.Win)),Rate(h.Pick),count)];
                row.Cells[4].ToolTipText = h.Count.ToString("N0") + " 场";
                row.Tag = h.Id;
                if (select == h.Id) bench.CurrentCell = row.Cells[0];
            }
            rebuilding = false;
            PreviewPick();
        }

        void Pin()
        {
            int id = SelectedId(pool);
            if (id == 0) { Notice("请在左侧选择英雄。",true); return; }
            if (!manual.Contains(id)) manual.Add(id);
            BuildBench(id);
        }

        void PinVisible()
        {
            foreach (int id in visible.Except(manual).ToList()) manual.Add(id);
            BuildBench();
            Notice("已固定 " + visible.Length + " 位可见英雄。仅在当前窗口保留。");
        }

        void Unpin()
        {
            if (!manual.Remove(SelectedId(bench)))
                Notice("请选择手选英雄。可见项会随主面板刷新。",true);
            BuildBench();
        }

        void Request(DataGridView grid)
        {
            int id = SelectedId(grid);
            if (id == 0) { Notice("请先选择英雄。",true); return; }
            HeroRequested?.Invoke(id);
        }

        void PreviewPick()
        {
            int id = SelectedId(bench);
            if (!heroes.ContainsKey(id))
            {
                pickInfo.Text = "双击左侧英雄加入备战席。\r\n可见名单来自主面板，可能含识别误差或演示数据，不推断所属阵营。";
                return;
            }
            var h = heroes[id];
            var best = Book.Builds(id, new int[0]).FirstOrDefault();
            pickInfo.Text = h.Name + "  ·  " + h.Title + "   " + h.Count.ToString("N0") + " 场" + (h.Count < 1000 ? "   小样本" : "")
                + "\r\n" + (best == null ? "暂无成型出装样本" : "公开出装参考  " + best.Name
                + "  " + Rate(best.Win) + "  /  " + best.Count.ToString("N0") + " 场\r\n" + best.Items)
                + "\r\n可见项来自主面板，可能含识别误差或演示。";
        }
    }
}
