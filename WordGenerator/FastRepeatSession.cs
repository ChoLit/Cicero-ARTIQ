using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Formatters.Binary;
using DataStructures;
using CiceroRepeat;

namespace WordGenerator
{
    internal sealed class FastRepeatSession
    {
        // Serialize all sequence fields, but ignore List capacity and edit counter.
        // Each loop expansion/removal changes this counter without changing output.
        sealed class Steps : ISerializationSurrogate
        {
            internal List<TimeStep> root;
            internal TimeStep[] originals;
            public void GetObjectData(object obj, SerializationInfo info, StreamingContext ctx)
            {
                info.AddValue("ordered", ReferenceEquals(obj, root) ? originals : ((List<TimeStep>)obj).ToArray());
            }
            public object SetObjectData(object obj, SerializationInfo info, StreamingContext ctx, ISurrogateSelector selector)
            { throw new NotSupportedException(); }
        }

        // Per-run scratch storage. Never compare capacity or stale trailing bytes.
        // Keep a separate, exact-length copy only when the accepted snapshot changes.
        private MemoryStream scratch = new MemoryStream();
        private const int MaxRetainedCapacity = 8 * 1024 * 1024;

        private TimeStep[] originals;
        private byte[] beforeExpansion;
        private long captureMs;
        private bool previousCompact;

        // Called immediately before the stock loop expander, after variable preview.
        internal void CaptureLoopInput(SequenceData sequence)
        {
            beforeExpansion = null;
            originals = null;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            foreach (TimeStep step in sequence.TimeSteps)
                if (step.LoopCopy) return; // Never discard pre-existing copies.
            WriteSnapshot(sequence, null);
            originals = sequence.TimeSteps.ToArray();
            beforeExpansion = EqualBytes(previous) ? previous : scratch.ToArray();
            captureMs = timer.ElapsedMilliseconds;
        }

        private bool HasOriginalOrder(SequenceData sequence)
        {
            var live = sequence.TimeSteps;
            int pos = 0;
            for (int start = 0; start < originals.Length;)
            {
                var group = originals[start].MyTimestepGroup;
                int end = start + 1;
                while (end < originals.Length && ReferenceEquals(originals[end].MyTimestepGroup, group)) end++;
                for (int k = start; k < end; k++)
                    if (pos >= live.Count || !ReferenceEquals(live[pos++], originals[k])) return false;

                if (group != null && group.LoopTimestepGroup)
                {
                    int count = group.LoopCountInt;
                    for (int repeat = 1; repeat < count; repeat++)
                        for (int k = start; k < end; k++)
                        {
                            if (pos >= live.Count) return false;
                            var copy = live[pos++];
                            if (!copy.LoopCopy || !ReferenceEquals(copy.loopOriginalCopy, originals[k])) return false;
                        }
                }
                start = end;
            }
            return pos == live.Count && pos > originals.Length;
        }

        private void WriteSnapshot(SequenceData expanded, TimeStep[] source)
        {
            scratch.SetLength(0);
            var selector = new SurrogateSelector();
            var ctx = new StreamingContext(StreamingContextStates.Persistence);
            selector.AddSurrogate(typeof(List<TimeStep>), ctx, new Steps { root = source == null ? null : expanded.TimeSteps, originals = source });
            new BinaryFormatter(selector, ctx).Serialize(scratch, expanded);
        }

