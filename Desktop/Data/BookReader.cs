using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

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
                    aug.IconGroup=reader.ReadUInt16();
                    int size=Length(reader,8192);
                    var raw=reader.ReadBytes(size);
                    Check(raw.Length==size);
                    aug.Terms=Utf8.GetString(raw);
                    Check(aug.Terms.Length%2==0 && aug.Terms.All(c=>c>='\u3400' && c<='\u9fff'));
                    db.Augments.Add(aug);
                    db.Names.Add(aug.Id, aug.Name);
                }
                Check(db.Augments.All(a=>db.Names.ContainsKey(a.IconGroup)));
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
            var db = new Snapshot();
            using (var file = File.OpenRead(Path.Combine(assetDir, "book.bin")))
            using (var reader = new BinaryReader(file, Utf8))
            {
                Check(file.Length > 40 && file.Length <= 32 * 1024 * 1024);
                Check(Encoding.ASCII.GetString(reader.ReadBytes(8)) == "HEXBOOK3");
                var checksum = reader.ReadBytes(32);
                using (var sha = SHA256.Create()) Check(sha.ComputeHash(file).SequenceEqual(checksum));
                file.Position = 40;
                try { ReadBook(reader, db); }
                catch
                {
                    foreach (var page in db.Pages.Values) page.Portrait?.Dispose();
                    throw;
                }
            }
            current = db;
        }
    }
}
