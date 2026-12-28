using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace HexDesk
{
    internal sealed class AutoRecord
    {
        public string Key { get; set; }
        public long StartUtc { get; set; }
        public int Hero { get; set; }
        public int[][] Candidates { get; set; }
        public int[] Picks { get; set; }
        public int[] PickRounds { get; set; }
        public int[] Items { get; set; }
        public int Outcome { get; set; }
        public int Manual { get; set; }
    }

    // Only opaque keys, UTC ticks and numeric game IDs cross the disk boundary.
    // SHA-256 detects damage, not tampering. No untyped object deserialization.
    internal static class AutoArchive
    {
        const int Legacy=0x01414448, Header=0x02414448, MaxBytes=4096, DigestSize=32;
        internal const int Result=1, Cards=2, Gear=4, Champion=8;
        const string Extension=".hda";
        static readonly object Gate=new object();
        static readonly HashSet<string> Deleted=new HashSet<string>(StringComparer.Ordinal);
        static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static string Root => Path.Combine(Local,"HexDesk");
        static string Folder => Path.Combine(Root,"Matches");
        static string Marker => Path.Combine(Root,"AutoArchive.off");
        static string PathFor(string key)=>Path.Combine(Folder,key+Extension);
        static bool ValidKey(string key)=>key!=null && key.Length==32 &&
            key.All(c=>c>='0' && c<='9' || c>='a' && c<='f');

        // Absence is distinct from access denied. Fail closed on links, wrong
        // types and unreadable preferences, including when enabling the feature.
        static bool Exists(string path,bool directory)
        {
            FileAttributes attributes;
            try { attributes=File.GetAttributes(path); }
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
            if((attributes&FileAttributes.ReparsePoint)!=0 ||
                ((attributes&FileAttributes.Directory)!=0)!=directory)throw new IOException();
            return true;
        }
        static bool DirectoryReady(string path,bool create)
        {
            if(Exists(path,true))return true;
            if(!create)return false;
            Directory.CreateDirectory(path);
            if(!Exists(path,true))throw new IOException();
            return true;
        }
        static bool Home(bool create)
        {
            if(string.IsNullOrEmpty(Local) || !Path.IsPathRooted(Local) || !Exists(Local,true))
                throw new IOException();
            return DirectoryReady(Root,create);
        }
        static bool Ready(bool create)=>Home(create) && DirectoryReady(Folder,create);
        static bool On()=>!Home(false) || !Exists(Marker,false);

        internal static bool Enabled
        {
            get { lock(Gate)try {return On();}catch(Exception){return false;} }
        }
        internal static bool SetEnabled(bool value)
        {
            return WriteLocked(()=>{
                if(On()==value)return true;
                if(value)File.Delete(Marker);
                else
                {
                    Home(true);
                    using(var file=new FileStream(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        file.Flush(true);
                }
                return On()==value;
            });
        }

        static bool Valid(AutoRecord r)
        {
            return r!=null && ValidKey(r.Key) && r.StartUtc>0 && r.StartUtc<=DateTime.MaxValue.Ticks &&
                r.Outcome>=0 && r.Outcome<=2 && r.Manual>=0 && r.Manual<=15 &&
                r.Hero>=0 && r.Candidates!=null && r.Candidates.Length==5 &&
                r.Candidates.All(row=>row!=null && row.Length<=96 && row.All(id=>id>0) &&
                    row.Distinct().Count()==row.Length) &&
                r.Picks!=null && r.Picks.Length<=32 && r.Picks.All(id=>id>0) &&
                r.PickRounds!=null && r.PickRounds.Length==r.Picks.Length &&
                r.PickRounds.All(n=>n>=0 && n<=4) &&
                r.Items!=null && r.Items.Length<=32 && r.Items.All(id=>id>0);
        }
        static void Put(BinaryWriter w,int[] ids)
        {
            w.Write((byte)ids.Length);
            foreach(int id in ids)w.Write(id);
        }
        static int[] Get(BinaryReader r,int limit)
        {
            int n=r.ReadByte();
            if(n>limit)throw new InvalidDataException();
            var ids=new int[n];
            for(int i=0;i<n;i++)ids[i]=r.ReadInt32();
            return ids;
        }
        static byte[] Encode(AutoRecord r)
        {
            using(var buffer=new MemoryStream())
            using(var writer=new BinaryWriter(buffer))
            {
                writer.Write(Header);
                writer.Write(Encoding.ASCII.GetBytes(r.Key));
                writer.Write(r.StartUtc);
                writer.Write(r.Hero);
                foreach(var row in r.Candidates)Put(writer,row);
                Put(writer,r.Picks);Put(writer,r.PickRounds);Put(writer,r.Items);
                writer.Write((byte)r.Outcome);writer.Write((byte)r.Manual);
                writer.Flush();
                using(var hash=SHA256.Create())writer.Write(hash.ComputeHash(buffer.ToArray()));
                return buffer.ToArray();
            }
        }
        static AutoRecord ReadOne(string key)
        {
            string path=PathFor(key);
            if(!Exists(path,false))return null;
            byte[] data;
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            {
                if(stream.Length<88 || stream.Length>MaxBytes)return null;
                data=new byte[(int)stream.Length];
                int offset=0;
                while(offset<data.Length)
                {
                    int n=stream.Read(data,offset,data.Length-offset);
                    if(n==0)return null;
                    offset+=n;
                }
            }
            int size=data.Length-DigestSize;
            using(var hash=SHA256.Create())
                if(!hash.ComputeHash(data,0,size).SequenceEqual(data.Skip(size)))return null;
            using(var reader=new BinaryReader(new MemoryStream(data,0,size,false)))
            {
                int version=reader.ReadInt32();
                if(version!=Header && version!=Legacy)throw new InvalidDataException();
                if(!reader.ReadBytes(32).SequenceEqual(Encoding.ASCII.GetBytes(key)))return null;
                var r=new AutoRecord{Key=key,StartUtc=reader.ReadInt64(),Hero=reader.ReadInt32(),
                    Candidates=new int[5][]};
                for(int i=0;i<5;i++)r.Candidates[i]=Get(reader,96);
                r.Picks=Get(reader,32);r.PickRounds=Get(reader,32);r.Items=Get(reader,32);
                if(version==Header){r.Outcome=reader.ReadByte();r.Manual=reader.ReadByte();}
                return reader.BaseStream.Position==size && Valid(r)?r:null;
            }
        }
        // Serialize read-merge-replace across writers in this Windows session.
        // Readers see complete files even when a second process is replacing one.
        static bool WriteLocked(Func<bool> operation)
        {
            lock(Gate)try
            {
                using(var mutex=new Mutex(false,@"Local\HexDesk.AutoArchive.2"))
                {
                    try{if(!mutex.WaitOne(800))return false;}
                    catch(AbandonedMutexException){}
                    try{return operation();}
                    finally{mutex.ReleaseMutex();}
                }
            }
            catch(Exception){return false;}
        }
        internal static AutoRecord Copy(AutoRecord r)
        {
            return new AutoRecord{Key=r.Key,StartUtc=r.StartUtc,Hero=r.Hero,Outcome=r.Outcome,Manual=r.Manual,
                Candidates=r.Candidates.Take(6).Select(row=>row.Take(97).ToArray()).ToArray(),
                Picks=r.Picks.Take(33).ToArray(),PickRounds=r.PickRounds.Take(33).ToArray(),
                Items=r.Items.Take(33).ToArray()};
        }
        static void Apply(AutoRecord to,AutoRecord from,int mask)
        {
            if((mask&Result)!=0)to.Outcome=from.Outcome;
            if((mask&Cards)!=0){to.Picks=from.Picks.ToArray();to.PickRounds=from.PickRounds.ToArray();}
            if((mask&Gear)!=0)to.Items=from.Items.ToArray();
            if((mask&Champion)!=0)to.Hero=from.Hero;
        }
        internal static int Changes(AutoRecord a,AutoRecord b)
        {
            return (a.Outcome!=b.Outcome?Result:0) |
                (!a.Picks.SequenceEqual(b.Picks) || !a.PickRounds.SequenceEqual(b.PickRounds)?Cards:0) |
                (!a.Items.SequenceEqual(b.Items)?Gear:0) | (a.Hero!=b.Hero?Champion:0);
        }
        internal static bool Save(AutoRecord record) => Save(record,false,out _);
        internal static bool Save(AutoRecord record,bool existing,out bool protectedResult)
        {
            bool guarded=false;
            bool ok=WriteLocked(()=>{
                if(record==null || !On())return false;
                var next=Copy(record);
                if(!Valid(next) || Deleted.Contains(next.Key) || !Ready(true))return false;
                var previous=ReadOne(next.Key);
                // Never recreate an already written archive that went missing,
                // or replace a terminal result from a racing writer.
                if(previous==null && (existing || Exists(PathFor(next.Key),false)))return false;
                if(previous!=null)
                {
                    if(previous.Outcome!=0 || (previous.Manual&Result)!=0)
                    {
                        guarded=next.Outcome!=previous.Outcome || (previous.Manual&Result)!=0;
                        next.Outcome=previous.Outcome;
                    }
                    next.StartUtc=previous.StartUtc;
                    next.Manual=previous.Manual;
                    Apply(next,previous,previous.Manual);
                }
                return Commit(next,true);
            });
            protectedResult=guarded;
            return ok;
        }
        // Manual edits target an existing key. Merge unrelated live changes;
        // stale values in the edited fields require a fresh review.
        internal static bool Edit(AutoRecord before,AutoRecord edited,int mask,out AutoRecord saved)
            =>Update(before,edited,mask,mask,out saved);
        internal static bool Undo(AutoRecord applied,AutoRecord former,int mask,out AutoRecord saved)
            =>Update(applied,former,mask,former==null?0:former.Manual,out saved);
        static bool Update(AutoRecord before,AutoRecord edited,int mask,int manual,out AutoRecord saved)
        {
            AutoRecord result=null;
            bool ok=WriteLocked(()=>{
                if(mask<=0 || mask>15 || !Valid(before) || !Valid(edited) ||
                    before.Key!=edited.Key || before.StartUtc!=edited.StartUtc ||
                    Deleted.Contains(before.Key) || !Ready(false))return false;
                var latest=ReadOne(before.Key);
                if(latest==null || latest.StartUtc!=before.StartUtc ||
                    ((Changes(latest,before) | (latest.Manual^before.Manual))&mask)!=0)return false;
                Apply(latest,edited,mask);
                latest.Manual=(latest.Manual&~mask)|(manual&mask);
                if(!Valid(latest) || !Commit(latest,false))return false;
                result=latest;
                return true;
            });
            saved=ok?result:null;
            return ok;
        }
        static bool Commit(AutoRecord record,bool automatic)
        {
            string pending=null;
            try
            {
                string path=PathFor(record.Key);
                var bytes=Encode(record);
                string temp=Path.Combine(Folder,Guid.NewGuid().ToString("N")+".tmp");
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    pending=temp;
                    stream.Write(bytes,0,bytes.Length);
                    stream.Flush(true);
                }
                if(!Ready(false) || automatic && !On())return false;
                if(Exists(path,false))File.Replace(temp,path,null);
                else if(automatic)File.Move(temp,path);
                else return false;
                pending=null;
                return true;
            }
            catch(Exception){return false;}
            finally
            {
                if(pending!=null)try
                {
                    if(Ready(false) && Exists(pending,false))File.Delete(pending);
                }
                catch(Exception){}
            }
        }
        internal static AutoRecord Load(string key)
        {
            lock(Gate)try
            {
                return ValidKey(key) && !Deleted.Contains(key) && Ready(false)?ReadOne(key):null;
            }
            catch(Exception){return null;}
        }
        internal static bool Delete(string key)=>Remove(key,false);
        internal static bool DeleteUnedited(string key)=>Remove(key,true);
        static bool Remove(string key,bool automatic)
        {
            return WriteLocked(()=>{
                if(!ValidKey(key) || !Ready(false))return false;
                string path=PathFor(key);
                if(automatic && Exists(path,false) && ReadOne(key)?.Manual!=0)return false;
                if(Exists(path,false))File.Delete(path);
                Deleted.Add(key);
                return true;
            });
        }

        internal sealed class Index
        {
            internal bool Enabled,Failed;
            internal int Skipped;
            internal readonly List<AutoRecord> Games=new List<AutoRecord>();
        }
        internal static Index ReadIndex(CancellationToken token)
        {
            var result=new Index();
            try
            {
                lock(Gate)
                {
                    result.Enabled=On();
                    if(!Ready(false))return result;
                }
                // Lock one file at a time so long histories cannot delay a save.
                foreach(var file in Directory.EnumerateFiles(Folder,"*"+Extension))
                {
                    token.ThrowIfCancellationRequested();
                    string key=Path.GetFileNameWithoutExtension(file);
                    if(!ValidKey(key) || Path.GetFileName(file)!=key+Extension)continue;
                    var record=Load(key);
                    if(record!=null)result.Games.Add(record);
                    else result.Skipped++;
                }
                result.Games.Sort((a,b)=>a.StartUtc!=b.StartUtc?b.StartUtc.CompareTo(a.StartUtc):
                    string.CompareOrdinal(a.Key,b.Key));
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){result.Failed=true;}
            return result;
        }
    }
}
