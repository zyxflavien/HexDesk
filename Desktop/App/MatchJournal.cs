using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HexDesk
{
    // One-way projection. Loaded records may fill gaps in the archive only.
    // They never feed the foreground recognizer, match ledger or gear planner.
    internal sealed class MatchJournal
    {
        private readonly AutoRecord record;
        // This is a separate, reversible archive batch, not a second live
        // recommender. A pending observation may mature after a single reroll.
        private int[] batch=Array.Empty<int>(), prior=Array.Empty<int>(), last=Array.Empty<int>();
        private int group=-1, nextGroup, staleRound;
        private bool between, bonus;
        private long observed;
        private readonly HashSet<int> unresolved=new HashSet<int>();
        internal readonly bool CreatedHere;
        internal bool Written {get;set;}
        internal string Key => record.Key;
        internal bool Dirty { get; set; }
        internal static string KeyFor(long stamp)
        {
            // Derive an opaque key from the existing verified lifetime. No PID,
            // HWND, caption, account, path or device identity is part of it.
            using(var hash=SHA256.Create())
            {
                var bytes=hash.ComputeHash(BitConverter.GetBytes(stamp));
                return BitConverter.ToString(bytes,0,16).Replace("-","").ToLowerInvariant();
            }
        }
        internal MatchJournal(string key,AutoRecord prior)
        {
            CreatedHere=Dirty=prior==null;Written=!CreatedHere;
            record=prior!=null && prior.Key==key?prior:new AutoRecord{
                Key=key,StartUtc=DateTime.UtcNow.Ticks,Hero=0,
                Candidates=Enumerable.Range(0,5).Select(i=>Array.Empty<int>()).ToArray(),
                Picks=Array.Empty<int>(),PickRounds=Array.Empty<int>(),Items=Array.Empty<int>()};
        }
        internal AutoRecord Snapshot() => new AutoRecord{
            Key=record.Key,StartUtc=record.StartUtc,Hero=record.Hero,Outcome=record.Outcome,Manual=record.Manual,
            Candidates=record.Candidates.Select(ids=>ids.ToArray()).ToArray(),
            Picks=record.Picks.ToArray(),PickRounds=record.PickRounds.ToArray(),Items=record.Items.ToArray()
        };
        internal void Identify(int id)
        {
            if(id>0 && id!=record.Hero){record.Hero=id;Dirty=true;}
        }
        internal bool Finished => record.Outcome!=0;
        internal bool ResultProtected { get; set; }
        internal bool AwaitingResult => !Finished && !ResultProtected && (record.Manual&AutoArchive.Result)==0;
        internal void Finish(int result)
        {
            if((result==1 || result==2) && AwaitingResult)
            { record.Outcome=result;Dirty=true; }
        }
        internal void Interrupt(){group=-1;nextGroup=staleRound=0;between=bonus=false;last=batch=prior=Array.Empty<int>();}
        internal void Play(){if(group>=0)between=true;}
        private void Prepend(int round,int[] ids)
        {
            var row=record.Candidates[round];
            if(row.Take(ids.Length).SequenceEqual(ids))return;
            record.Candidates[round]=ids.Concat(row).Distinct().Take(96).ToArray();
            Dirty=true;
        }
        internal void Offer(int round,int[] ids,bool pending,long now,bool partial=false,bool extra=false)
        {
            if(round<0 || round>4 || ids==null || ids.Length<(partial?1:3) || ids.Length>(partial?3:4) ||
                ids.Distinct().Count()!=ids.Length || ids.Any(id=>id<=0))return;
            int common=last.Intersect(ids).Count();
            bool linked=group>=0 && now>=observed && now-observed<=18000 &&
                common>=Math.Min(2,Math.Min(ids.Length,last.Length));
            // An acknowledged selection is a boundary only for a different row.
            // Never count a mere disappearance as ownership or advance on it.
            int resolved=0;
            for(int i=0;i<record.Picks.Length;i++)
                if(record.PickRounds[i]>0 && batch.Contains(record.Picks[i]))
                    resolved=Math.Max(resolved,record.PickRounds[i]);
            if(linked && resolved>0 && between && !last.SequenceEqual(ids) && !partial)linked=false;
            if(extra && !bonus)linked=false;
            if(!linked)
            {
                bool newBatch=group>=0 && common==0 && (between || now-observed>18000);
                bool afterPick=resolved>0 && round<=resolved && common==0;
                bool extraOffer=extra || (afterPick && resolved==4) ||
                    (newBatch && group==4 && round==4);
                // Disjoint rows after a confirmed pick plus a play transition
                // can move forward on repeat, even if the live counter lags.
                int step=afterPick && newBatch && !extraOffer ? resolved+1 : 0;
                bool uncertain=(newBatch && round==group) || afterPick || pending;
                int blocked=newBatch && round==group || afterPick ? round : 0;
                Interrupt();
                staleRound=blocked;bonus=extraOffer;nextGroup=step;
                group=bonus || uncertain?0:round;
                prior=record.Candidates[group];
            }
            else if(!bonus && !extra && !pending && round>0)
            {
                int target=round;
                if(nextGroup>0 && !partial)target=Math.Max(nextGroup,round);
                // Move only this linked batch, never every prior offer at the
                // old index. The earlier row may already contain the same IDs.
                if(target!=staleRound && target!=group && (group==0 || target>group && resolved==0))
                {
                    record.Candidates[group]=prior;
                    group=target;prior=record.Candidates[group];Dirty=true;
                }
            }
            batch=ids.Concat(batch).Distinct().Take(96).ToArray();
            last=ids.ToArray();observed=now;between=false;
            Prepend(group,batch);
            ResolvePicks();
        }
        private void ResolvePicks()
        {
            if(unresolved.Count==0 || (record.Manual&2)!=0)return;
            for(int i=0;i<record.Picks.Length;i++)
            {
                int id=record.Picks[i];
                if(record.PickRounds[i]!=0 || !unresolved.Contains(id))continue;
                int[] found=Enumerable.Range(0,5).Where(r=>record.Candidates[r].Contains(id)).ToArray();
                if(found.Length==1 && found[0]>0 && !record.PickRounds.Contains(found[0]))
                {
                    record.PickRounds[i]=found[0];unresolved.Remove(id);Dirty=true;
                }
            }
        }
        internal void MergeOffers(MatchJournal newer)
        {
            if(newer==null || newer==this)return;
            for(int i=0;i<5;i++)Prepend(i,newer.record.Candidates[i]);
        }
        internal void Pick(int id,int round,int[] live)
        {
            var ids=record.Picks.ToList();
            var rounds=record.PickRounds.ToList();
            int pos=ids.IndexOf(id);
            if(round==-2)
            {
                unresolved.Remove(id);
                if(pos<0)return;
                ids.RemoveAt(pos);rounds.RemoveAt(pos);
            }
            else
            {
                if(!live.Contains(id))return;
                if(round==-1)
                {
                    unresolved.Add(id);
                    var found=Enumerable.Range(0,5).Where(i=>record.Candidates[i].Contains(id)).ToArray();
                    round=found.Length==1 && !rounds.Contains(found[0])?found[0]:0;
                }
                if(round<1 || round>4 || !record.Candidates[round].Contains(id) ||
                    (rounds.Contains(round) && rounds.IndexOf(round)!=pos))round=0;
                if(round>0)unresolved.Remove(id);
                if(pos>=0)
                {
                    if(round==0 || rounds[pos]!=0)return;
                    rounds[pos]=round;
                }
                else
                {
                    if(ids.Count>=Book.MaxOwned)return;
                    int following=live.SkipWhile(x=>x!=id).Skip(1).FirstOrDefault(ids.Contains);
                    pos=following==0?ids.Count:ids.IndexOf(following);
                    ids.Insert(pos,id);rounds.Insert(pos,round);
                }
            }
            record.Picks=ids.ToArray();record.PickRounds=rounds.ToArray();Dirty=true;
        }
        internal void Item(int id,bool added)
        {
            if(record.Items.Contains(id)==added || (added && record.Items.Length>=6))return;
            record.Items=added?record.Items.Concat(new[]{id}).ToArray():record.Items.Where(x=>x!=id).ToArray();
            Dirty=true;
        }
        internal void ClearItems()
        {
            if(record.Items.Length==0)return;
            record.Items=Array.Empty<int>();Dirty=true;
        }
    }

    internal sealed partial class Desk
    {
        private readonly AutoArchivePage archivePage=new AutoArchivePage();
        private ShellButton archiveSwitch;
        private Label archiveHint;
        private bool archiveEnabled,archiveFrame,processingFrame,archiveFailed,reconnectPending;
        private MatchJournal journal,reconnectJournal;
        private long sessionStamp,retryArchive;
        private string sessionKey;
        private Task<bool> writingArchive;
        private MatchJournal writingFor;
        private readonly MatchOutcome resultReader=new MatchOutcome();
        private int archiveEpoch,outcomeChecks;
        private long verifiedBirth,outcomeStamp;
        private Rectangle outcomeArea;
        private bool bonusOffer;

        // A confirmed change from a signed frame can arrive after the ordinary
        // HUD gate declined that scene. Keep these events, never bulk-import
        // the contents of the live controls or a history record.
        private MatchJournal EditableArchive
        {
            get
            {
                if(!archiveEnabled)return null;
                if(!processingFrame)return target==null || !target.Synthetic?journal:null;
                if(verifiedBirth==0)return null;
                if(!archiveFrame)BeginVerifiedArchive(verifiedBirth);
                return journal;
            }
        }
        private void ResetOutcome()
        {
            resultReader.Reset();outcomeChecks=0;outcomeStamp=0;outcomeArea=Rectangle.Empty;
        }
        private int OutcomeDelay(int delay)
        {
            if(archiveEnabled && verifiedBirth!=0 && automatic && inFront && resultReader.Pending &&
               outcomeChecks++<3 && !(journal?.Finished??false))
                return Math.Min(delay,CardContinuity.RetryMs);
            return delay;
        }
        private void ObserveResult(ScanFrame f,Rectangle area,int ticket)
        {
            if(!automatic || verifiedBirth==0 || (journal!=null && sessionStamp==verifiedBirth && !journal.AwaitingResult))
            {ResetOutcome();return;}
            if(outcomeStamp!=verifiedBirth || outcomeArea!=area)
            {
                ResetOutcome();outcomeStamp=verifiedBirth;outcomeArea=area;
            }
            int result=resultReader.Observe(f,clock.ElapsedMilliseconds);
            if(!resultReader.Pending)outcomeChecks=0;
            if(result!=1 && result!=2)
            {
                if(resultReader.Pending)TraceResult(SettlementStep.GamePending,ticket);
                else if(ticket!=0 && ResultCue(f))TraceResult(SettlementStep.GameRejected,ticket);
                return;
            }
            BeginVerifiedArchive(verifiedBirth);
            if(!journal.AwaitingResult){ResetOutcome();return;}
            TraceResult(SettlementStep.GameAccepted,ticket);
            journal.Finish(result);
            ResetOutcome();
            TickArchive();
        }

        private bool writingResult,writingProtected;
        private int writingTicket;
        private MatchJournal played;
        private long playedBirth,lastPlay;
        private sealed class ClientReceipt
        {
            internal MatchJournal Game;
            internal long Exit,Until,ClientBorn;
            internal WindowTarget Client;
            internal Rectangle Bounds;
            internal int Checks;
            internal SettlementStep? Notice;
            internal int NoticeTicket;
        }
        private ClientReceipt receipt;
        private WindowTarget knownClient;
        private long knownClientBirth;
        private readonly MatchOutcome clientResult=new MatchOutcome();

        private static bool ResultCue(ScanFrame frame)
        {
            if(frame.OutcomeText.Count>0)return true;
            return frame.Lines.Any(l=>l!=null && l.Text!=null && l.Text.Length<=24 &&
                l.X+l.Width*.5>=frame.Width*.27 && l.X+l.Width*.5<=frame.Width*.73 &&
                (l.Height>=frame.Height*.06 || CleanDraft(l.Text)=="继续" || CleanDraft(l.Text)=="繼續"));
        }
        // A chat/edge token can be the sole reason VisionService marked a shop
        // or draft. Reproduce that classification before testing its removal.
        // MatchOutcome always sees ALL original evidence (including conflicts).
        private static bool EdgeNoiseOnly(ScanFrame f,Scene original)
        {
            if(!ResultCue(f) || original.Status.Contains("冲突") || f.Lines.Count>1024)return false;
            var middle=f.Lines.Where(l=>l!=null && l.X+l.Width>.18*f.Width && l.X<.82*f.Width).ToList();
            if(middle.Count==f.Lines.Count)return false;
            var full=VisionService.Analyze(f);
            if(!full.Shop && !full.DraftContext || full.Shop!=original.Shop ||
                full.DraftContext!=original.DraftContext)return false;
            var check=VisionService.Analyze(new ScanFrame{Width=f.Width,Height=f.Height,Lines=middle});
            return !check.Shop && !check.DraftContext && !check.PracticeSurface &&
                !check.Status.Contains("冲突") && check.Cards.Count==0 && check.Heroes.Count==0;
        }
        private void OnOutcomeEdited(string key)
        {
            if(reconnectJournal!=null && reconnectJournal.Key==key)reconnectJournal.ResultProtected=true;
            if(journal==null || journal.Key!=key)return;
            journal.ResultProtected=true;
            ClearSettlement();ResetOutcome();
        }
        private void ClearSettlement(SettlementStep step=SettlementStep.ClientClosed,int ticket=-1)
        {
            if(receipt!=null)TraceResult(step,ticket);
            played=null;playedBirth=lastPlay=0;
            receipt=null;clientResult.Reset();
        }
        // The signed foreground game, its pinned process handle and the
        // editable journal must all refer to this run of the same game.
        private ClientReceipt ClosingGame(long birth,long exit,long now,long utc)
        {
            if(!continuous || !archiveEnabled || !discover || !automatic || closing || managedStage!=2 ||
                target==null || target.Synthetic || !target.MatchClient || target.Handle!=matchWindow ||
                played==null || journal!=played || journal.Key!=sessionKey || !journal.AwaitingResult ||
                birth<=0 || birth!=playedBirth || birth!=sessionStamp || exit<=birth ||
                now<lastPlay || now-lastPlay>120000 || utc<exit || utc-exit>=120000L*TimeSpan.TicksPerMillisecond)return null;
            return new ClientReceipt{Game=journal,Exit=exit,Until=now+120000-(utc-exit)/TimeSpan.TicksPerMillisecond,
                Client=knownClient,ClientBorn=knownClientBirth};
        }
        private bool ClientTime(long now)
        {
            var r=receipt;
            if(r==null)return false;
            if(archiveEnabled && !closing && continuous && discover && matchEnded && now<r.Until &&
                journal==r.Game && sessionKey==r.Game.Key && r.Game.AwaitingResult)return true;
            ClearSettlement(now>=r.Until?SettlementStep.ClientExpired:SettlementStep.ClientClosed);
            return false;
        }
        private void ClientIdentity(WindowTarget client,long birth)
        {
            if(receipt!=null)
            {
                if(birth<=0 || birth>=receipt.Exit || receipt.Client!=null &&
                    (!receipt.Client.SameAs(client) || birth!=receipt.ClientBorn))
                {
                    ClearSettlement(SettlementStep.ClientIdentityChanged);
                }
                else { receipt.Client=client;receipt.ClientBorn=birth; }
            }
            if(birth>0 && (managedStage!=2 || knownClient==null))
            {knownClient=client;knownClientBirth=birth;}
        }
        // A neutral client page never counts as a vote or extends the receipt.
        private int WaitForSummary(SettlementStep reason,int ticket)
        {
            clientResult.Reset();
            if(ticket!=0 && (receipt.Notice!=reason || receipt.NoticeTicket!=ticket))
            {
                receipt.Notice=reason;
                receipt.NoticeTicket=ticket;
                TraceResult(reason,ticket);
            }
            return 0;
        }
        // Reuse only the ordinary verified client frame. The receipt is bound
        // once, is not persisted and carries no game candidates or pixel data.
        private int ClientFrame(ScanFrame f,Scene scene,WindowTarget selected,Rectangle area,
            long now,int version,int epoch,int ticket)
        {
            if(!ClientTime(now))return 0;
            var r=receipt;
            if(version!=generation || epoch!=archiveEpoch || selected==null || selected!=target ||
                !verifiedFront || !inFront || !automatic || managedStage!=1 || selected.MatchClient ||
                selected.Synthetic || r.Client==null || !selected.SameAs(r.Client) ||
                f==null || scene==null || !string.IsNullOrEmpty(f.Error) ||
                f.Width!=area.Width || f.Height!=area.Height)
                return WaitForSummary(SettlementStep.ClientBlocked,ticket);
            if(r.ClientBorn<=0 || AutoTarget.ClientBirth(selected)!=r.ClientBorn)
            {ClearSettlement(SettlementStep.ClientIdentityChanged,ticket);return 0;}
            if(area!=r.Bounds){clientResult.Reset();r.Bounds=area;}
            if(scene.PracticeSurface || scene.StrongDraft || scene.PickButtonAndHeader ||
                scene.Cards.Count!=0 || scene.Partial!=null || f.CardLayout!=0 || f.Bench.Count!=0 ||
                f.BenchSlots.Any(id=>id>0) || scene.Choices.Length!=0 || scene.LockedDraft)
            {ClearSettlement(SettlementStep.ClientNewGame,ticket);return 0;}
            int phase=MatchOutcome.ClientPhase(f);
            if(phase==1){ClearSettlement(SettlementStep.ClientLeft,ticket);return 0;}
            if(scene.PresentationOnly || scene.Status.Contains("冲突") || scene.Status.Contains("异常"))
                return WaitForSummary(SettlementStep.ClientBlocked,ticket);
            if(phase!=2)return WaitForSummary(SettlementStep.ClientTransition,ticket);
            // The phase identifies layout only. The outcome reader still sees
            // the entire verified frame, including any contradictory evidence.
            int result=clientResult.ObserveClient(f,now);
            if(result==1 || result==2)
            {
                journal.Finish(result);
                ClearSettlement(SettlementStep.ClientAccepted,ticket);
                TickArchive();
                return 0;
            }
            if(!clientResult.Pending)return WaitForSummary(SettlementStep.ClientUnclear,ticket);
            if(r.Notice!=SettlementStep.ClientPending || r.NoticeTicket!=ticket)
            {
                TraceResult(SettlementStep.ClientPending,ticket);
                r.Notice=SettlementStep.ClientPending;r.NoticeTicket=ticket;
            }
            if(r.Checks>=3)return 0;
            r.Checks++;
            return CardContinuity.RetryMs;
        }

        private void ArchiveHint()
        {
            archiveSwitch.Text="自动复盘 · "+(archiveEnabled?"开":"关");
            archiveSwitch.Invalidate();
            archiveHint.Text=archiveFailed?"此局已删除或暂时无法保存，请核对复盘和本机存储权限。":
                archiveEnabled?"仅存本机。没认全的胜负、已选或装备，可在「复盘」里补记。":
                "已关闭。保留已有复盘，重新开启后从核验到的对局继续记录。";
            archiveHint.ForeColor=archiveFailed?Ink.Gold:Ink.Soft;
        }
        private void ToggleArchive()
        {
            FlushArchive();
            if(!AutoArchive.SetEnabled(!archiveEnabled))
            {
                archiveFailed=true; ArchiveHint(); Say("自动复盘设置未保存，请检查本机权限。");return;
            }
            ClearSettlement();archiveEpoch++;verifiedBirth=0;ResetOutcome();
            archiveEnabled=AutoArchive.Enabled;archiveFailed=false;
            journal=reconnectJournal=null;archiveFrame=reconnectPending=false;retryArchive=0;
            ArchiveHint();
            Say(archiveEnabled?"自动复盘已开启，等待核验对局。":"自动复盘已关闭。已保存的复盘仍可查看或删除。");
        }
        private void ShowArchive()
        {
            FlushArchive(false);
            ReloadArchive();
        }
        private void ReloadArchive()
        {
            try { archivePage.Reload(); }
            catch(Exception){Say("本机复盘暂时无法读取。");}
        }
        private void TickArchive(bool force=false)
        {
            if(writingArchive!=null)
            {
                if(!force && !writingArchive.IsCompleted)return;
                FinishArchive();
                if(!archiveFailed && page==13 && !force && !closing)ReloadArchive();
            }
            if(!archiveEnabled || journal==null || !journal.Dirty ||
                (!force && (retryArchive>clock.ElapsedMilliseconds || HoldingReconnect)))return;
            writingFor=journal;
            var record=journal.Snapshot();
            journal.Dirty=false;
            bool existing=journal.Written;
            writingResult=record.Outcome!=0 && !journal.ResultProtected;
            writingTicket=writingResult && log!=null?log.Ticket:0;
            writingProtected=false;
            writingArchive=Task.Run(()=>{try{return AutoArchive.Save(record,existing,out writingProtected);}catch(Exception){return false;}});
        }
        private bool HoldingReconnect => reconnectJournal!=null && CanRestore && !(journal?.Finished??false) && clock.ElapsedMilliseconds<restoreGrace;
        private void FlushArchive(bool boundary=true)
        {
            if(!boundary && HoldingReconnect)return;
            // Serialize boundary writes with the last immutable snapshot.
            if(writingArchive!=null)FinishArchive();
            if(!boundary && retryArchive>clock.ElapsedMilliseconds)return;
            if(journal!=null && journal.Dirty)
            {
                TickArchive(true);
                if(writingArchive!=null)FinishArchive();
            }
        }
        private void FinishArchive()
        {
            bool ok=writingArchive.GetAwaiter().GetResult();
            var owner=writingFor;
            writingArchive=null;writingFor=null;
            if(writingResult)TraceResult(!ok?SettlementStep.WriteFailed:
                writingProtected?SettlementStep.Protected:SettlementStep.Saved,writingTicket);
            if(ok && writingProtected)
            {
                owner.ResultProtected=true;
                if(owner==journal)ClearSettlement();
            }
            if(ok)
            {
                owner.Written=true;
                retryArchive=0;
            }
            else if(archiveEnabled && owner==journal)
            {
                // Retry from the latest state, never replay the stale submitted
                // copy over subsequent edits. Boundaries may flush before the timer.
                owner.Dirty=true;
                retryArchive=clock.ElapsedMilliseconds+15000;
            }
            if(archiveFailed!=(!ok)){archiveFailed=!ok;ArchiveHint();}
        }
        private void RestoreArchive()
        {
            ClearSettlement();ResetOutcome();verifiedBirth=0;
            if(archiveEnabled && reconnectJournal!=null)
            {
                if(writingArchive!=null)FinishArchive();
                var provisionalGame=journal;
                // Only an explicit reconnect can join two different process lifetimes.
                // Keep the older key. Do not copy any archived data to live controls.
                journal=reconnectJournal;
                sessionKey=journal.Key;reconnectPending=true;
                journal.MergeOffers(provisionalGame);
                if(query.Confirmed)journal.Identify(query.Hero.Id);
                journal.Dirty=true;
                FlushArchive();
                // The user can confirm a reconnect even after the initial grace
                // period. Never remove a pre-existing, foreign or uncommitted record.
                if(!archiveFailed && provisionalGame!=null && provisionalGame.CreatedHere &&
                   provisionalGame.Written && provisionalGame.Key!=journal.Key &&
                   !AutoArchive.DeleteUnedited(provisionalGame.Key))
                    Say("已恢复原局。请在自动复盘里核对临时记录。");
            }
            reconnectJournal=null;
        }
        private void ResetArchive()
        {
            ClearSettlement();ResetOutcome();verifiedBirth=0;
            FlushArchive();
            if(journal!=null && !matchEnded && target!=null && target.MatchClient)
            {
                if(query.Confirmed)
                {
                    journal.Identify(query.Hero.Id);
                    return;
                }
                // Explicit "清空本局" is the boundary for a reused game process.
                sessionKey=Guid.NewGuid().ToString("N");
            }
            journal=reconnectJournal=null;archiveFrame=reconnectPending=false;retryArchive=0;
        }
        private void StartArchiveFrame(WindowTarget selected,ScanFrame frame,Scene scene,Rectangle area,bool imported,int ticket=0)
        {
            processingFrame=true;archiveFrame=false;verifiedBirth=0;bonusOffer=false;
            if(!archiveEnabled || closing || imported || selected==null || selected!=target || selected.Synthetic ||
                !selected.MatchClient || !inFront || waiting || matchEnded || managedStage==1 ||
                selected.Handle!=matchWindow || area.Width<=0 || area.Height<=0 ||
                frame.Width!=area.Width || frame.Height!=area.Height || !string.IsNullOrEmpty(frame.Error) ||
                scene.PracticeSurface || scene.PresentationOnly || frame.Bench.Count!=0 ||
                scene.Status.Contains("演示"))
            {ResetOutcome();return;}
            verifiedBirth=AutoTarget.VerifiedGame(selected);
            Rectangle live;
            if(verifiedBirth==0 || !selected.Foreground(out live) || live!=area)
            {verifiedBirth=0;ResetOutcome();return;}
            // Result banners are deliberately excluded by CheckPlay. They are
            // independently gated and never used as inventory or offer evidence.
            bool draft=scene.DraftContext || scene.Status.Contains("选人");
            bool conflict=scene.Status.Contains("冲突");
            bool blocked=scene.Partial!=null || scene.Cards.Count!=0 || frame.CardLayout!=0 ||
                frame.CardText.Count!=0 || scene.StrongDraft || scene.LockedDraft || scene.Choosing ||
                scene.Choices.Length!=0 || scene.Heroes.Count!=0;
            bool noisy=draft || conflict || scene.Shop;
            if(blocked || noisy && !EdgeNoiseOnly(frame,scene))
            {
                ResetOutcome();
                if(ticket!=0 && ResultCue(frame))TraceResult(SettlementStep.GameBlocked,ticket);
            }
            else ObserveResult(frame,area,ticket);
            if(draft){verifiedBirth=0;return;}
            if(scene.Heroes.Count!=0 || conflict || scene.Partial!=null)return;
            bool play=CheckPlay(frame,scene)==InventoryState.None;
            if(scene.Shop || ReliableDeal(frame,scene,area) || play)
            {
                if(!archiveFrame)BeginVerifiedArchive(verifiedBirth);
                if(scene.Shop || play)journal.Play();
                if(automatic && discover && continuous && managedStage==2 && journal.AwaitingResult &&
                    verifiedBirth==sessionStamp && !conflict && !draft)
                {
                    played=journal;
                    playedBirth=verifiedBirth;
                    lastPlay=clock.ElapsedMilliseconds;
                }
            }
            if(scene.Cards.Count!=0 || frame.CardLayout!=0)
                bonusOffer=frame.Lines.Any(l=>l!=null && l.Y<=frame.Height*.48 &&
                    IsExtraOffer(CleanDraft(l.Text))) || IsExtraOffer(scene.Status);
        }
        private static bool IsExtraOffer(string line)
        {
            return line=="再选一次" || line=="额外选卡" || line=="额外卡" || line=="额外强化" ||
                   line=="额外海克斯" || line=="奖励强化" || line=="额外选择" || line=="额外选择一次";
        }
        private void ArchiveExactColumns(ScanFrame f,Scene scene,long now)
        {
            if(verifiedBirth==0 || !processingFrame || !archiveEnabled || scene.PresentationOnly ||
                (Tracking && tracker.Hint.Contains("冲突")) || !VisionService.SafeRefresh(f))return;
            var evidence=CardFusion.Columns(f);
            if(evidence==null || evidence.Length!=scene.Cards.Count)return;
            var exact=scene.Cards.Where((c,i)=>!evidence[i].Conflict && evidence[i].Exact==c.Id)
                .Select(c=>c.Id).ToArray();
            if(exact.Length>0 && exact.Length<scene.Cards.Count)
                EditableArchive?.Offer(query.Round,exact,Tracking && deferRound,now,true,bonusOffer);
        }
        private void ArchivePartial(ScanFrame f,Scene partial,long now)
        {
            if(verifiedBirth<=0 || !processingFrame || !archiveEnabled || partial==null ||
               partial.Partial==null || !partial.Partial.From(f) || !partial.Partial.Valid(partial,f.Width,f.Height) ||
               partial.PracticeSurface || partial.PresentationOnly || partial.DraftContext ||
               (Tracking && tracker.Hint.Contains("冲突")) || !VisionService.SafeRefresh(f))return;
            var ids=partial.Cards.Where(c=>Book.Augments.Any(a=>a.Id==c.Id && a.Name==c.Label))
                .Select(c=>c.Id).ToArray();
            if(partial.Status.Contains("近似"))
            {
                var columns=CardFusion.Columns(f);
                if(columns==null)return;
                ids=ids.Where(id=>columns.Any(col=>col!=null && !col.Conflict && col.Exact==id)).ToArray();
            }
            if(ids.Length==0)return;
            EditableArchive?.Offer(query.Round,ids,Tracking && deferRound,now,true,bonusOffer);
        }
        private void BeginVerifiedArchive(long birth)
        {
            if(reconnectPending && journal!=null)
            {
                sessionStamp=birth;sessionKey=journal.Key;
            }
            else if(sessionStamp!=birth)
            {
                FlushArchive();
                sessionStamp=birth;sessionKey=MatchJournal.KeyFor(birth);journal=null;retryArchive=0;
            }
            reconnectPending=false;
            if(journal==null)
            {
                var saved=AutoArchive.Load(sessionKey);
                journal=new MatchJournal(sessionKey,saved);
            }
            archiveFrame=true;
            if(query.Confirmed)journal.Identify(query.Hero.Id);
        }
    }
}
