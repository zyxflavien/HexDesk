using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Text.RegularExpressions;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace HexDesk
{
    public static partial class Book
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private static void Check(bool ok)
        {
            if (!ok) throw new InvalidDataException("离线统计数据已损坏或版本不兼容，请重新构建 assets/book.bin。");
        }

        private static int Length(BinaryReader reader, int max = 4096)
        {
            int length = reader.ReadUInt16();
            Check(length <= max);
            return length;
        }

        private static string Text(BinaryReader reader)
        {
            int n = Length(reader, 512);
            var bytes = reader.ReadBytes(n);
            Check(n > 0 && bytes.Length == n);
            return Utf8.GetString(bytes);
        }

        private static void Metrics(BinaryReader reader, out int count, out double win, out double pick)
        {
            count = reader.ReadInt32();
            win = reader.ReadUInt16() / 10000.0;
            pick = reader.ReadUInt16() / 10000.0;
            Check(count > 0 && win <= 1 && pick <= 1);
        }

        private static int AugId(BinaryReader reader, Snapshot db)
        {
            int id = reader.ReadUInt16();
            Check(db.Names.ContainsKey(id));
            return id;
        }

        private static int[] AugIds(BinaryReader reader, Snapshot db)
        {
            var ids = new int[Length(reader)];
            for (int i = 0; i < ids.Length; i++) ids[i] = AugId(reader, db);
            return ids;
        }

        private static void ReadPage(BinaryReader reader, Snapshot db, List<Bitmap> sprites)
        {
            var hero = new Hero {
                Id = reader.ReadUInt16(), Name = Text(reader), Title = Text(reader), Alias = Text(reader)
            };
            Metrics(reader, out hero.Count, out hero.Win, out hero.Pick);
            db.Heroes.Add(hero);
            var page = new Page();
            db.Pages.Add(hero.Id, page);
            int index = reader.ReadUInt16(), x = reader.ReadUInt16(), y = reader.ReadUInt16();
            Check(index < sprites.Count && x <= 432 && y <= 96);
            page.Portrait = sprites[index].Clone(new Rectangle(x, y, 48, 48), PixelFormat.Format32bppArgb);

            for (int round = 0; round <= 4; round++)
            {
                var rows = new Stat[Length(reader, db.Augments.Count)];
                Check(rows.Length > 0);
                for (int i = 0; i < rows.Length; i++)
                {
                    var row = new Stat { Id = AugId(reader, db), Tier = ((char)reader.ReadByte()).ToString() };
                    Check("SABCD".Contains(row.Tier));
                    Metrics(reader, out row.Count, out row.Win, out row.Pick);
                    rows[i] = row;
                }
                page.Rounds[round] = rows;
            }

            int pairs = Length(reader);
            for (int i = 0; i < pairs; i++)
            {
                var pair = new Combo { First = AugId(reader, db), Second = AugId(reader, db) };
                Metrics(reader, out pair.Count, out pair.Win, out pair.Pick);
                page.Pairs.Add(pair);
            }
            int links = Length(reader);
            for (int i = 0; i < links; i++)
            {
                int id = AugId(reader, db);
                var link = new Route { AugmentId = id, Name = "搭配 · " + db.Names[id], Items = Text(reader) };
                Metrics(reader, out link.Count, out link.Win, out link.Pick);
                page.Links.Add(link);
            }
            int groups = Length(reader);
            for (int i = 0; i < groups; i++)
            {
                string name = Text(reader);
                int count;
                double win, pick;
                Metrics(reader, out count, out win, out pick);
                int cores = Length(reader);
                for (int j = 0; j < cores; j++)
                {
                    var route = new Route {
                        Name = name, Items = Text(reader), GroupCount = count, GroupWin = win, GroupPick = pick
                    };
                    Metrics(reader, out route.Count, out route.Win, out route.Pick);
                    page.Builds.Add(route);
                }
            }
            int styles = Length(reader);
            for (int i = 0; i < styles; i++)
            {
                var style = new PlayStyle {
                    Name = Text(reader), Cores = AugIds(reader, db), Synergies = AugIds(reader, db)
                };
                var names = new string[Length(reader)];
                for (int j = 0; j < names.Length; j++) names[j] = Text(reader);
                style.Items = string.Join("、", names);
                var matches = new int[Length(reader, page.Builds.Count)];
                for (int j = 0; j < matches.Length; j++)
                    matches[j] = Length(reader, page.Builds.Count - 1);
                page.Matches.Add(style, matches);
                page.Styles.Add(style);
            }
            PrepareHints(page);
        }

        private static void ReadBook(BinaryReader reader, Snapshot db)
        {
            db.Patch = Text(reader);
            db.Date = Text(reader);
            var sprites = new List<Bitmap>();
            try
            {
                int count = Length(reader, 64);
                for (int i = 0; i < count; i++)
                {
                    int n = reader.ReadInt32();
                    Check(n >= 24 && n <= 4000000);
                    var bytes = reader.ReadBytes(n);
                    // PNG signature and big-endian IHDR dimensions (480 x 144).
                    Check(bytes.Length == n && bytes.Take(8).SequenceEqual(
                        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
                        bytes.Skip(16).Take(8).SequenceEqual(new byte[] { 0, 0, 1, 224, 0, 0, 0, 144 }));
                    using (var stream = new MemoryStream(bytes, false))
                    using (var image = Image.FromStream(stream, false, true))
                    {
                        Check(image.Width == 480 && image.Height == 144);
                        sprites.Add(new Bitmap(image));
                    }
                }
                int augments = Length(reader);
                for (int i = 0; i < augments; i++)
                {
                    var aug = new Aug { Id = reader.ReadUInt16(), Name = Text(reader), Rarity = reader.ReadUInt16() };
                    Check(aug.Id > 0 && aug.Rarity >= 1 && aug.Rarity <= 3);
                    db.Augments.Add(aug);
                    db.Names.Add(aug.Id, aug.Name);
                }
                int heroes = Length(reader);
                Check(heroes > 0);
                for (int i = 0; i < heroes; i++) ReadPage(reader, db, sprites);
                Check(reader.BaseStream.Position == reader.BaseStream.Length);
            }
            finally
            {
                foreach (var sprite in sprites) sprite.Dispose();
            }
        }

        public static void Load(string assetDir)
        {
            if (string.IsNullOrWhiteSpace(assetDir)) throw new ArgumentException("缺少离线资源目录。", "assetDir");
            current = ReadSnapshot(assetDir);
        }

        // Both ranks share an immutable identity catalogue. Keep complete snapshots
        // alive while switching, including portraits still borrowed by controls.
        private static Snapshot allRanks, highRanks;
        internal static void OpenRanks(string all, string high, string tier)
        {
            var a=ReadSnapshot(all);
            var b=ReadSnapshot(high);
            Check(a.Date==b.Date && a.Patch==b.Patch &&
                a.Heroes.OrderBy(h=>h.Id).Select(h=>new{h.Id,h.Name,h.Title}).SequenceEqual(
                b.Heroes.OrderBy(h=>h.Id).Select(h=>new{h.Id,h.Name,h.Title})) &&
                a.Augments.OrderBy(x=>x.Id).Select(x=>new{x.Id,x.Name,x.Rarity}).SequenceEqual(
                b.Augments.OrderBy(x=>x.Id).Select(x=>new{x.Id,x.Name,x.Rarity})));
            LoadCues(a,b);
            allRanks=a; highRanks=b;
            SelectRank(tier);
        }

        [DataContract]
        private sealed class CardText
        {
            [DataMember] public int id { get; set; }
            [DataMember] public string name { get; set; }
            [DataMember] public string icon { get; set; }
            [DataMember] public string description { get; set; }
        }

        // Derive text cues and shared icon identities from the installed catalog.
        // No image templates are required for text matching.
        private static void LoadCues(Snapshot all, Snapshot high)
        {
            var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"updater","catalog","augments.json");
            CardText[] rows;
            using(var file=File.OpenRead(path))
            {
                Check(file.Length>0 && file.Length<=4*1024*1024);
                rows=(CardText[])new DataContractJsonSerializer(typeof(CardText[])).ReadObject(file);
            }
            Check(rows!=null && rows.Length==all.Augments.Count);
            var cards=rows.ToDictionary(x=>x.id);
            var families=rows.GroupBy(x=>x.icon).ToDictionary(g=>g.Key,g=>g.Min(x=>x.id));
            var local=HudAugments.LocalFamilies();
            if(local.Count!=0)
            {
                Check(local.Count==cards.Count && cards.Keys.All(local.ContainsKey));
                foreach(var row in rows) families[row.icon]=local[row.id];
                Check(rows.All(row=>families[row.icon]==local[row.id]));
            }
            var ignore=new HashSet<string>((
                "你的 你会 你在 你有 为你 使你 你对 你所 当你 你将 一个 一名 一次 每次 获得 提供 "+
                "造成 伤害 魔法 物理 增加 提升 持续 时间 生命 命值 护甲 攻击 速度 技能 急速 额外 敌人 敌方 英雄 "+
                "目标 友方 队友 敌军 己方 减少 法术 冷却 期间 当前 数值 对局 任务 奖励 进度 层数 层时 "+
                "最高 如果 触发 效果 这个 该效 所有 每秒 可以 并且 并对 同时 以及 其中 这些 变为 成为").Split(' '));
            var cues=new Dictionary<int,HashSet<string>>();
            foreach(var row in rows)
            {
                Check(!string.IsNullOrEmpty(row.icon) && !string.IsNullOrEmpty(row.name));
                string text=(row.description??"").Normalize(NormalizationForm.FormKC)
                    .Replace(row.name.Normalize(NormalizationForm.FormKC)," ");
                text=Regex.Replace(text,"当前对局数值|当前任务进度|所选技能|随等级变化"," ");
                var pairs=new HashSet<string>();
                foreach(Match run in Regex.Matches(text,@"[\u3400-\u9fff]+"))
                    for(int i=1;i<run.Length;i++) pairs.Add(text.Substring(run.Index+i-1,2));
                pairs.ExceptWith(ignore);
                cues.Add(row.id,pairs);
            }
            var counts=cues.Values.SelectMany(c=>c).ToLookup(t=>t);
            foreach(var aug in all.Augments.Concat(high.Augments))
            {
                var row=cards[aug.Id];
                Check(aug.Name==row.name);
                aug.IconGroup=families[row.icon];
                aug.Terms=string.Concat(cues[aug.Id].Where(t=>counts[t].Count()<=8).OrderBy(t=>t,StringComparer.Ordinal));
            }
        }

        internal static void SelectRank(string tier)
        {
            if (tier!="all" && tier!="high") throw new ArgumentOutOfRangeException(nameof(tier));
            current = tier=="all" ? allRanks : highRanks;
        }

        // Optional per-segment ARAMKit annotations. Validate the entire roster
        // before filling any field. Standalone and older books keep win rates.
        private static void ReadHeroRanks(string assetDir, Snapshot db, byte[] checksum)
        {
            try
            {
                var assets = new DirectoryInfo(assetDir);
                var segment = assets.Parent;
                if (assets.Name != "assets" || segment == null || segment.Parent == null ||
                    (segment.Name != "all" && segment.Name != "high")) return;
                var path = Path.Combine(segment.Parent.FullName, "meta.json");
                if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
                const int limit = 256 * 1024;
                string text;
                using (var file = File.OpenRead(path))
                using (var reader = new BinaryReader(file, Utf8))
                {
                    if (file.Length <= 0 || file.Length > limit) return;
                    text = Utf8.GetString(reader.ReadBytes((int)file.Length));
                }
                var json = new JavaScriptSerializer { MaxJsonLength = limit, RecursionLimit = 12 };
                var meta = json.DeserializeObject(text) as Dictionary<string, object>;
                if (meta == null || !meta.TryGetValue("heroRanks", out var value) ||
                    !(value is Dictionary<string, object> ranks) ||
                    !ranks.TryGetValue(segment.Name, out var item) ||
                    !(item is Dictionary<string, object> block) ||
                    meta["source"] as string != "ARAMKit" || meta["patch"] as string != db.Patch ||
                    meta["date"] as string != db.Date ||
                    !string.Equals(block["payload"] as string, BitConverter.ToString(checksum).Replace("-", ""),
                                   StringComparison.OrdinalIgnoreCase) ||
                    !(block["rows"] is object[] rows) || rows.Length != db.Heroes.Count) return;
                for (int i = 0; i < rows.Length; i++)
                {
                    if (!(rows[i] is object[] row) || row.Length != 3 ||
                        !(row[0] is int id) || id != db.Heroes[i].Id ||
                        !(row[1] is int rank) || rank != i + 1 ||
                        !(row[2] is string tier) || tier.Length != 1 || !"SABCD".Contains(tier)) return;
                }
                for (int i = 0; i < rows.Length; i++)
                {
                    var row = (object[])rows[i];
                    db.Heroes[i].Rank = (int)row[1];
                    db.Heroes[i].Tier = (string)row[2];
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is KeyNotFoundException ||
                ex is FormatException || ex is OverflowException) { }
        }

        private static Snapshot ReadSnapshot(string assetDir)
        {
            var db = new Snapshot();
            using (var file = File.OpenRead(Path.Combine(assetDir, "book.bin")))
            using (var reader = new BinaryReader(file, Utf8))
            {
                Check(file.Length > 40 && file.Length <= 32 * 1024 * 1024);
                Check(Encoding.ASCII.GetString(reader.ReadBytes(8)) == "HEXBOOK2");
                var checksum = reader.ReadBytes(32);
                using (var sha = SHA256.Create()) Check(sha.ComputeHash(file).SequenceEqual(checksum));
                file.Position = 40;
                try
                {
                    ReadBook(reader, db);
                    ReadHeroRanks(assetDir, db, checksum);
                }
                catch
                {
                    foreach (var page in db.Pages.Values) page.Portrait?.Dispose();
                    throw;
                }
            }
            return db;
        }
    }
}