        private bool EqualBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length != scratch.Length) return false;
            byte[] data = scratch.GetBuffer();
            for (int i = 0; i < bytes.Length; i++)
                if (bytes[i] != data[i]) return false;
            return true;
        }
        private string address, ticket;
        private RepeatLink link;
        private byte[] previous;
        private bool unavailable;

        internal bool Active { get { return ticket != null; } }

        internal bool Select(ServerManager servers, DateTime stamp, int iteration, SequenceData expanded, Action<string> log)
        {
            if (unavailable || servers.ConnectedServersCount != 1)
            {
                ticket = null;
                return false;
            }
            string target = null;
            foreach (ServerInfo si in servers.Servers)
                if (servers.isServerConnected(si)) target = si.ServerAddress;
            if (String.IsNullOrEmpty(target)) { ticket = null; return false; }
            try
            {
                if (link == null || address != target)
                {
                    ticket = null;
                    address = target;
                    link = (RepeatLink)Activator.GetObject(typeof(RepeatLink),
                        "tcp://" + target + ":5678/" + RepeatLink.Route);
                    if (!Timed(() => link.Enabled(),4000)) { unavailable = true; return false; }
                }
                return SelectCore(link,stamp,iteration,expanded,log);
            }
            catch (TimeoutException) { throw; }
            catch (Exception e)
            {
                log("Fast repeat unavailable, using normal upload: " + e.Message);
                unavailable = true;
                ticket = null;
                return false;
            }
        }

        internal bool SelectCore(RepeatLink service, DateTime stamp, int iteration, SequenceData expanded, Action<string> log)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            // Re-read the live inputs at send time. Any mismatch falls back to
            // comparing the entire expanded graph in a separate cache domain.
            var captured = beforeExpansion;
            beforeExpansion = null;
            bool compact = captured != null && HasOriginalOrder(expanded);
            if (compact)
            {
                WriteSnapshot(expanded, originals);
                compact = EqualBytes(captured);
            }
            originals = null;
            if (!compact) WriteSnapshot(expanded, null);
            bool identical = compact == previousCompact && EqualBytes(previous);
            long checkEnd = timer.ElapsedMilliseconds;
            long compareMs = checkEnd + (captured == null ? 0 : captureMs);
            long bytes = scratch.Length;
            string prior = ticket;
            string next = null;
            if (ticket != null && identical)
                next = Timed(() => service.SelectSequence(stamp.Ticks,iteration,prior,null),4000);
            bool reused = !String.IsNullOrEmpty(next);
            if (!reused) next = Timed(() => service.SelectSequence(stamp.Ticks,iteration,null,expanded),4000);
            ticket = String.IsNullOrEmpty(next) ? null : next;
            previousCompact = compact;
            if (ticket == null) previous = null;
            else if (!identical) previous = compact ? captured : scratch.ToArray();
            if (scratch.Capacity > MaxRetainedCapacity) scratch = new MemoryStream();
            log(String.Format("Sequence check ms: snapshot/compare={0}, select={1}, bytes={2}, identical={3}, compact={4}",
                compareMs, timer.ElapsedMilliseconds - checkEnd, bytes, identical, compact));
            if (ticket != null) log(reused ? "Fast repeat: sequence upload skipped." : "Fast repeat: full sequence sent.");
            return ticket != null;
        }

        private static T Timed<T>(Func<T> query, int milliseconds)
        {
            IAsyncResult pending = query.BeginInvoke(null, null);
            using (var wait = pending.AsyncWaitHandle)
            {
                if (!wait.WaitOne(milliseconds)) throw new TimeoutException("Repeat service timed out");
                return query.EndInvoke(pending);
            }
        }

        internal int Completion()
        {
            string current = ticket;
            try { return Timed(() => link.Completion(current),3000); }
            catch (Exception) { return -1; }
        }
        // The original logger uses seconds. Avoid losing shots when a cycle drops below one second.
        internal static string SaveCollision(RunLog record)
        {
            var settings = record.RunSettings;
            string dir = Path.Combine(DataStructures.UtilityClasses.NamingFunctions.get_fileDirectory(settings), "RunLogs");
            string stem = DataStructures.UtilityClasses.NamingFunctions.get_fileStamp(record.RunSequence,settings,record.RunTime);
            string path = Path.Combine(dir,stem + "-" + record.RunTime.ToString("fffffff") + "-" + Guid.NewGuid().ToString("N").Substring(0,8) + ".clg");
            using (var stream = new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                new BinaryFormatter().Serialize(stream,record);
            return path;
        }
    }
}
