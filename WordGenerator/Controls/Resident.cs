using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Threading;

namespace WordGenerator.Artiq {
    // Code is the structural cache key. Numbers supplied via RPC are deliberately
    // excluded from it. Every shot is still validated by NiPlan before reuse.
    internal sealed class ResidentSpec {
        internal string Source;
        internal bool DwellOnly;
        readonly List<string> sections=new List<string>();
        readonly List<long[]> traces=new List<long[]>();
        readonly List<string> operations=new List<string>();
        int ramStep;
        readonly List<double> tones=new List<double>();
        readonly List<long> windows=new List<long>();
        readonly StringBuilder update=new StringBuilder(), stop=new StringBuilder();
        string ramData="[]";
        internal bool Ram;
        internal int DdsCount;
        internal int FrameCount;
        static string Num(double v){
            if(double.IsNaN(v)||double.IsInfinity(v))throw new IOException("Invalid resident parameter.");
            return v.ToString("R",CultureInfo.InvariantCulture);
        }
        static string Vector(IEnumerable<double> v){return "["+String.Join(",",v.Select(Num))+"]";}
        string Flag(string signature){
            sections.Add(signature);
            return "changed["+(sections.Count-1)+"] != 0";
        }
        internal void Dac(string d,int port){
            stop.AppendLine("        "+d+".write_dac("+port+", 0.0)\n        delay(2*us)\n        "+d+".load()\n        delay(2*us)");
        }
        internal void Gate(string pin){stop.AppendLine("        "+pin+".off()\n        delay_mu(16)");}
        internal void Tone(string d,Burst t){
            int k=tones.Count;
            var v=new[]{t.MHz,t.Amplitude,(t.Degrees+360)%360/360};
            tones.AddRange(v);DdsCount++;
            update.AppendLine("        if "+Flag(Vector(v))+":")
                .AppendLine("            self.core.break_realtime()")
                .AppendLine("            "+d+".sw.off()\n            delay_mu(16)")
                .AppendLine("            "+d+".set(freqs["+k+"]*MHz, amplitude=freqs["+(k+1)+"], phase=freqs["+(k+2)+"])");
        }
        int Opcode(string command){
            int id=operations.IndexOf(command);
            if(id>=0)return id;
            operations.Add(command);
            return operations.Count-1;
        }
        // Each record contains the event count, (time, opcode) pairs, and the trace duration.
        // OpCodes are generated from validated hardware only. No user-supplied Python is evaluated.
        // DMA argument values travel in the existing exact float64 payload.
        // Include them in the DMA signature even when event offsets stay unchanged.
        // Sparse DD splits a group after commands are generated. Track dependencies
        // by command so that a retune invalidates the record that actually uses it.
        readonly Dictionary<string,string> dmaArguments=new Dictionary<string,string>();
        internal string DmaCommand(string format,params int[] words){
            var args=words.Select(w=>(object)("int32("+Carrier(w)+")")).ToArray();
            string cmd=String.Format(CultureInfo.InvariantCulture,format,args);
            dmaArguments.Add(cmd,String.Join(",",words));
            return cmd;
        }
        internal void Frame(int i,SortedDictionary<long,List<string>> events,long length,Func<long,long> mu){
            if(i!=traces.Count)throw new InvalidOperationException("Trace order mismatch.");
            var words=new List<long>{0};
            var arguments=new StringBuilder();
            foreach(var pair in events){
                foreach(string cmd in pair.Value.OrderBy(x=>x.Contains("write_dac")?3:x.Contains(".load(")?2:x.Contains("pulse_mu")?1:0)){
                    words.Add(mu(pair.Key));words.Add(Opcode(cmd));words[0]++;
                    string values;
                    if(dmaArguments.TryGetValue(cmd,out values))arguments.Append('|').Append(values);
                }
            }
            words.Add(mu(length));
            traces.Add(words.ToArray());
            Flag(String.Join(",",words)+arguments.ToString());FrameCount++;
        }

