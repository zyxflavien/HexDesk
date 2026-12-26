using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace HexDesk
{
    public sealed partial class ReviewPanel
    {
        ReviewHistory history;
        DataGridView games;
        TextBox filter, detail;
        ComboBox scope;
        Label summary;
        List<ReviewMatch> filtered = new List<ReviewMatch>();
        bool changingQuery;

        void EnsureHistory()
        {
            if (history == null) history = new ReviewHistory(historyPath);
        }

        Control ArchivePage()
        {
            var split = ColumnsOf(58,42);
            var list = Block(41,32,0,44);
            var search = ColumnsOf(30,52,18);
            search.Controls.Add(scope = Options(new[] { "全部字段", "玩家代号", "已选组合", "我的英雄", "队伍标签" }));
            search.Controls.Add(filter = Input(300));
            search.Controls.Add(Btn("清除",() => SearchHistory(0,"")));
            list.Controls.Add(search);
            list.Controls.Add(summary = Caption("", Mint));
            list.Controls.Add(games = Grid("日期|英雄|结果|K/D/A|已选",25,21,14,20,20));
            var buttons = ColumnsOf(34,33,33);
            buttons.Controls.Add(Btn("导入 JSON",ImportHistory));
            buttons.Controls.Add(Btn("导出筛选结果",ExportHistory));
            buttons.Controls.Add(Btn("重新载入",ReloadHistory));
            list.Controls.Add(buttons);
            split.Controls.Add(list);
            var right = Block(35,0,43,43);
            right.Controls.Add(Caption("单局详情    /    指定字段按完整名称匹配", Gold));
            right.Controls.Add(detail = Input(0,true,true));
            var actions = ColumnsOf(33,34,33);
            actions.Controls.Add(Btn("编辑",EditGame,true));
            actions.Controls.Add(Btn("分享摘要",ShareGame));
            actions.Controls.Add(Btn("删除",DeleteGame));
            right.Controls.Add(actions);
            var similar = ColumnsOf(50,50);
            similar.Controls.Add(Btn("同英雄历史", () => {
                if (SelectedGame() != null) SearchHistory(3,SelectedGame().Hero);
            }));
            similar.Controls.Add(Btn("同组合历史", () => {
                var m = SelectedGame();
                if (m == null || m.Cards == "") { Notice("请选中有已选记录的对局。",true); return; }
                SearchHistory(2,string.Join("、",ReviewMatch.SplitCards(m.Cards)));
            }));
            right.Controls.Add(similar);
            split.Controls.Add(right);
            games.SelectionChanged += delegate { ShowDetail(); };
            games.CellDoubleClick += (s,e) => { if (e.RowIndex >= 0) Guard(EditGame); };
            filter.TextChanged += delegate { ShowHistory(); };
            scope.SelectedIndexChanged += delegate { ShowHistory(); };
            return split;
        }

        void SearchHistory(int mode, string query)
        {
            EnsureHistory();
            changingQuery = true;
            scope.SelectedIndex = mode;
            filter.Text = query;
            changingQuery = false;
            OpenPage(3);
        }

        void ShowHistory()
        {
            if (changingQuery || history == null) return;
            filtered = history.Rows.Where(m => m.Matches(scope.SelectedIndex,filter.Text))
                .OrderByDescending(m => m.Day,StringComparer.Ordinal).ToList();
            summary.Text = "筛选    " + ReviewMatch.Summary(filtered);
            games.Rows.Clear();
            if (filtered.Count != 0)
            {
                var rows = filtered.Select(m => {
                    var r = new DataGridViewRow();
                    r.Height = games.RowTemplate.Height;
                    r.CreateCells(games,m.Day,m.Hero,m.Result,m.Kda,m.Cards);
                    r.Tag = m;
                    r.Cells[2].Style.ForeColor = m.Result == "胜" ? Mint : m.Result == "负" ? Gold : Muted;
                    return r;
                }).ToArray();
                games.Rows.AddRange(rows);
                games.CurrentCell = games.Rows[0].Cells[0];
            }
            ShowDetail();
        }

        ReviewMatch SelectedGame() { return games.CurrentRow?.Tag as ReviewMatch; }

        void ShowDetail()
        {
            var m = SelectedGame();
            if (m == null)
            {
                detail.Text = history != null && history.Rows.Count > 0
                    ? "没有匹配的对局。试试更少的关键词。"
                    : "还没有本机记录。\r\n在「对局复盘」填写并保存一局，或导入本机备份。\r\n\r\n不会自动采集对局。";
                return;
            }
            detail.Text = m.Detail();
        }

        void EditGame()
        {
            var m = SelectedGame();
            if (m == null) { Notice("请先选择一局战绩。",true); return; }
            if (dirty && !Confirm("载入这局会放弃未保存的复盘和阵容，继续吗？")) return;
            ResetDraft(m);
            OpenPage(2);
        }

        void DeleteGame()
        {
            var m = SelectedGame();
            if (m == null) { Notice("请先选择一局战绩。",true); return; }
            if (editing == m && dirty) { Notice("该局有未保存的修改，请先保存或放弃编辑。",true); return; }
            if (!Confirm("从本机删除 " + m.Day + " 的 " + m.Hero + " 记录？此操作无法撤销。")) return;
            history.Delete(m.Id);
            if (editing == m) ResetDraft(null);
            ShowHistory();
            Notice("已删除所选战绩。");
        }

        void ShareGame()
        {
            var m = SelectedGame();
            if (m == null) { Notice("请先选择一局战绩。",true); return; }
            string text = m.Share();
            if (!Confirm(text + "\r\n\r\n请核对手填内容。复制以上摘要到系统剪贴板？\r\n不含玩家代号栏、队伍和笔记，不会代你发送。")) return;
            Clipboard.SetText(text);
            Notice("已复制摘要，可自行粘贴分享。");
        }

        void ReloadHistory()
        {
            if (editing != null && dirty && !Confirm("重新载入会放弃正在编辑的历史对局，继续吗？")) return;
            var fresh = new ReviewHistory(historyPath);
            history = fresh;
            if (editing != null) ResetDraft(null);
            ShowHistory();
            Notice("已从本机重新载入。");
        }

        void ImportHistory()
        {
            using (var dialog = new OpenFileDialog { Filter = "海斗助手本机战绩 (*.json)|*.json",
                RestoreDirectory = true, Title = "从本机导入 · 不会覆盖同编号战绩", CheckFileExists = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var additions = history.Additions(dialog.FileName);
                if (additions.Count == 0) { Notice("没有可新增的战绩。同编号记录已跳过。"); return; }
                if (!Confirm("将新增 " + additions.Count + " 局到本机，跳过同编号战绩。继续吗？")) return;
                history.Import(additions);
                SearchHistory(0,"");
                Notice("已导入 " + additions.Count + " 局，保留原记录。");
            }
        }

        void ExportHistory()
        {
            if (filtered.Count == 0) { Notice("当前没有可导出的记录。",true); return; }
            if (!Confirm("将导出筛选出的 " + filtered.Count + " 局完整记录，包含玩家代号、队伍及笔记。\r\n请保存在可信的本机位置。继续吗？")) return;
            using (var dialog = new SaveFileDialog { Filter = "海斗助手本机战绩 (*.json)|*.json",
                FileName = "海斗战绩-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json",
                RestoreDirectory = true, Title = "另存到本机 · 请选择未使用的文件名", OverwritePrompt = false })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (File.Exists(dialog.FileName)) { Notice("文件已存在，请选择一个新文件名。",true); return; }
                ReviewHistory.Export(dialog.FileName,filtered);
                Notice("已导出 " + filtered.Count + " 局。请妥善保管完整备份。");
            }
        }
    }
}
