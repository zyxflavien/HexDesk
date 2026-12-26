using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace HexDesk
{
    public sealed partial class ReviewPanel
    {
        DataGridView roster;
        ComboBox seenBox, champion, outcome, augBox;
        TextBox myGroup, party, score, chosen, build, notes, reference;
        Label draftTitle;
        DateTimePicker day;
        ReviewMatch editing;
        bool dirty, loading;

        Control TeamPage()
        {
            var split = ColumnsOf(61,39);
            var team = Block(34,0,39);
            team.Controls.Add(Caption("可见阵容    /    双击或直接输入，可留空", Mint));
            team.Controls.Add(roster = Grid("阵营|玩家代号|英雄|队伍标签",16,29,30,25));
            roster.ReadOnly = false;
            roster.SelectionMode = DataGridViewSelectionMode.CellSelect;
            roster.Columns[0].ReadOnly = true;
            for (int c = 1; c < 4; ++c)
                ((DataGridViewTextBoxColumn)roster.Columns[c]).MaxInputLength = c == 3 ? 32 : 48;
            roster.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            roster.EditingControlShowing += (s,e) => {
                if (e.Control is TextBox)
                {
                    e.Control.BackColor = Night;
                    e.Control.ForeColor = InkText;
                }
            };
            for (int i = 0; i < 9; i++)
            {
                int row = roster.Rows.Add(i < 4 ? "队友" : "对手");
                roster.Rows[row].Cells[0].Style.ForeColor = i < 4 ? Mint : Gold;
            }
            roster.CellValueChanged += delegate { Changed(); UpdateParty(); };
            team.Controls.Add(Caption("同一阵营内用相同标签标记组队，建议只填临时代号。", Muted));
            split.Controls.Add(team);
            var tools = Block(33,40,36,39,34,0,44);
            tools.Controls.Add(Caption("主面板可见英雄    /    请核对", Gold));
            var assign = ColumnsOf(53,47);
            assign.Controls.Add(seenBox = Options(new string[0]));
            assign.Controls.Add(Btn("填入选中行", AssignVisible));
            tools.Controls.Add(assign);
            tools.Controls.Add(Caption("我的队伍标签    /    不确定可留空", Muted));
            tools.Controls.Add(myGroup = Input(32));
            myGroup.TextChanged += delegate { Changed(); UpdateParty(); };
            tools.Controls.Add(Caption("本局组队    ·    手动标注", Mint));
            tools.Controls.Add(party = Input(0,true,true));
            var buttons = ColumnsOf(50,50);
            buttons.Controls.Add(Btn("查玩家历史", PlayerHistory));
            buttons.Controls.Add(Btn("填写复盘", () => OpenPage(2), true));
            tools.Controls.Add(buttons);
            split.Controls.Add(tools);
            return split;
        }

        void Changed() { if (!loading) dirty = true; }

        void UpdateVisibleNames()
        {
            var old = seenBox.SelectedItem;
            seenBox.Items.Clear();
            seenBox.Items.AddRange(visible.Select(id => heroes[id].Name).Cast<object>().ToArray());
            if (old != null && seenBox.Items.Contains(old)) seenBox.SelectedItem = old;
            else if (seenBox.Items.Count > 0) seenBox.SelectedIndex = 0;
            seenBox.Enabled = seenBox.Items.Count > 0;
        }

        void AssignVisible()
        {
            if (roster.CurrentRow == null || seenBox.SelectedIndex < 0)
            {
                Notice("请选择阵容中的一行和一个可见英雄，也可以直接填写英雄。",true);
                return;
            }
            roster.EndEdit();
            var cell = roster.CurrentRow.Cells[2];
            if (Value(cell) == "" || Confirm("替换该行已填写的英雄？")) cell.Value = seenBox.Text;
        }

        static string Value(DataGridViewCell cell) { return Convert.ToString(cell.Value).Trim(); }

        List<ReviewPlayer> Players()
        {
            return roster.Rows.Cast<DataGridViewRow>().Select(r => new ReviewPlayer {
                Side = Value(r.Cells[0]), Nick = Value(r.Cells[1]), Hero = Value(r.Cells[2]),
                Group = Value(r.Cells[3])
            }).Where(p => p.Nick + p.Hero + p.Group != "").ToList();
        }

        void UpdateParty()
        {
            if (loading || party == null) return;
            var rows = Players();
            string group = myGroup.Text.Trim();
            if (group.Length > 0) rows.Insert(0,new ReviewPlayer { Side="队友", Nick="我", Group=group });
            var groups = rows.Where(p => p.Group.Length > 0).GroupBy(p => new { p.Side, p.Group });
            party.Text = !groups.Any() ? "暂无标注。\r\n例：你和两名队友都填写「蓝」，即可在这里核对三人组。"
                : string.Join("\r\n\r\n",groups.Select(g => (g.Key.Side == "队友" ? "我方" : "对方")
                    + " · " + g.Key.Group + "   " + g.Count() + " 人\r\n"
                    + string.Join("、", g.Select(p => p.Nick.Length > 0 ? p.Nick : p.Hero))));
        }

        void PlayerHistory()
        {
            roster.EndEdit();
            string nick = roster.CurrentRow == null ? "" : Value(roster.CurrentRow.Cells[1]);
            if (nick.Length == 0) { Notice("请选中填写过玩家代号的行。",true); return; }
            SearchHistory(1,nick);
        }

        Control Labeled(string name, Control content, int width = 24)
        {
            var row = ColumnsOf(width,100-width);
            row.Controls.Add(Caption(name, Muted));
            row.Controls.Add(content);
            return row;
        }

        Control MatchPage()
        {
            var split = ColumnsOf(59,41);
            var fields = Block(37,39,39,39,39,31,0,45);
            fields.Controls.Add(draftTitle = Caption("", Mint));
            var first = ColumnsOf(52,48);
            day = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd",
                MinDate = new DateTime(1900,1,1), MaxDate = new DateTime(9998,12,31),
                Dock = DockStyle.Fill, Margin = new Padding(3,U(5),3,3) };
            first.Controls.Add(Labeled("日期",day,30));
            first.Controls.Add(Labeled("结果",outcome = Options(ReviewMatch.Results),31));
            fields.Controls.Add(first);
            var second = ColumnsOf(52,48);
            second.Controls.Add(Labeled("英雄",champion = Options(heroes.Values.Select(h => h.Name).OrderBy(n => n),true),30));
            champion.MaxLength = 48;
            second.Controls.Add(Labeled("K/D/A",score = Input(24),31));
            fields.Controls.Add(second);
            fields.Controls.Add(Labeled("已选",chosen = Input(256),16));
            fields.Controls.Add(Labeled("出装",build = Input(320),16));
            fields.Controls.Add(Caption("笔记    /    打法、转折与下次调整", Muted));
            fields.Controls.Add(notes = Input(1200,true));
            var actions = ColumnsOf(30,33,37);
            actions.Controls.Add(Btn("新建一局", NewDraft));
            actions.Controls.Add(Btn("阵容与组队", () => OpenPage(1)));
            actions.Controls.Add(Btn("保存到本机", SaveDraft, true));
            fields.Controls.Add(actions);
            split.Controls.Add(fields);

            var side = Block(43,38,39,39,32,0,43);
            side.Controls.Add(Btn("带入主面板英雄和已选", BringContext));
            side.Controls.Add(Caption("按名称追加海克斯，或直接填写", Muted));
            var append = ColumnsOf(73,27);
            append.Controls.Add(augBox = Options(augs.Values.Select(a => a.Name).OrderBy(n => n),true));
            append.Controls.Add(Btn("追加",AppendCard));
            side.Controls.Add(append);
            side.Controls.Add(Btn("按本局英雄与已选查出装", CompareBuilds));
            side.Controls.Add(Caption("公开快照    /    仅作复盘参考", Gold));
            side.Controls.Add(reference = Input(0,true,true));
            side.Controls.Add(Btn("查看已选组合的本机历史", ComboHistory));
            split.Controls.Add(side);
            day.ValueChanged += delegate { Changed(); };
            outcome.SelectedIndexChanged += delegate { Changed(); };
            foreach (Control box in new Control[] { champion, score, chosen, build, notes })
                box.TextChanged += delegate { Changed(); };
            champion.TextChanged += delegate { ClearReference(); };
            chosen.TextChanged += delegate { ClearReference(); };
            return split;
        }

        void ClearReference()
        {
            reference.Text = "已选请用「、」分隔。出装对比只使用快照可匹配的英雄和卡，未匹配项会列出。";
        }

        void BringContext()
        {
            if (!heroes.ContainsKey(heroId)) { Notice("请先在主面板选择英雄。",true); return; }
            if ((champion.Text != "" || chosen.Text != "") &&
                !Confirm("用主面板英雄和已选替换复盘中的这两项？")) return;
            champion.Text = heroes[heroId].Name;
            chosen.Text = string.Join("、",owned.Select(id => augs[id].Name));
        }

        string[] CardNames()
        {
            return ReviewMatch.SplitCards(chosen.Text);
        }

        void AppendCard()
        {
            string item = augBox.Text.Trim();
            if (item.Length == 0 || CardNames().Contains(item)) return;
            string next = chosen.Text.Trim().Length == 0 ? item : chosen.Text.Trim() + "、" + item;
            if (next.Length > chosen.MaxLength) { Notice("已选内容过长，请缩短。",true); return; }
            chosen.Text = next;
            augBox.Text = "";
        }

        void CompareBuilds()
        {
            var h = heroes.Values.FirstOrDefault(x => x.Name == champion.Text.Trim());
            if (h == null) { Notice("请在本局英雄下拉框中选择快照内的英雄。",true); return; }
            var names = CardNames();
            int[] ids = augs.Values.Where(a => names.Contains(a.Name)).Select(a => a.Id).ToArray();
            var missed = names.Except(ids.Select(id => augs[id].Name)).ToList();
            var routes = Book.Builds(h.Id,ids).Take(4).ToList();
            reference.Text = h.Name + "   识别到 " + ids.Length + " 张已选  ·  " + Book.Patch
                + (missed.Count == 0 ? "" : "\r\n未匹配    " + string.Join("、",missed))
                + "\r\n成型记录，非本机战绩或个人预测。\r\n"
                + (routes.Count == 0 ? "暂无出装样本" : string.Join("\r\n\r\n",routes.Select(r =>
                    r.Name + "   " + Rate(r.Win) + "   /   " + r.Count.ToString("N0") + " 场\r\n" + r.Items)));
        }

        void ComboHistory()
        {
            string query = string.Join("、",CardNames());
            if (query.Length == 0) { Notice("请先填写已选海克斯。",true); return; }
            SearchHistory(2,query);
        }

        void NewDraft()
        {
            if (dirty && !Confirm("放弃当前未保存的复盘和阵容？")) return;
            ResetDraft(null);
            OpenPage(2);
        }

        void ResetDraft(ReviewMatch match)
        {
            loading = true;
            editing = match;
            draftTitle.Text = match == null ? "新对局    /    本机手记" : "编辑历史对局    /    保存将更新原记录";
            day.Value = match == null ? DateTime.Today : ReviewMatch.ParseDay(match.Day);
            champion.Text = match?.Hero ?? "";
            outcome.SelectedItem = match?.Result ?? ReviewMatch.Results[0];
            score.Text = match?.Kda ?? "";
            chosen.Text = match?.Cards ?? "";
            build.Text = match?.Items ?? "";
            notes.Text = match?.Note ?? "";
            augBox.Text = "";
            myGroup.Text = match?.Group ?? "";
            roster.CancelEdit();
            foreach (DataGridViewRow row in roster.Rows)
                for (int i = 1; i < 4; i++) row.Cells[i].Value = "";
            int ally = 0, enemy = 4;
            if (match != null)
                foreach (var p in match.Players)
                {
                    var cells = roster.Rows[p.Side == "队友" ? ally++ : enemy++].Cells;
                    cells[1].Value = p.Nick;
                    cells[2].Value = p.Hero;
                    cells[3].Value = p.Group;
                }
            ClearReference();
            loading = dirty = false;
            UpdateParty();
        }

        ReviewMatch Draft()
        {
            roster.EndEdit();
            return new ReviewMatch {
                Id = editing?.Id ?? Guid.NewGuid().ToString("N"),
                Day = day.Value.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                Hero = champion.Text.Trim(), Result = outcome.Text, Kda = score.Text.Trim(),
                Cards = chosen.Text.Trim(), Items = build.Text.Trim(), Note = notes.Text.Trim(),
                Group = myGroup.Text.Trim(), Players = Players()
            };
        }

        void SaveDraft()
        {
            var match = Draft();
            match.Validate();
            EnsureHistory();
            history.Save(match,editing != null);
            ResetDraft(null);
            SearchHistory(0,"");
            foreach (DataGridViewRow row in games.Rows)
                if (row.Tag == match) { games.CurrentCell = row.Cells[0]; break; }
            Notice("已保存到本机。双击历史记录即可继续编辑。");
        }
    }
}
