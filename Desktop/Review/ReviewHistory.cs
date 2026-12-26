using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace HexDesk
{
    internal sealed class ReviewPlayer
    {
        public string Side { get; set; }
        public string Nick { get; set; }
        public string Hero { get; set; }
        public string Group { get; set; }

        public string Label()
        {
            return Side + "  " + (Nick.Length == 0 ? "未署名" : Nick)
                + (Hero.Length == 0 ? "" : " · " + Hero)
                + (Group.Length == 0 ? "" : "  [" + Group + "]");
        }
    }

    internal sealed class ReviewMatch
    {
        public string Id { get; set; }
        public string Day { get; set; }
        public string Hero { get; set; }
        public string Result { get; set; }
        public string Kda { get; set; }
        public string Cards { get; set; }
        public string Items { get; set; }
        public string Note { get; set; }
        public string Group { get; set; }
        public List<ReviewPlayer> Players { get; set; }

        internal static readonly string[] Results = { "未定", "胜", "负", "重开" };

        internal static DateTime ParseDay(string day)
        {
            DateTime date;
            if (!DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date) || date.Year < 1900 || date.Year > 9998)
                throw new InvalidDataException("对局日期无效。");
            return date;
        }

        static void Check(string value, int limit, string field, bool multiline = false)
        {
            if (value == null || value.Length > limit || value.Any(c => char.IsControl(c)
                && !(multiline && (c == '\r' || c == '\n'))))
                throw new InvalidDataException(field + " 缺失、含控制字符或超过 " + limit + " 字符。");
        }

        internal void Validate()
        {
            Guid key;
            if (!Guid.TryParseExact(Id, "N", out key) || key == Guid.Empty || key.ToString("N") != Id)
                throw new InvalidDataException("战绩编号无效。");
            ParseDay(Day);
            if (!Results.Contains(Result)) throw new InvalidDataException("对局结果无效。");
            Check(Hero, 48, "英雄");
            if (string.IsNullOrWhiteSpace(Hero)) throw new InvalidDataException("请填写或选择本局英雄。");
            Check(Kda, 24, "击杀 / 死亡 / 助攻");
            int n;
            if (Kda.Length > 0 && (Kda.Split('/').Length != 3 || Kda.Split('/').Any(
                s => !int.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out n) || n > 9999)))
                throw new InvalidDataException("战绩请按 8/2/16 填写，或留空。");
            Check(Cards, 256, "已选海克斯");
            Check(Items, 320, "出装");
            Check(Note, 1200, "笔记", true);
            Check(Group, 32, "我的队伍");
            if (Players == null || Players.Count > 9 || Players.Any(p => p == null)
                || Players.Count(p => p.Side == "队友") > 4 || Players.Count(p => p.Side == "对手") > 5)
                throw new InvalidDataException("每局最多 4 位队友和 5 位对手。");
            foreach (var p in Players)
            {
                if (p.Side != "队友" && p.Side != "对手") throw new InvalidDataException("阵营无效。");
                Check(p.Hero, 48, "阵容英雄");
                Check(p.Nick, 48, "玩家代号");
                Check(p.Group, 32, "队伍");
                if (string.IsNullOrWhiteSpace(p.Nick + p.Hero))
                    throw new InvalidDataException("填写队伍的行还需要玩家代号或英雄。");
            }
        }

        internal static string[] SplitCards(string text)
        {
            return text.Split(new[] { '、',',','，',';','；','|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).Where(s => s != "").Distinct().ToArray();
        }

        internal bool Matches(int scope, string terms)
        {
            terms = terms.Trim();
            if (terms == "") return true;
            IEnumerable<string> values;
            switch (scope)
            {
                case 1: values = Players.Select(p => p.Nick); break;
                case 2: values = SplitCards(Cards); break;
                case 3: values = new[] { Hero }; break;
                case 4: values = Players.Select(p => p.Group).Concat(new[] { Group }); break;
                default: values = Players.Select(p => p.Label()).Concat(
                    new[] { Hero, Cards, Items, Note, Day, Result, Kda, Group }); break;
            }
            string[] words = terms.Split(new[] { ' ', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
            if (scope == 0)
                return words.All(t => values.Any(v => v.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0));
            if (values.Contains(terms,StringComparer.OrdinalIgnoreCase)) return true;
            if (scope == 2 && terms.Contains("、")) words = SplitCards(terms);
            return words.Length > 0 && words.All(t => values.Contains(t,StringComparer.OrdinalIgnoreCase));
        }

        internal static string Summary(IEnumerable<ReviewMatch> matches)
        {
            int games = 0, wins = 0, losses = 0;
            foreach (var m in matches)
            {
                games++;
                if (m.Result == "胜") wins++;
                if (m.Result == "负") losses++;
            }
            return games + " 局   " + wins + " 胜 " + losses + " 负   "
                + (wins + losses > 0 ? (wins * 100.0 / (wins + losses)).ToString("0.#") + "%" : "暂无胜率");
        }

        internal string Detail()
        {
            return Day + "  ·  " + Hero + "  " + Result + "   " + Kda
                + "\r\n已选    " + Cards + "\r\n出装    " + Items
                + "\r\n我的队伍    " + Group + "\r\n"
                + string.Join("\r\n", Players.Select(p => p.Label())) + "\r\n笔记    " + Note;
        }

        internal string Share()
        {
            // Deliberately omit player aliases, parties, dates, notes and record keys.
            return "海斗助手 · 个人记录\r\n" + Hero + "  " + Result + "  " + Kda
                + "\r\n已选    " + Cards + "\r\n出装    " + Items;
        }
    }

    internal sealed class ReviewArchive
    {
        public int Version { get; set; }
        public List<ReviewMatch> Matches { get; set; }
    }

    internal sealed class ReviewHistory
    {
        const int Limit = 8 * 1024 * 1024;
        const int MaxGames = 3000;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        readonly string file;
        string original;
        internal List<ReviewMatch> Rows { get; private set; }

        internal ReviewHistory(string path)
        {
            CheckLocal(path);
            file = Path.GetFullPath(path);
            original = Read(file, true);
            Rows = original == null ? new List<ReviewMatch>() : Decode(original);
        }

        static void CheckLocal(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 4 || path[1] != ':' ||
                (path[2] != '\\' && path[2] != '/') || path.IndexOf(':', 2) >= 0 ||
                !string.Equals(Path.GetExtension(path),".json",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择本机磁盘中的 JSON 文件。");
            DriveType kind = new DriveInfo(Path.GetPathRoot(path)).DriveType;
            if (kind != DriveType.Fixed && kind != DriveType.Removable)
                throw new InvalidDataException("仅支持本机磁盘。");
        }

        static string Read(string path, bool optional)
        {
            CheckLocal(path);
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length > Limit) throw new InvalidDataException("文件超过 8 MiB。");
                    using (var reader = new StreamReader(stream, Utf8, false))
                        return reader.ReadToEnd();
                }
            }
            catch (FileNotFoundException) when (optional) { return null; }
            catch (DirectoryNotFoundException) when (optional) { return null; }
        }

        static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 12 };
        }

        static void Validate(List<ReviewMatch> rows)
        {
            if (rows == null || rows.Count > MaxGames || rows.Any(m => m == null))
                throw new InvalidDataException("战绩列表缺失、无效或超过 3000 局。");
            var ids = new HashSet<string>();
            foreach (var m in rows)
            {
                m.Validate();
                if (!ids.Add(m.Id)) throw new InvalidDataException("文件内存在重复编号。");
            }
        }

        static List<ReviewMatch> Decode(string source)
        {
            ReviewArchive data;
            try { data = Serializer().Deserialize<ReviewArchive>(source.TrimStart('\ufeff')); }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                ex is FormatException || ex is OverflowException || ex is InvalidCastException ||
                ex is System.Reflection.TargetInvocationException || ex is NotSupportedException)
            {
                throw new InvalidDataException("JSON 无效，请核对文件。未修改原战绩。",ex);
            }
            if (data == null || data.Version != 1) throw new InvalidDataException("无法识别的战绩版本。");
            Validate(data.Matches);
            return data.Matches;
        }

        static string Encode(List<ReviewMatch> rows)
        {
            Validate(rows);
            string data = Serializer().Serialize(new ReviewArchive { Version = 1, Matches = rows });
            if (Utf8.GetByteCount(data) > Limit) throw new InvalidDataException("战绩总量超过 8 MiB。");
            return data;
        }

        // Serialize competing writers and reject stale edits. Publish only after a full write.
        void Commit(List<ReviewMatch> next)
        {
            string data = Encode(next);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using (new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                if (Read(file, true) != original)
                    throw new IOException("战绩已在其他窗口更改，请重新载入后再操作。");
                string pending = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
                    {
                        byte[] bytes = Utf8.GetBytes(data);
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush(true);
                    }
                    if (original == null) File.Move(pending, file);
                    else File.Replace(pending, file, null);
                }
                finally { if (File.Exists(pending)) File.Delete(pending); }
                original = data;
                Rows = next;
            }
        }

        internal void Save(ReviewMatch match, bool editing)
        {
            var next = new List<ReviewMatch>(Rows);
            int i = next.FindIndex(m => m.Id == match.Id);
            if (editing && i < 0) throw new InvalidDataException("原战绩已删除，请重新载入。");
            if (editing) next[i] = match;
            else next.Insert(0, match);
            Commit(next);
        }

        internal void Delete(string id)
        {
            var next = Rows.Where(m => m.Id != id).ToList();
            if (next.Count != Rows.Count) Commit(next);
        }

        internal List<ReviewMatch> Additions(string path)
        {
            var incoming = Decode(Read(path, false));
            var existing = new HashSet<string>(Rows.Select(m => m.Id));
            return incoming.Where(m => !existing.Contains(m.Id)).ToList();
        }

        internal void Import(List<ReviewMatch> additions)
        {
            if (additions.Count > 0) Commit(additions.Concat(Rows).ToList());
        }

        internal static void Export(string path, List<ReviewMatch> rows)
        {
            CheckLocal(path);
            byte[] data = Utf8.GetBytes(Encode(rows));
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                stream.Write(data, 0, data.Length);
        }
    }
}