        void RenderRecords(){
            update.AppendLine("        for trace in range("+traces.Count+"):")
                .AppendLine("            if changed["+DdsCount+" + trace] != 0:")
                .AppendLine("                count = int32(times[pos])")
                .AppendLine("                pos += 1")
                .AppendLine("                with self.core_dma.record(self.names[trace]):")
                .AppendLine("                    for event in range(count):")
                .AppendLine("                        at_mu(times[pos])")
                .AppendLine("                        op = int32(times[pos+1])")
                .AppendLine("                        pos += 2");
            for(int i=0;i<operations.Count;i++)
                update.AppendLine("                        "+(i==0?"if":"elif")+" op == "+i+":")
                    .AppendLine("                            "+operations[i]);
            update.AppendLine("                    at_mu(times[pos])")
                .AppendLine("                    pos += 1");
        }
        SparseRecords sparse;
        internal void PairSchedule(SparseRecords records){sparse=records;}
        internal string Carrier(double value){
            tones.Add(value);
            return "freqs["+(tones.Count-1)+"]";
        }
        readonly List<string> cellWords=new List<string>();
        readonly List<string> cellSetup=new List<string>();
        readonly List<double> carriers=new List<double>();
        internal void CellRam(string loader,List<int> data,double carrier){
            carriers.Add(carrier);
            cellSetup.Add("        rb_words = [int32(0)] * "+data.Count+
                "\n        for j in range("+data.Count+"):\n            rb_words[j] = aw[ram_pos+j]\n        ram_pos += "+data.Count+"\n"+loader);
            cellWords.Add(String.Join(",",data));
        }
        internal void AddInline(InlineBank bank,SparseRecords records){
            sparse=records;singleRf=Ram=true;
            ramData=bank.Data;
            update.AppendLine("        if "+Flag(ramData)+":").AppendLine("            rb_words = aw")
                .AppendLine(Indent(new StringBuilder(bank.Load)));
            stop.AppendLine(RbTrace.Shutdown);
        }
        bool singleRf;
        string profiles,playback;
        bool echo;
        internal void AddRb(RbTrace rb){
            singleRf=Ram=true;
            if(rb.ProfileMode){
                echo=rb.IsEcho;
                playback=rb.PlaybackCode;
                profiles=rb.Packed;
                if(!echo)sections[0]+=":"+profiles;
            }
            if(echo)update.AppendLine(@"        if len(ew) > 0 and ew[0] == -1:
            for k in range(1,len(ew),2):
                self.echo_codes[ew[k]] = ew[k+1]
        else:
            for k in range(len(ew)):
                self.echo_codes[k] = ew[k]");
            ramData=rb.Data;
            string flag=Flag(ramData);
            update.AppendLine("        if "+flag+":").AppendLine("            rb_words = aw")
                .AppendLine(Indent(new StringBuilder(rb.LoadProgram)));
            stop.AppendLine(RbTrace.Shutdown);
        }
        void AddRam(StringBuilder head,StringBuilder setup,StringBuilder pack,Database db,RamanGroup g){
            Ram=true;
            var p=g.Build();
            string board=PythonExport.CheckRamBoard(db,g,p);
            head.Insert(0,"from artiq.coredevice.ad9910 import RAM_MODE_RAMPUP, RAM_DEST_ASF, RAM_DEST_POWASF, RAM_DEST_FTW\n");
            head.AppendLine("        self.board = self.get_device("+Value.Quote(board)+")")
                .AppendLine("        self.ao = self.get_device("+Value.Quote(g.Aom)+")")
                .AppendLine("        self.eo = self.get_device("+Value.Quote(g.Eom)+")");
            setup.AppendLine("        self.ao.sw.off()\n        delay_mu(16)\n        self.eo.sw.off()\n        delay_mu(16)")
                 .AppendLine("        self.board.init()\n        self.board.set_profile(0, DEFAULT_PROFILE)");
            ramData="["+Vector(p.A.AsEnumerable().Reverse())+","+Vector(p.E.AsEnumerable().Reverse())+","+Num(g.AmpE)+"]";
            int k=tones.Count;
            var cfg=new[]{g.AttDb,g.FreqAMHz,g.FreqEMHz,g.AmpE};
            tones.AddRange(cfg);
            string flag=Flag(ramData+Vector(cfg)+":"+p.Step);
            ramStep=p.Step;
            pack.AppendLine("        if changed["+(sections.Count-1)+"]:")
                .AppendLine("            a, e, amp = ram\n            aw, ew = [0]*len(a), [0]*len(e)")
                .AppendLine("            self.ao.amplitude_to_ram(a, aw)")
                .AppendLine(g.Transfer?"            self.eo.frequency_to_ram([x*1e6 for x in e], ew)":"            self.eo.turns_amplitude_to_ram(e, [amp]*len(e), ew)");
            update.AppendLine("        if "+flag+":");
            foreach(string ch in new[]{"ao","eo"}){
                string d="self."+ch, words=ch[0]+"w";
                Gate(d+".sw");
                setup.AppendLine("        self.core.break_realtime()\n        "+d+".init()\n        "+d+".cfg_sw(False)");
                string dest=ch=="ao"?"RAM_DEST_ASF":g.Transfer?"RAM_DEST_FTW":"RAM_DEST_POWASF";
                string tune=ch=="eo"&&g.Transfer?"phase=0.0, amplitude=freqs["+(k+3)+"]":
                    "frequency=freqs["+(k+(ch=="ao"?1:2))+"]*MHz, amplitude=0.0";
                update.AppendLine("            self.core.break_realtime()")
                    .AppendLine("            "+d+".sw.off()\n            delay_mu(16)")
                    .AppendLine("            "+d+".set_att("+(ch=="ao"?"freqs["+k+"]":"3.0")+")")
                    .AppendLine("            "+d+".set_cfr1(ram_enable=0)\n            self.board.io_update.pulse_mu(8)")
                    .AppendLine("            "+d+".set_profile_ram(start=0, end=len("+words+")-1, step=int32(times[0]), profile=DEFAULT_PROFILE, mode=RAM_MODE_RAMPUP)")
                    .AppendLine("            self.board.io_update.pulse_mu(8)\n            delay(200*us)")
                    .AppendLine("            "+d+".write_ram("+words+")\n            delay(200*us)")
                    .AppendLine("            "+d+".set("+tune+", ram_destination="+dest+")")
                    .AppendLine("            "+d+".set_cfr1(ram_enable=1, ram_destination="+dest+(dest=="RAM_DEST_FTW"?", osk_enable=1":"")+")")
                    .AppendLine("            self.board.io_update.pulse_mu(8)");
            }
        }

        static string Indent(StringBuilder lines){
            return String.Join("\n",lines.ToString().Replace("\r","").Split('\n')
                .Where(x=>x.Length>0).Select(x=>"    "+x))+"\n";
        }
        internal void Build(StringBuilder head,StringBuilder setup,StringBuilder restore,List<ShotPlan> frames,Func<long,long> mu,Database db,RamanGroup ram){
            for(int i=0;i<frames.Count;i++){
                var f=frames[i];
                long delta=i==0?f.NiStart:f.NiStart-frames[i-1].NiStart;
                long tolerance=i==0?10000000000L:Math.Max(5000L,delta/10000);
                windows.Add(i==0?0:mu(Math.Max(0,delta-tolerance)));
                windows.Add(mu(checked(delta+tolerance)));
                windows.Add(f.TraceIndex);
                windows.Add(mu(f.Offset-f.PreRoll));
            }
            if(sparse!=null){
                var positions=new List<int>();
                foreach(var schedule in sparse.Schedule){
                    positions.Add(windows.Count);windows.Add(schedule.Length/2);windows.AddRange(schedule);
                }
                for(int i=0;i<frames.Count;i++)windows[i*4+2]=positions[frames[i].TraceIndex];
            }
            DwellOnly=frames.Count==0;
            if(!DwellOnly){
                RenderRecords();
                head.AppendLine("        self.names = ["+String.Join(",",Enumerable.Range(0,traces.Count).Select(i=>"'cicero_"+i+"'"))+"]");
            }
            var pack=new StringBuilder();
            if(cellWords.Count>0){
                Ram=true;
                pack.AppendLine("        aw = ram");
                // Keep flags after the DMA records. Only changed lanes consume packed words.
                update.AppendLine("        ram_pos = 0");
                for(int i=0;i<cellWords.Count;i++)
                    update.AppendLine("        if "+Flag(cellWords[i]+"|"+Num(carriers[i]))+":")
                        .AppendLine(Indent(new StringBuilder(cellSetup[i])));
            }
            if(profiles!=null)pack.AppendLine("        aw, ew = ram");
            else if(singleRf)pack.AppendLine("        aw = ram");
            if(ram!=null)AddRam(head,setup,pack,db,ram);
            head.AppendLine("        self.windows = [int64(0)] * "+Math.Max(1,windows.Count));
            if(echo)head.AppendLine("        self.echo_codes = [int32(0)] * 412");
            if(profiles!=null)head.AppendLine(playback);
            head.AppendLine(@"
    @rpc
    def command(self) -> TInt32:
        import sys, json, os
        line = sys.stdin.readline().lstrip(chr(65279))
        if not line or os.path.exists('cancel'):
            return 0
        self.tag, action, self.payload = json.loads(line)
        return action

    @rpc
    def parameters(self) -> TTuple([TList(TInt32), TList(TInt64), TList(TFloat), TList(TInt32), TList(TInt32)]):
        if self.cancelled():
            raise ValueError('Cancelled before parameter transfer')
        changed, times, freqs, ram = self.payload
        aw, ew = [], []")
                .Append(pack)
                .AppendLine(@"        return (changed, [int64(t) for t in times], [float(f) for f in freqs], aw, ew)

    @rpc
    def cancelled(self) -> TBool:
        import os
        return os.path.exists('cancel')

    @rpc
    def ready(self):
        print('READY ' + str(self.tag), flush=True)

    @rpc
    def loaded(self):
        print('LOADED ' + str(self.tag), flush=True)

    @rpc
    def done(self):
        print('DONE ' + str(self.tag), flush=True)

    @kernel
    def configure(self):
        changed, times, freqs, aw, ew = self.parameters()
        self.core.break_realtime()")
                .AppendLine(@"        pos = 2
        if times[1] != 0:
            for i in range(len(self.windows)):
                self.windows[i] = times[pos]
                pos += 1")
                .Append(update).AppendLine("        self.core.break_realtime()").Append(restore)
                .AppendLine(@"        self.core.wait_until_mu(now_mu())");
            if(DwellOnly){
                // No trigger input, DMA, or reinitialization between unchanged shots.
                // Acknowledge every shot from the Core, even on a cache hit.
                head.AppendLine(@"
    @kernel
    def run(self):
        self.core.reset()
        try:").Append(Indent(setup)).AppendLine(@"            action = self.command()
            while action == 1 or action == 3:
                if action == 1:
                    self.configure()
                self.loaded()
                action = self.command()
            if action != 0:
                raise ValueError('Invalid Dwell command')
        finally:
            self.core.break_realtime()").Append(Indent(stop)).AppendLine(@"            self.core.wait_until_mu(now_mu())

    def analyze(self):
        print('RELEASED', flush=True)");
                Source=head.ToString().Replace("\r","").Replace("from numpy import int64\n","from numpy import int64, int32\n");
                return;
            }
            head.AppendLine(@"

    @kernel
    def standby(self):
        handles = [self.core_dma.get_handle(self.names[i]) for i in range(len(self.names))]
        self.loaded()
        action = self.command()
        while action == 2:
            self.core.break_realtime()
            self.trigger.input()
            delay(10*us)
            self.trigger._set_sensitivity(1)
            self.core.wait_until_mu(now_mu())
            if self.cancelled():
                return 0
            self.ready()
            previous = self.core.get_rtio_counter_mu()
            for j in range(len(self.windows)//4):
                idx = 4*j
                earliest = previous + self.windows[idx]
                deadline = previous + self.windows[idx+1]
                handle = handles[int32(self.windows[idx+2])]
                offset = self.windows[idx+3]
                # cancelled() is a synchronous host RPC. Keep it away from
                # the expected edge. READY precedes NI start by a variable delay.
                guard_start = earliest - self.core.seconds_to_mu(0.05)
                guard_end = deadline
                if j == 0:
                    nominal = deadline - self.core.seconds_to_mu(10.0)
                    guard_start = nominal - self.core.seconds_to_mu(0.05)
                    guard_end = nominal + self.core.seconds_to_mu(0.2)
                edge = int64(-1)
                while edge < 0:
                    until = self.core.get_rtio_counter_mu() + self.core.seconds_to_mu(0.1)
                    if until >= guard_start and until < guard_end:
                        until = guard_end
                    if until > deadline:
                        until = deadline
                    edge = self.trigger.timestamp_mu(until)
                    if edge < 0 and (until == deadline or self.cancelled()):
                        break
                if edge < 0:
                    raise ValueError('Missing NI trigger')
                if edge < earliest or edge > deadline:
                    raise ValueError('Unexpected NI trigger spacing')
                previous = edge
                if self.core.get_rtio_counter_mu() >= edge + offset:
                    raise ValueError('Late NI edge processing: DMA start missed. Check NI timing and offset.')
                at_mu(edge + offset)
                self.core_dma.playback_handle(handle)
            self.core.break_realtime()
            self.trigger._set_sensitivity(0)
            self.core.wait_until_mu(now_mu())
            if self.trigger.timestamp_mu(self.core.get_rtio_counter_mu()) >= 0:
                raise ValueError('Unexpected extra NI edge')
            self.done()
            action = self.command()
        return action

    @kernel
    def run(self):
        self.core.reset()
        try:").Append(Indent(setup))
                .AppendLine(@"            action = self.command()
            while action == 1:
                self.configure()
                action = self.standby()
            if action != 0:
                raise ValueError('Invalid NI command')
        finally:
            self.core.break_realtime()
            self.trigger._set_sensitivity(0)
            delay_mu(16)").Append(Indent(stop))
                .AppendLine(@"            self.core.wait_until_mu(now_mu())

    def analyze(self):
        print('RELEASED', flush=True)");
            if(echo)head.Replace("                self.core_dma.playback_handle(handle)",@"                self.core_dma.playback_handle(handle)
                at_mu(edge + offset + 2000)
                self.play_profiles(self.echo_codes)");
            if(sparse!=null){
                head.Replace("range(len(self.windows)//4)","range("+frames.Count+")")
                    .Replace("                handle = handles[int32(self.windows[idx+2])]","")
                    .Replace("                at_mu(edge + offset)","")
                    .Replace("                self.core_dma.playback_handle(handle)",SparseRecords.Dispatch);
            }
            Source=head.ToString().Replace("\r","").Replace("from numpy import int64\n","from numpy import int64, int32\n");
        }
        internal string Payload(ResidentSpec old,out string message){
            if(old!=null&&old.Source!=Source)throw new InvalidOperationException("Incompatible kernel.");
            var flags=sections.Select((v,i)=>old==null||old.sections[i]!=v?1:0).ToArray();
            int firstCell=flags.Length-cellWords.Count;
            bool writeRam=Ram&&(cellWords.Count==0?flags.Last()!=0:flags.Skip(firstCell).Contains(1));
            bool echoChange=echo&&(old==null||old.profiles!=profiles);
            if(old!=null&&!echoChange&&!flags.Contains(1)&&windows.SequenceEqual(old.windows)){
                message="cache hit";return null;
            }
            message=(old==null?"cold":"update")+" / DMA "+flags.Skip(DdsCount).Take(FrameCount).Sum()+
                ", DDS "+flags.Take(DdsCount).Sum()+", RAM "+(writeRam?"write":"unchanged");
            bool sendWindows=!DwellOnly&&(old==null||!windows.SequenceEqual(old.windows));
            var times=new List<long>{ramStep,sendWindows?1:0};
            if(sendWindows)times.AddRange(windows);
            for(int i=0;i<traces.Count;i++)if(flags[DdsCount+i]!=0)times.AddRange(traces[i]);
            string body=writeRam?ramData:"[]";
            if(writeRam&&cellWords.Count!=0){
                var changed=cellWords.Where((data,i)=>flags[firstCell+i]!=0).ToArray();
                body="["+String.Join(",",changed)+"]";
                message+=" "+changed.Length+"/"+cellWords.Count+" DDS";
            }
            if(profiles!=null){
                string codes=(echo?echoChange:flags[0]!=0)?profiles:"[]";
                if(echoChange && old!=null){
                    var a=old.profiles.Trim('[',']').Split(',');
                    var b=profiles.Trim('[',']').Split(',');
                    if(a.Length==b.Length){
                        var patch=new StringBuilder("[-1");
                        for(int k=0;k<b.Length;k++)if(a[k]!=b[k])patch.Append(",").Append(k).Append(",").Append(b[k]);
                        if(patch.Length+1<codes.Length)codes=patch.Append("]").ToString();
                    }
                    message+=" / echo "+(codes.StartsWith("[-1,")?"delta":"full");
                }
                body="["+body+","+codes+"]";
            }
            return "[["+String.Join(",",flags)+"],["+String.Join(",",times)+"],"+Vector(tones)+","+body+"]";
        }
    }

    internal sealed class ResidentSession : IDisposable {
        readonly string devices,folder,source;
        Process process;
        Task<string> errors;
        ResidentSpec loaded;
        long tag;
        bool armed;
        Task<string> pending;
        internal bool AwaitingTrigger {get{return armed&&Alive&&pending!=null&&!pending.IsCompleted;}}
        internal bool Alive {
            get {
                var p=process;
                try{return p!=null&&!p.HasExited;}
                catch(InvalidOperationException){return false;}
            }
        }
        internal bool Matches(NiPlan p){return Alive&&source==p.Spec.Source&&devices==p.Devices;}
        internal ResidentSession(NiPlan p){
            source=p.Spec.Source;devices=p.Devices;
            folder=Path.Combine(Path.GetTempPath(),"CiceroResident-"+Guid.NewGuid().ToString("N"));
            try{
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder,"device_db.py"),devices,new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(folder,"resident.py"),source,new UTF8Encoding(false));
                var bin=ArtiqRunner.bin;
                var si=new ProcessStartInfo(Path.Combine(bin,"artiq_run.exe"),"resident.py"){
                    WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                    RedirectStandardOutput=true,RedirectStandardError=true};
                si.EnvironmentVariables["PATH"]=bin+";"+Environment.GetEnvironmentVariable("PATH");
                si.EnvironmentVariables["PYTHONUTF8"]="1";
                process=Process.Start(si);
                errors=process.StandardError.ReadToEndAsync();
            }catch{Dispose();throw;}
        }
        void Wait(string expected,int timeout,CancellationToken cancel=default(CancellationToken)){
            var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<timeout){
                var line=pending??process.StandardOutput.ReadLineAsync();
                pending=null;
                if(!line.Wait(Math.Max(1,timeout-(int)watch.ElapsedMilliseconds),cancel))break;
                var s=line.Result;
                if(s==expected)return;
                if(s==null){
                    var e=errors.Wait(300)?errors.Result:"";
                    throw new IOException("Missing "+expected+". "+e.Substring(Math.Max(0,e.Length-850)));
                }
                if(s.StartsWith("READY ")||s.StartsWith("LOADED ")||s.StartsWith("DONE ")||s=="RELEASED")
                    throw new IOException("Stale ARTIQ response: "+s);
            }
            throw new TimeoutException("Timeout awaiting "+expected+".");
        }
        void Send(int action,string body,int limit,CancellationToken cancel=default(CancellationToken)){
            cancel.ThrowIfCancellationRequested();
            if(!Alive)throw new IOException("Resident kernel exited. Check hardware.");
            string line="["+(++tag)+","+action+","+body+"]";
            if(!process.StandardInput.WriteLineAsync(line).Wait(limit,cancel))throw new TimeoutException("ARTIQ command stalled.");
        }
        internal string Load(ResidentSpec spec,CancellationToken cancel=default(CancellationToken)){
            if(armed||!Alive)throw new IOException("Kernel unavailable.");
            string message;
            string body=spec.Payload(loaded,out message);
            if(body==null&&spec.DwellOnly){
                Send(3,"[]",1000,cancel);
                Wait("LOADED "+tag,1500,cancel);
            }else if(body!=null){
                Send(1,body,60000,cancel);
                Wait("LOADED "+tag,60000,cancel);
                loaded=spec;
            }
            return message;
        }
        internal void Arm(CancellationToken cancel=default(CancellationToken)){
            if(armed||loaded==null)throw new InvalidOperationException("Not prepared.");
            var timer=Stopwatch.StartNew();
            armed=true;
            Send(2,"[]",500,cancel);
            int remaining=500-(int)timer.ElapsedMilliseconds;
            if(remaining<=0)throw new TimeoutException("Arm request exceeded 500 ms.");
            Wait("READY "+tag,remaining,cancel);
            pending=process.StandardOutput.ReadLineAsync();
        }
        internal void Finish(CancellationToken cancel=default(CancellationToken),int timeout=15000){
            if(!armed)throw new InvalidOperationException("Not armed.");
            Wait("DONE "+tag,timeout,cancel);armed=false;
        }
        internal void Release(){
            try{
                if(armed)throw new InvalidOperationException("Shot in progress.");
                Send(0,"[]",1000);Wait("RELEASED",3000);
                if(!process.WaitForExit(2000)||process.ExitCode!=0)throw new IOException("Check ARTIQ outputs.");
            }finally{Dispose();}
        }
        public void Dispose(){
            try{
                if(process!=null){
                    try{
                        if(Alive){
                            try{File.WriteAllText(Path.Combine(folder,"cancel"),"");}catch(Exception e){Trace.WriteLine(e);}
                            try{process.StandardInput.Close();}catch(Exception e){Trace.WriteLine(e);}
                            if(!process.WaitForExit(1800)){process.Kill();process.WaitForExit(1500);}
                        }
                    }finally{process.Dispose();process=null;}
                }
                if(Directory.Exists(folder))Directory.Delete(folder,true);
            }catch(Exception ex){Trace.WriteLine(ex);}
        }
    }
}

