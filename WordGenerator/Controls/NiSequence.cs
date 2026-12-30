using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using InvalidDataException=System.IO.InvalidDataException;
using System.Text;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Globalization;
using DataStructures;

namespace WordGenerator.Artiq {
    internal sealed class ShotPlan {
        internal DacLibrary Analog;
        internal List<DacSample> Dac=new List<DacSample>();
        internal ChannelGroup Group=new ChannelGroup();
        internal List<IdleValue> Dwell=new List<IdleValue>();
        internal HashSet<string> Lows=new HashSet<string>();
        internal List<long> Starts=new List<long>();
        internal RamanGroup Ram;
        internal RbTrace Rb;
        internal List<InlinePulse> Inline=new List<InlinePulse>();
        internal string InlineInfo;
        internal bool ShortTrigger,Paired;
        internal long Length,Offset,NiStart,PreRoll;
        internal string Name;
        internal int TraceIndex;
        internal ShotPlan At(long start){
            var frame=(ShotPlan)MemberwiseClone();
            frame.NiStart=start;
            return frame;
        }
        internal ChannelGroup Preview(){
            var plot=Group.Copy();
            plot.Pulses.RemoveAll(b=>b.Samples!=null);
            var dense=Group.Pulses.Where(b=>b.Samples!=null).Sum(b=>(long)b.Samples.Length)>65536;
            foreach(var b in Group.Pulses.Where(b=>b.Samples!=null)){
                if(dense){plot.Pulses.Add(b.Copy());continue;}
                for(int j=0;j<b.Samples.Length;j++){
                    int w=b.Samples[j];
                    plot.Pulses.Add(new Burst{Device=b.Device,Kind="AD9910",StartNs=b.StartNs+448+j*b.Tick,WidthNs=b.Tick,MHz=b.MHz,Amplitude=((w>>2)&16383)/16383.0,Degrees=(w>>16)*360.0/65536});
                }
            }
            if(Rb!=null)Rb.Preview(plot);
            foreach(var pulse in Inline)pulse.Preview(plot,Inline.Count>128);
            if(Ram!=null){
                var profile=Ram.Build();
                foreach(var t in Starts)foreach(var dev in new[]{Ram.Aom,Ram.Eom})
                    plot.Pulses.Add(new Burst{Device=dev+" (RAM)",Kind="TTLOut",StartNs=t,WidthNs=profile.DtNs*profile.A.Count});
            }
            foreach(var lane in Dac.GroupBy(x=>x.Key)){
                var points=lane.OrderBy(x=>x.Load).ToArray();
                for(int i=0;i<points.Length;i++)plot.Pulses.Add(new Burst{Device=lane.Key,Kind="Zotino",Volts=(decimal)points[i].Value,
                    StartNs=points[i].Load,WidthNs=(i+1<points.Length?points[i+1].Load:Length)-points[i].Load});
            }
            return plot;
        }
    }
    // A profile number selects a tuple of addresses, one per chip on this board.
    internal sealed class BoardBank {
        internal readonly List<Dictionary<string,Burst>> Slots=new List<Dictionary<string,Burst>>();
        internal string Card;
        static bool Same(Burst a,Burst b){return a.Tick==b.Tick&&a.Samples.SequenceEqual(b.Samples);}
        internal void Assign(IEnumerable<Burst> window){
            var map=window.ToDictionary(x=>x.Device);
            int index=Slots.FindIndex(s=>s.Count==map.Count&&map.All(p=>s.ContainsKey(p.Key)&&Same(p.Value,s[p.Key])));
            if(index<0){
                if(Slots.Count>=7)throw new InvalidDataException("DDS profile limit (7) exceeded at "+map.First().Value.StartNs+" ns on "+String.Join(", ",map.Keys)+". Profile 7 is reserved for idle.");
                index=Slots.Count;Slots.Add(map);
            }
            foreach(var p in map.Values)p.Slot=index;
        }
        // AD9910 at 1 GHz, 1 ns/mu. Keep low bits exactly, even for long groups.
        internal static int Ftw(double mhz){
            double word=Math.Round((mhz*1e6)*(4294967296.0/1e9));
            if(!(word>=1&&word<=int.MaxValue))throw new InvalidDataException("DDS carrier outside the positive FTW range.");
            return (int)word;
        }
        internal static int Phase(double mhz,long ns){
            return (int)(unchecked((uint)Ftw(mhz)*(uint)ns)>>16);
        }
        internal static void Reference(ShotPlan frame,Database db){
            foreach(var b in frame.Group.Pulses.Where(p=>p.Samples!=null)){
                if(b.Unshifted==null)b.Unshifted=b.Samples;
                b.Samples=b.Unshifted;
                if(!db.Dds(b.Device).Tracking)continue;
                long update=frame.Offset+b.StartNs+448;
                if(update%4!=0)throw new InvalidDataException(b.Device+": align Tracking updates to 4 ns.");
                int delta=Phase(b.MHz,update)<<16;
                // Preserve ASF and zero-level guard words. Do not mutate shared Repeat arrays.
                b.Samples=b.Unshifted.Select(x=>(x&65532)==0?x:unchecked(x+delta)).ToArray();
            }
        }
        internal static string Usage(ShotPlan frame,Database db){
            Reference(frame,db);
            var rows=new List<string>();int waitUs=0;
            foreach(var board in frame.Group.Pulses.Where(b=>b.Samples!=null).GroupBy(b=>db.Devices[b.Device].Get("arguments").Get("cpld_device").Text)){
                var bank=new BoardBank();
                foreach(var cluster in board.GroupBy(b=>b.StartNs))bank.Assign(cluster);
                var sizes=new List<string>();
                foreach(string key in board.Select(b=>b.Device).Distinct()){
                    var tones=frame.Group.Pulses.Where(b=>b.Device==key).ToArray();
                    if(tones.Any(t=>t.Samples==null))throw new InvalidDataException(key+": use either RAM or Constant throughout the shot.");
                    var words=new List<int>();bank.Load("self.rb",key,"80",words);
                    // Explicit delay() calls in RbTrace.Program. SPI, RPC and compilation are additional.
                    waitUs+=4032+(words.Count<=128?0:200*((words.Count-1)/64));
                    sizes.Add(key+" "+words.Count+"/1024");
                }
                rows.Add(board.Key+" "+bank.Slots.Count+"/7 profiles | RAM "+String.Join(", ",sizes));
            }
            return rows.Count==0?"":String.Join("   ",rows)+" | full reload waits "+(waitUs/1000m)+" ms + I/O";
        }
        internal string Load(string d,string key,string mhz,List<int> words,bool tracking=false){
            var setup=new StringBuilder();
            var used=new Dictionary<int,Burst>();
            var profiles=new List<string>();
            for(int slot=0;slot<Slots.Count;slot++){
                Burst wave=null;
                if(Slots[slot].TryGetValue(key,out wave)){
                    // Profiles carry their own stride. Identical words share addresses even at different rates.
                    var found=used.FirstOrDefault(p=>p.Value.Samples.SequenceEqual(wave.Samples));
                    int first=found.Value==null?words.Count:found.Key;
                    if(found.Value==null){used.Add(first,wave);words.AddRange(wave.Samples);}
                    profiles.Add("start="+first+", end="+(first+wave.Samples.Length-1)+", step="+(wave.Tick/4));
                }else profiles.Add(null);
            }
            if(words.Count>1022)throw new InvalidDataException(key+": RAM requires "+(words.Count+2)+"/1024 words including guard and idle.");
            // Resolve missing lanes and profile 7 only after the last unique waveform.
            string idle="start="+words.Count+", end="+(words.Count+1)+", step=4";
            profiles.Add(idle);
            for(int slot=0;slot<profiles.Count;slot++)
                setup.AppendLine("        self.rb.set_profile_ram("+(profiles[slot]??idle)+", profile="+(slot==Slots.Count?7:slot)+", mode=RAM_MODE_RAMPUP)");
            words.AddRange(new[]{0,0});words.Reverse();
            setup.AppendLine("        self.card.io_update.pulse_mu(8)");
            return RbTrace.Program.Replace("        self.rb.set(80.0*MHz",setup+"        self.rb.set("+mhz+"*1.0*MHz")
                .Replace("amplitude=0.25, ram_destination=RAM_DEST_POWASF","amplitude=0.0, ram_destination=RAM_DEST_POWASF")
                .Replace("phase_autoclear=1",tracking?"phase_autoclear=1":"phase_autoclear=0").Replace("self.rb",d).Replace("self.card",d+".cpld");
        }
    }
    internal sealed class NiPlan {
        internal SequenceData Output;
        internal sealed class EndState {
            internal SequenceData Source;
            internal string Profile,Mapping;
            internal int Version;
            internal readonly Dictionary<string,Burst> Levels=new Dictionary<string,Burst>();
            internal EndState(SequenceData source,Database db,string mapping=null){
                Source=source;Mapping=mapping??db.Render();Profile=HardwareManager.Profile;Version=NiWorker.EditVersion;
            }
            internal bool SameStation(Database db){return Profile==HardwareManager.Profile&&Mapping==db.Render();}
            internal bool Matches(SequenceData seq,Database db){
                return seq!=null&&Source==seq&&Version==NiWorker.EditVersion&&SameStation(db);
            }
            internal void Analog(IEnumerable<DacSample> samples){
                foreach(var lane in samples.GroupBy(a=>a.Key)){
                    var last=lane.Last();
                    Levels[lane.Key]=new Burst{Device=last.Device,Kind="Zotino",Volts=(decimal)last.Value};
                }
            }
        }
        internal EndState Terminal;
        internal string Code,Devices;
        internal ResidentSpec Spec;
        internal readonly List<ShotPlan> Frames=new List<ShotPlan>();
        internal static bool TriggerConflict(DigitalDataPoint point){
            return point!=null&&(point.usesPulse()||point.variable!=null||point.ManualValue&&!point.DigitalContinue);
        }
        internal static string LineName(LogicalChannel c){return c.Name+" / "+c.HardwareChannel.ServerName+" / "+c.HardwareChannel.physicalChannelName();}
        internal static bool Required(SequenceData seq){return SequenceBook.Used(seq);}
        internal static SequenceData ListCopy(SequenceData original){
            var copy=(SequenceData)Common.createDeepCopyBySerialization(original);
            using(var stream=new MemoryStream()){
                SequenceBook.Write(stream,original);SequenceBook.Read(stream,copy);
            }
            return copy;
        }
        internal static void ResolveIteration(SequenceData copy,SettingsData settings,int i){
            copy.ListIterationNumber=i;
            foreach(var v in copy.Variables){
                v.PermanentVariable=settings.PermanentVariables.ContainsKey(v.VariableName);
                if(v.PermanentVariable)v.PermanentValue=settings.PermanentVariables[v.VariableName];
            }
            foreach(var v in copy.Variables)if(v.DerivedVariable&&v.parseVariableFormula(copy.Variables)!=null)
                throw new InvalidDataException("Invalid derived variable: "+v.VariableName);
            var mode=copy.Variables.FirstOrDefault(v=>v.VariableName=="SeqMode");
            if(mode!=null){
                int k=(int)mode.VariableValue;
                if(k<0||k>=copy.SequenceModes.Count)throw new InvalidDataException("Invalid SeqMode.");
                copy.CurrentMode=copy.SequenceModes[k];SequenceMode.applySequenceMode(copy,copy.CurrentMode);
            }
        }
        // Set Repeat uses an independent, innermost List 10. Only skip its
        // interior when neither counter can influence the resolved ARTIQ plan.
        internal static int PreflightStride(SequenceData s,SequenceBook book){
            var lists=s.Lists;
            int last=ListData.NLists-1;
            var values=lists.Lists[last];
            if(!lists.ListEnabled[last]||values==null||values.Count<2)return 1;
            for(int k=last-1;k>=0;k--)if(lists.ListEnabled[k]){
                if(!lists.Cross[k])return 1;
                break;
            }
            var owners=s.Variables.Where(v=>v.ListDriven&&v.ListNumber==last+1).ToArray();
            if(owners.Length!=1||s.Variables.Count(v=>v.VariableName=="CiceroRepeatIndex")!=1||owners[0].VariableName!="CiceroRepeatIndex"||
                owners[0].Description!="Cicero Set Repeat - zero-based shot within point"||
                owners[0].DerivedVariable||owners[0].IsSpecialVariable)return 1;
            for(int k=0;k<values.Count;k++)if(values[k]!=k)return 1;
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){owners[0].VariableName};
            foreach(var v in s.Variables.Where(v=>v.IsSpecialVariable&&v.MySpecialVariableType==Variable.SpecialVariableType.IterationNum))
                names.Add(v.VariableName);
            if(names.Contains("SeqMode")||names.Any(String.IsNullOrEmpty)||
                s.Variables.Any(v=>v.DerivedVariable&&names.Any(n=>v.VariableFormula.IndexOf(n,StringComparison.OrdinalIgnoreCase)>=0)))return 1;
            Func<DimensionedParameter,bool> varies=p=>p.myParameter.variable!=null&&names.Contains(p.myParameter.variable.VariableName);
            if(s.TimeSteps.Any(t=>varies(t.StepDuration))||s.TimestepGroups.Any(g=>g.LoopTimestepGroup&&varies(g.LoopCount)))return 1;
            // Common waveform interpolation and DAC expressions can read arbitrary variables.
            foreach(var step in book.Groups.SelectMany(g=>g.Steps).Where(x=>x.Enabled)){
                if(step.AnalogIndex>=0||names.Contains(step.DurationVariable)||names.Contains(step.FrequencyVariable)||
                    step.Bindings.Any(b=>names.Contains(b.Variable))||step.Rb!=null&&step.Rb.Linked||
                    step.Cells.Any(c=>c.Wave!=null&&c.Wave.Linked||c.FromLibrary&&book.WaveLibrary.Any(w=>w.Name==c.LibraryName&&w.Wave!=null&&w.Wave.Linked)))return 1;
            }
            return values.Count;
        }
        // Only compare resolved inputs within one private list copy. Never cache across edits.
        static string PreflightKey(SequenceData seq,Variable[] inputs){
            var key=new StringBuilder();
            foreach(var v in inputs)key.Append(BitConverter.DoubleToInt64Bits(v.VariableValue)).Append(',');
            key.Append('|');
            foreach(var t in seq.TimeSteps){
                if(!t.StepEnabled){key.Append('-').Append(',');continue;}
                key.Append(BitConverter.DoubleToInt64Bits(t.StepDuration.getBaseValue())).Append(',');
            }
            key.Append('|');
            foreach(var g in seq.TimestepGroups)if(g.LoopTimestepGroup)key.Append(g.LoopCountInt).Append(',');
            return key.ToString();
        }
        // Resolve each native list index on an independent sequence. No worker, device or server is opened.
        internal static int CheckList(SequenceData original,SettingsData settings,Database db,int first,System.Threading.CancellationToken cancel,Action<int,int> progress=null,Action<int> plansChecked=null){
            if(!original.Lists.ListLocked)throw new InvalidDataException("Lock the lists in Variables first.");
            int count=original.Lists.iterationsCount();
            if(first<0||first>=count)throw new InvalidDataException("Invalid first iteration.");
            if(!Required(original)||db==null)throw new InvalidDataException("Assign an ARTIQ group and configure the station first.");
            var copy=ListCopy(original);
            var book=SequenceBook.For(copy);
            string devices=new OverridePlan(db,new Dictionary<string,Burst>(),1,true).DatabaseText;
            int stride=PreflightStride(copy,book),checkedPlans=0;
            var seen=new HashSet<string>(StringComparer.Ordinal);
            var steps=book.Groups.SelectMany(g=>g.Steps).ToArray();
            bool reusable=!copy.Variables.Any(v=>v.VariableName=="SeqMode")&&
                !steps.Any(s=>s.AnalogIndex>=0||s.Rb!=null&&s.Rb.Linked||
                    s.Cells.Any(c=>c.FromLibrary||c.Wave!=null&&c.Wave.Linked));
            // Derived values, step durations and loop counts have already been resolved.
            var inputs=copy.Variables.Where(v=>!v.IsSpecialVariable||v.MySpecialVariableType!=Variable.SpecialVariableType.IterationNum||
                steps.Any(s=>s.DurationVariable==v.VariableName||s.FrequencyVariable==v.VariableName||
                    s.Bindings.Any(b=>b.Variable==v.VariableName))).ToArray();
            int inspected=0;
            for(int i=first;i<count;){
                cancel.ThrowIfCancellationRequested();
                try{
                    ResolveIteration(copy,settings,i);
                    string key=reusable?PreflightKey(copy,inputs):null;
                    if(key==null||!seen.Contains(key)){
                        // Only this private copy is expanded. Preflight does not send an NI buffer.
                        try{
                            copy.createLoopCopies();
                            var plan=BuildPlan(copy,settings,db,book,false,true,devices,true);
                            if(plan.Spec==null&&plan.Code==null)throw new InvalidDataException("No enabled ARTIQ steps.");
                            if(plan.Spec!=null){string change;plan.Spec.Payload(null,out change);}
                        }finally{copy.cleanupLoopCopies();}
                        checkedPlans++;
                        if(key!=null&&seen.Count<512)seen.Add(key);
                    }
                }catch(Exception ex){throw new InvalidDataException("Iteration #"+i+" of "+count+" (zero-based): "+ex.Message,ex);}
                inspected++;
                // Continue List may start in the middle of a repeat block.
                i+=Math.Min(count-i,stride-i%stride);
                if(progress!=null&&(inspected%50==1||i==count))progress(i,count);
            }
            if(plansChecked!=null)plansChecked(checkedPlans);
            return count-first;
        }
        internal static NiPlan Create(SequenceData seq,SettingsData settings,Database db,SequenceBook book,bool idleOnly=false,bool residentOnly=false,string verifiedDevices=null){
            return BuildPlan(seq,settings,db,book,idleOnly,residentOnly,verifiedDevices,false);
        }
        static NiPlan BuildPlan(SequenceData seq,SettingsData settings,Database db,SequenceBook book,bool idleOnly,bool residentOnly,string verifiedDevices,bool preflight){
            if(db==null||book.Station!=Stations.Active||book.Host!=OverridePlan.Address(db))
                throw new InvalidDataException("Confirm station and trigger mapping in ARTIQ Sequence.");
            // Native Cicero ignores disjoint loops, including gaps made of disabled steps.
            if(!idleOnly){
                foreach(var group in seq.TimeSteps.Where(t=>!t.LoopCopy&&t.StepEnabled&&SequenceBook.Id(t)!=""&&
                        SequenceBook.Id(t)!="@dwell").Select(t=>t.MyTimestepGroup).Where(g=>g!=null&&g.LoopTimestepGroup&&g.LoopCountInt>1).Distinct()){
                    if(!seq.TimestepGroupIsLoopable(group))
                        throw new InvalidDataException("NI loop '"+group+"' is not contiguous. Include every intervening column, even disabled ones, or use Timestep Group > Loop this timestep only...");
                }
            }
            var sourceSequence=seq;
            // RunForm already expanded loops. Preview, export and preload need an isolated expansion.
            if(!preflight&&!idleOnly&&!seq.TimeSteps.Any(t=>t.LoopCopy)&&seq.TimestepGroups.Any(g=>g.LoopTimestepGroup&&g.LoopCountInt>1&&seq.TimestepGroupIsLoopable(g))){
                var expanded=(SequenceData)Common.createDeepCopyBySerialization(seq);
                // Native loop copies lack the weakly associated ARTIQ libraries.
                // ResolveBindings reads these templates and edits only its own copies.
                var lookup=SequenceBook.For(expanded);
                lookup.WaveLibrary=book.WaveLibrary;
                lookup.Functions=book.Functions;
                lookup.PowerModes=book.PowerModes;
                for(int i=0;i<seq.TimeSteps.Count;i++)SequenceBook.Assign(expanded.TimeSteps[i],SequenceBook.Id(seq.TimeSteps[i]));
                expanded.createLoopCopies();
                seq=expanded;
            }
            var p=new NiPlan();
            var enabled=seq.TimeSteps.Where(t=>t.StepEnabled).ToList();
            if(!idleOnly && enabled.Any(t=>SequenceBook.Id(t)=="@dwell"&&t!=enabled.First()))throw new InvalidDataException("Dwell must be the first enabled NI step.");
            bool idle=idleOnly||enabled.Count>0&&SequenceBook.Id(enabled[0])=="@dwell";
            if(!idleOnly && enabled.Count>0 && SequenceBook.Id(enabled[0])!=""&&!idle)
                throw new InvalidDataException("First enabled NI step is Dwell. Move the triggered group to a later step.");
            var baseline=idle?book.Dwell:new List<IdleValue>();
            if(idle && baseline.Count==0)throw new InvalidDataException("Set initial outputs in ARTIQ > Sequence > Dwell first.");
            var clock=PythonExport.Tick(db);
            if(!idleOnly && enabled.Count>0 && SequenceBook.Id(enabled[0])=="" && book.Dwell.Count>0 && enabled.Any(t=>SequenceBook.Id(t)!=""))
                throw new InvalidDataException("Select Dwell in the first enabled NI step or clear the saved Dwell.");
            if(!idleOnly){
                if(!preflight)p.Output=(SequenceData)Common.createDeepCopyBySerialization(seq);
                bool triggered=enabled.Any(t=>SequenceBook.Id(t)!=""&&SequenceBook.Id(t)!="@dwell");
                if(!triggered&&seq.TimeSteps.Any(t=>SequenceBook.Id(t)!=""&&SequenceBook.Id(t)!="@dwell"))
                    throw new InvalidDataException("All linked ARTIQ trigger steps are disabled. Check the NI sequence before running.");
                if(triggered){
                    if(enabled[0].StepDuration.getBaseValue()<=0)throw new InvalidDataException("Leave a low interval before the first trigger.");
                    PythonExport.Require(db,book.Input,"TTLInOut");
                    LogicalChannel c;
                    if(!settings.logicalChannelManager.Digitals.TryGetValue(book.Output,out c)||!c.Enabled||c.overridden||c.TogglingChannel||
                       c.HardwareChannel.isUnAssigned||LineName(c)!=book.Line||book.WidthNs<1||book.WidthNs>1000000000)
                        throw new InvalidDataException("Check NI line mapping, override, pulse width and physical assignment.");
                    if(settings.logicalChannelManager.Digitals.Any(k=>k.Key!=book.Output&&k.Value.Enabled&&k.Value.HardwareChannel==c.HardwareChannel))
                        throw new InvalidDataException("Duplicate physical trigger mapping.");
                    // Bound variables have one value per shot. Share each immutable group across references.
                    var traces=new Dictionary<string,ShotPlan>();
                    long cursor=0;
                    for(int i=0;i<seq.TimeSteps.Count;i++){
                        var t=seq.TimeSteps[i];if(!t.StepEnabled)continue;
                        if(t.RetriggerOptions.WaitForRetrigger)throw new InvalidDataException("External waits change trigger spacing.");
                        long duration=checked((long)Math.Round(t.StepDuration.getBaseValue()*1e9));
                        if(duration<0)throw new InvalidDataException("Negative NI duration.");
                        DigitalDataPoint old;
                        if(t.DigitalData.TryGetValue(book.Output,out old)&&TriggerConflict(old))
                            throw new InvalidDataException("Reserve a low, unused NI line. Conflict at "+t.StepName);
                        var point=new DigitalDataPoint();
                        if(!preflight)p.Output.TimeSteps[i].DigitalData[book.Output]=point;
                        var id=SequenceBook.Id(t);
                        if(id!=""&&id!="@dwell"){
                            ShotPlan template;
                            if(!traces.TryGetValue(id,out template)){
                                var group=book.Groups.Single(g=>g.Id==id);
                                template=new ShotPlan{Analog=book.Analog,Dwell=baseline,Offset=group.OffsetNs,Name=group.Name,TraceIndex=traces.Count};
                                try{template.Length=group.Append(seq,db,template,0);}
                                catch(InvalidDataException ex){throw new InvalidDataException(t.StepName+" / "+group.Name+": "+ex.Message,ex);}
                                traces.Add(id,template);
                            }
                            var frame=template.At(cursor);
                            bool echo=frame.Rb!=null&&frame.Rb.IsEcho;
                            if(frame.Inline.Count>0||frame.Paired){
                                if(frame.Offset<100000)throw new InvalidDataException("DD playback requires at least 100 us trigger slack.");
                                if(book.Groups.Single(g=>g.Id==id).TriggerOnly){
                                    frame.ShortTrigger=true;echo=true;
                                }
                            }
                            if(echo){
                                var m=settings.logicalChannelManager;
                                if(seq.TimeSteps.Count!=2||enabled.Count!=2||i!=1||m.Digitals.Count!=1||
                                   m.Analogs.Count+m.GPIBs.Count+m.RS232s.Count!=0||frame.Offset<100000||duration>10000000||
                                   cursor>10000000||book.Output!=14||c.HardwareChannel.physicalChannelName()!="Dev3/port0/line6")
                                    throw new InvalidDataException("Trigger-only operation requires the isolated RB1_IO4.set with two short NI steps (<=10 ms each), offset >=100 us.");
                            }
                            if(frame.Length==0||(!echo&&frame.Length+frame.Offset>duration)||book.WidthNs>=duration)
                                throw new InvalidDataException(t.StepName+" / "+frame.Name+": NI step "+duration+" ns, group "+frame.Length+" ns + offset "+frame.Offset+" ns. Group must be nonempty and fit. Trigger width "+book.WidthNs+" ns must be shorter than the step.");
                            if(frame.Offset<5000)throw new InvalidDataException("Set the NI rising-edge delay to at least 5000 ns. Below 10000 ns is experimental.");
                            point.DigitalPulse=new Pulse{PulseName="ARTIQ rising",startCondition=Pulse.PulseTimingCondition.TimestepStart,endCondition=Pulse.PulseTimingCondition.Duration,
                                pulseDuration=new DimensionedParameter(Units.s,book.WidthNs*1e-9),PulseValue=true};
                            p.Frames.Add(frame);
                        }
                        cursor=checked(cursor+duration);
                    }
                }
            }
            if(p.Frames.Count==0&&!idle)return p;
            p.Devices=verifiedDevices??new OverridePlan(db,new Dictionary<string,Burst>(),1,true).DatabaseText;
            if(p.Frames.Count>0){
                if(!db.Devices.ContainsKey("core_dma")||db.Devices["core_dma"].Kind!="CoreDMA")throw new InvalidDataException("Missing core_dma.");
                long rtio=Database.Number(db.Devices[book.Input].Get("arguments").Get("channel").Text);
                if(rtio<0)throw new InvalidDataException("Bad input channel.");
                p.Devices+="\ndevice_db['core_dma'] = dict(type='local', module='artiq.coredevice.dma', **{'class':'CoreDMA'})\n"+
                   "device_db["+Value.Quote(book.Input)+"] = {'type':'local','module':'artiq.coredevice.ttl','class':'TTLInOut','arguments':{'channel':"+rtio+"}}\n";
            }
            if(!residentOnly||p.Frames.Count==0)p.Code=p.Render(db,book.Input,baseline,clock);
            if(p.Frames.Count>0||(!idleOnly&&idle&&residentOnly)){
                p.Spec=new ResidentSpec();
                p.Render(db,book.Input,baseline,clock,p.Spec);
            }
            if(!preflight&&(baseline.Count!=0||p.Frames.Any(x=>x.Dac.Count!=0))){
                p.Terminal=new EndState(sourceSequence,db,verifiedDevices==null?null:NiWorker.AuthorizedDb);
                foreach(var v in baseline.Where(x=>x.On||x.Kind=="Zotino"))p.Terminal.Levels[v.Key]=v.Burst();
                p.Terminal.Analog(p.Frames.SelectMany(x=>x.Dac));
            }
            if(idleOnly&&!preflight&&baseline.Any(v=>v.On||v.Kind=="Zotino"&&v.Volts!=0)){
                // Manual Dwell is a held Output Now. Save the original physical targets.
                p.Description="Manual Dwell / "+book.Host+" / "+String.Join(", ",baseline.Select(v=>v.Key));
                p.Holds=true;
                p.ClearStep=ClearOutputs(p,db,baseline.Where(v=>v.Kind!="Zotino").Select(v=>v.Device),
                    baseline.Where(v=>v.Kind=="Zotino").Select(v=>new DacSample{Device=v.Device,Port=db.Channels.Single(c=>c.Hardware==v.Key).Port}));
            }
            return p;
        }
        internal bool Immediate;
        internal string Description;
        internal NiPlan ClearStep;
        internal static NiPlan OutputNow(SequenceData seq,Database db,FastStep original){
            if(db==null||!original.Enabled)throw new InvalidDataException("Select an enabled step and a configured station.");
            var owner=SequenceBook.For(seq).Groups.FirstOrDefault(x=>x.Steps.Contains(original));
            var step=original.ResolveBindings(seq,db).WithPrevious(seq,db,owner==null?Enumerable.Empty<FastStep>():owner.Steps.TakeWhile(x=>x!=original)).Copy();
            step.Bindings.Clear();step.Repeat=1;
            var group=new FastGroup{OffsetNs=0};group.Steps.Add(step);
            var f=new ShotPlan{Name=step.Name,Offset=1000000};
            f.Length=group.Append(seq,db,f,0);
            if(f.Rb!=null&&f.Rb.IsEcho)f.Length=Math.Max(f.Length,f.Rb.Evolution+10000);
            if(!db.Devices.ContainsKey("core_dma")||db.Devices["core_dma"].Kind!="CoreDMA")throw new InvalidDataException("Missing core_dma.");
            var p=new NiPlan{Immediate=true,Devices=new OverridePlan(db,new Dictionary<string,Burst>(),1,true).DatabaseText+
                "\ndevice_db['core_dma'] = dict(type='local', module='artiq.coredevice.dma', **{'class':'CoreDMA'})\n"};
            p.Frames.Add(f);
            p.Code=p.Render(db,null,new List<IdleValue>(),PythonExport.Tick(db));
            var outputs=f.Group.Pulses.Select(b=>b.Device).Concat(f.Lows).Distinct().ToList();
            bool rf=f.Inline.Count!=0||f.Rb!=null;
            if(rf){outputs.Add("ttl4");outputs.Add(SingleQubitRb.Dds);}
            if(f.Ram!=null){outputs.Add(f.Ram.Aom);outputs.Add(f.Ram.Eom);}
            var held=f.Group.Pulses.Where(b=>b.End==f.Length&&!(rf&&b.Device=="ttl4")).ToList();
            p.Terminal=new EndState(seq,db);
            foreach(var b in held.Where(x=>x.Samples==null&&(!x.DDS||!db.Dds(x.Device).Tracking))){
                var channel=db.Channels.SingleOrDefault(c=>c.Device==b.Device);
                if(channel!=null)p.Terminal.Levels[channel.Hardware]=b.Copy();
            }
            p.Terminal.Analog(f.Dac);
            var levels=held.Select(b=>b.Device+(b.DDS?" ON "+F(b.MHz)+" MHz, RF Amplitude "+F(b.Amplitude)+", "+F(b.Degrees)+" deg":" HIGH")).ToList();
            if(f.Ram!=null){
                var profile=f.Ram.Build();
                if(profile.A.Count*profile.DtNs==f.Length)levels.Add(f.Ram.Aom+" + "+f.Ram.Eom+" RAM end (RF switches ON)");
            }
            foreach(var lane in f.Dac.GroupBy(x=>x.Key))levels.Add(lane.Key+" "+F(lane.Last().Value)+" V");
            var detail=f.Group.Pulses.Where(b=>b.DDS).GroupBy(b=>b.Device).Select(g=>g.Key+" "+String.Join("/",g.Select(x=>F(x.MHz)).Distinct())+" MHz "+(db.Dds(g.Key).Tracking?"Tracking":"Continuous")+(g.First().Samples==null?", RF Amplitude ":", RAM peak amplitude ")+F(g.Max(t=>t.Amplitude))+" at "+db.Dds(g.Key).AttText+" dB").ToList();
            if(f.Group.Pulses.Any(b=>b.Samples!=null))detail.Add("Shared board profile and IO_UPDATE will switch. Isolate other RF outputs before use.");
            if(rf)detail.Add("RF0 RAM / 80 MHz / peak amplitude "+F((f.Rb!=null?f.Rb.Words.AsEnumerable():f.Inline.SelectMany(pulse=>pulse.Data)).Max(word=>(word>>2)&16383)/16383.0)+" at "+db.Dds(SingleQubitRb.Dds).AttText+" dB");
            if(f.Ram!=null)detail.Add("Raman AOM peak amplitude "+F(f.Ram.Build().A.Max())+" at "+F(f.Ram.AttDb)+" dB, EOM RF Amplitude "+F(f.Ram.AmpE)+" at 3 dB");
            foreach(var lane in f.Dac.GroupBy(x=>x.Key))detail.Add(lane.Key+" "+F(lane.Min(v=>v.Value))+" to "+F(lane.Max(v=>v.Value))+" V");
            p.Description=step.Name+" / "+f.Length+" ns / one pass, ignoring Repeat\nOutputs: "+String.Join(", ",outputs.Concat(f.Dac.Select(x=>x.Key)).Distinct())+(detail.Count==0?"":"\n"+String.Join("\n",detail))+
                "\nHeld until released: "+(levels.Count==0?"none":String.Join("; ",levels))+"\nOther listed outputs end OFF.";
            p.ClearStep=ClearOutputs(p,db,outputs,f.Dac);
            p.Holds=levels.Count!=0;
            return p;
        }
        static NiPlan ClearOutputs(NiPlan p,Database db,IEnumerable<string> outputs,IEnumerable<DacSample> dac){
            var clear=new StringBuilder("from artiq.experiment import *\nclass CiceroShot(EnvExperiment):\n    def build(self):\n        self.setattr_device('core')\n");
            var cmds=new StringBuilder();
            int n=0;
            foreach(var device in outputs.Distinct()){
                var alias="self.g"+n++;
                var v=db.Devices[device];
                string gate=v.Kind=="AD9910"?v.Get("arguments").Get("sw_device").Text:device;
                clear.AppendLine("        "+alias+" = self.get_device("+Value.Quote(gate)+")");
                cmds.AppendLine("        "+alias+".off()\n        delay_mu(16)");
            }
            foreach(var board in dac.GroupBy(x=>x.Device)){
                var alias="self.z"+n++;
                clear.AppendLine("        "+alias+" = self.get_device("+Value.Quote(board.Key)+")");
                cmds.AppendLine("        self.core.break_realtime()\n        "+alias+".init()\n        delay(5*ms)");
                foreach(int port in board.Select(x=>x.Port).Distinct())cmds.AppendLine("        "+alias+".write_dac("+port+", 0.0)\n        delay(2*us)");
                cmds.AppendLine("        "+alias+".load()");
            }
            clear.AppendLine("    @kernel\n    def run(self):\n        self.core.reset()").Append(cmds)
                 .AppendLine("        self.core.wait_until_mu(now_mu())\n    def analyze(self):\n        print('CICERO_NI_DONE', flush=True)");
            return new NiPlan{Devices=p.Devices,Code=clear.ToString(),Description=p.Description};
        }
        internal bool Holds;
        static string F(double n){return n.ToString("R",CultureInfo.InvariantCulture);}
        string Render(Database db,string input,List<IdleValue> idle,decimal tick,ResidentSpec resident=null){
            Func<long,long> mu=n=>checked((long)(n/tick));
            var src=new StringBuilder("from artiq.experiment import *\nfrom artiq.coredevice.urukul import DEFAULT_PROFILE\nfrom numpy import int64\n\nclass CiceroShot(EnvExperiment):\n    def build(self):\n        self.setattr_device('core')\n");
            var traces=Frames.GroupBy(f=>f.TraceIndex).Select(g=>g.First()).ToList();
            var rb=traces.Select(x=>x.Rb).FirstOrDefault(x=>x!=null);
            if(rb!=null&&(Frames.Count!=1||idle.Count!=0||(!Immediate&&input!="ttl0")))throw new InvalidDataException("Use one dedicated RF0 test trigger on ttl0, with no Dwell.");
            var keys=traces.SelectMany(x=>x.Group.Pulses.Select(p=>p.Device).Concat(x.Lows)).Concat(idle.Select(v=>v.Device)).Distinct().ToList();
            var samples=traces.SelectMany(f=>f.Dac).ToList();
            foreach(var key in samples.Select(x=>x.Device).Distinct())if(!keys.Contains(key))keys.Add(key);
            if(resident!=null)keys.Sort(StringComparer.Ordinal);
            var pins=new Dictionary<string,string>();
            var boards=new HashSet<string>();
            var init=new StringBuilder();
            var restore=new StringBuilder();
            var ram=traces.Select(x=>x.Ram).FirstOrDefault(x=>x!=null);
            InlineBank bank=null;SparseRecords sparse=null;
            if(traces.Any(f=>f.Paired)){
                if(traces.Any(f=>f.Inline.Count>0)||rb!=null||ram!=null)throw new InvalidDataException("Do not mix split DD with legacy single-channel templates.");
                sparse=new SparseRecords();
            }
            if(traces.Any(f=>f.Inline.Count>0)){
                if(rb!=null||ram!=null||idle.Count!=0||(!Immediate&&input!="ttl0"))throw new InvalidDataException("Inline RF0 requires ttl0 and no Dwell, standalone RF test or Raman RAM.");
                if(traces.Any(f=>f.Inline.Count==0&&(f.Lows.Contains("ttl4")||f.Group.Pulses.Any(p=>p.Device=="ttl4"))))
                    throw new InvalidDataException("IO4 is reserved for RF0 markers throughout the shot.");
                if(!keys.Contains("ttl4"))keys.Add("ttl4");
                bank=new InlineBank();sparse=new SparseRecords();
                foreach(var frame in traces)foreach(var pulse in frame.Inline)bank.Slot(pulse);
                foreach(var frame in Frames)if(frame.Inline.Count>0)frame.InlineInfo=bank.Summary;
            }
            if(ram!=null&&traces.Any(f=>f.Ram!=null&&!Operation.SameProfile(ram,f.Ram)))throw new InvalidDataException("One Raman RAM profile per shot.");
            if(Frames.Count>0)src.AppendLine("        self.setattr_device('core_dma')"+(Immediate?"":"\n        self.trigger = self.get_device("+Value.Quote(input)+")"));
            Func<string,string> boardOf=k=>db.Devices[k].Get("arguments").Get("cpld_device").Text;
            var banks=new Dictionary<string,BoardBank>();
            var retune=new HashSet<string>();
            var liveTones=new HashSet<string>();
            foreach(var trace in traces)BoardBank.Reference(trace,db);
            foreach(var trace in traces)foreach(var byBoard in trace.Group.Pulses.Where(b=>b.Samples!=null).GroupBy(b=>boardOf(b.Device))){
                if(bank!=null||ram!=null||rb!=null)throw new InvalidDataException("Use DDS cells throughout the shot. Legacy RF0 and Raman use separate RAM loaders.");
                var cfg=db.Devices[byBoard.Key].Get("arguments");
                if(tick!=1||cfg.Get("proto_rev").Text!="8"||cfg.Get("clk_div").Text!="0"||!new[]{"125000000","125000000.0"}.Contains(cfg.Get("refclk").Text))
                    throw new InvalidDataException("DDS cells require ProtoRev 8, 125 MHz and 1 ns Core.");
                if(!banks.ContainsKey(byBoard.Key))banks.Add(byBoard.Key,new BoardBank());
                foreach(var cluster in byBoard.GroupBy(b=>b.StartNs)){
                    try{banks[byBoard.Key].Assign(cluster);}
                    catch(InvalidDataException ex){throw new InvalidDataException(trace.Name+" / "+byBoard.Key+": "+ex.Message,ex);}
                }
            }
            if(banks.Count>0)src.Insert(0,RbTrace.Header+"\n");
            var unique=new HashSet<string>();
            foreach(var v in idle){
                if(!unique.Add(v.Key)||!db.Channels.Any(b=>b.Hardware==v.Key&&b.Device==v.Device)||db.Devices[v.Device].Kind!=v.Kind)
                    throw new InvalidDataException("Check Dwell mapping: "+v.Key);
            }
            foreach(string key in keys){
                string kind=db.Devices[key].Kind;
                PythonExport.Require(db,key,kind);
                string alias="d"+keys.IndexOf(key),d="self."+alias;
                src.AppendLine("        "+d+" = self.get_device("+Value.Quote(key)+")");
                var v=idle.FirstOrDefault(x=>x.Device==key);
                if(kind=="Zotino"){
                    init.AppendLine("        self.core.break_realtime()\n        "+d+".init()\n        delay(5*ms)");
                    foreach(var port in samples.Where(x=>x.Device==key&&!idle.Any(a=>a.Key==x.Key)).Select(x=>x.Port).Distinct())
                        if(resident!=null)resident.Dac(d,port);
                    foreach(var dac in idle.Where(x=>x.Device==key)){
                        int port=db.Channels.Single(b=>b.Hardware==dac.Key).Port;
                        if(port<0||port>31||dac.Volts< -10||dac.Volts>9.9997m)throw new InvalidDataException("Check DAC value.");
                        if(resident!=null)resident.Dac(d,port);
                        init.AppendLine("        "+d+".write_dac("+port+", "+F((double)dac.Volts)+" * 1.0)\n        delay(2*us)");
                    }
                    if(idle.Any(a=>a.Device==key))init.AppendLine("        "+d+".load()");continue;
                }
                if(kind=="AD9910"){
                    string board=db.Devices[key].Get("arguments").Get("cpld_device").Text;
                    if(bank!=null&&board=="urukul1_cpld")throw new InvalidDataException("Reserve Urukul 1 for inline RF0.");
                    if(ram!=null && board==db.Devices[ram.Aom].Get("arguments").Get("cpld_device").Text)
                        throw new InvalidDataException("Reserve Raman board for RAM only.");
                    var tones=traces.SelectMany(f=>f.Group.Pulses).Where(b=>b.Device==key).ToList();
                    if(v!=null&&v.On)tones.Add(v.Burst());
                    var limits=db.Dds(key);
                    foreach(var tone in tones)limits.CheckBurst(tone);
                    BoardBank shared;
                    bool common=banks.TryGetValue(board,out shared);
                    if(tones.Any(t=>t.Samples!=null)){
                        if(tones.Any(t=>t.Samples==null)||db.Devices[key].Get("arguments").Get("pll_en").Text!="1")
                            throw new InvalidDataException(key+": use RAM only on this channel, with PLL enabled.");
                        if(tones.Any(t=>t.MHz!=tones[0].MHz))retune.Add(key);
                        if(shared.Card==null)shared.Card=d+".cpld";
                        init.AppendLine("        self.core.break_realtime()\n        "+d+".sw.off()\n        delay_mu(16)");
                        if(boards.Add(board))init.AppendLine("        "+d+".cpld.init()");
                        init.AppendLine("        "+d+".init()\n        "+d+".cfg_sw(False)\n        "+d+".set_att("+limits.AttText+"*dB)\n        "+d+".cpld.set_profile(0, DEFAULT_PROFILE)");
                        var words=new List<int>();
                        var loader=shared.Load(d,key,resident==null?F(tones[0].MHz):resident.Carrier(tones[0].MHz),words,limits.Tracking);
                        if(resident!=null)resident.CellRam(loader,words,tones[0].MHz);
                        else{
                            src.AppendLine("        self.words"+keys.IndexOf(key)+" = ["+String.Join(",",words)+"]");
                            init.AppendLine("        rb_words = self.words"+keys.IndexOf(key)).AppendLine(loader);
                        }
                    }else{
                    bool dynamicTone=tones.Count>0&&(limits.Tracking||tones.Any(t=>!t.SameTone(tones[0])));
                    if(dynamicTone){
                        if(v!=null&&v.On)throw new InvalidDataException(key+": release active DDS Dwell before retuning or tracking.");
                        if(common||ram!=null||rb!=null||bank!=null)throw new InvalidDataException(key+": use RAM waveforms for a retuned or tracked tone on a RAM board.");
                        var cfg=db.Devices[board].Get("arguments");
                        if(tick!=1||cfg.Get("proto_rev").Text!="8"||cfg.Get("clk_div").Text!="0"||
                           !new[]{"125000000","125000000.0"}.Contains(cfg.Get("refclk").Text)||db.Devices[key].Get("arguments").Get("pll_en").Text!="1")
                            throw new InvalidDataException("Tone updates require ProtoRev 8, 125 MHz, DDS PLL and 1 ns Core.");
                        liveTones.Add(key);
                    }
                    init.AppendLine("        self.core.break_realtime()\n        "+d+".sw.off()");
                    if(boards.Add(board))init.AppendLine("        "+d+".cpld.init()");
                    init.AppendLine("        "+d+".init()\n        "+d+".cfg_sw(False)\n        "+d+".set_att("+limits.AttText+"*dB)");
                    if(tones.Count>0){
                        var t=tones[0];t.Validate();if(t.MHz>=500)throw new InvalidDataException("DDS frequency must be below 500 MHz.");
                        if(dynamicTone){
                            init.AppendLine("        "+d+".cpld.set_profile(0, DEFAULT_PROFILE)");
                            init.AppendLine("        "+d+".set_cfr1(phase_autoclear="+(limits.Tracking?1:0)+")");
                            init.AppendLine("        "+d+".cpld.io_update.pulse_mu(8)");
                        }else if(common){
                            if(v!=null&&v.On)throw new InvalidDataException("Remove active DDS Dwell on "+board+".");
                            init.AppendLine("        for pr in range(8):\n            "+d+".set("+F(t.MHz)+"*MHz, amplitude="+F(t.Amplitude)+"*1.0, phase="+F((t.Degrees+360)%360/360)+"*1.0, profile=pr)");
                        }else if(resident!=null)resident.Tone(d,t);
                        else init.AppendLine("        "+d+".set("+F(t.MHz)+"*MHz, amplitude="+F(t.Amplitude)+"*1.0, phase="+F((t.Degrees+360)%360/360)+"*1.0)");
                    }
                    }
                    d+=".sw";
                }else if(kind!="TTLOut"||db.UsedBy(key)!="")throw new InvalidDataException("Not an output: "+key);
                pins[key]=d;
                if(resident!=null)resident.Gate(d);
                restore.AppendLine("        "+d+(v!=null&&v.On?".on()":".off()")+"\n        delay_mu(16)");
            }
            if(rb!=null){
                src.Insert(0,RbTrace.Header+"\n");
                src.AppendLine(RbTrace.Devices);
                init.AppendLine("        self.core.break_realtime()\n        self.d0.off()\n        delay_mu(16)").AppendLine(RbTrace.SetupFor(db));
                if(resident==null){
                    src.AppendLine("        self.rb_words = "+rb.Data);
                    if(rb.ProfileMode)src.AppendLine("        self.packed = "+rb.Packed).AppendLine(rb.PlaybackCode);
                    init.AppendLine("        rb_words = self.rb_words").AppendLine(rb.LoadProgram);
                }
            }
            if(bank!=null){
                src.Insert(0,"from numpy import int32\n"+RbTrace.Header+"\n");src.AppendLine(RbTrace.Devices);
                init.AppendLine("        self.core.break_realtime()\n        "+pins["ttl4"]+".off()\n        delay_mu(16)").AppendLine(RbTrace.SetupFor(db));
                if(resident==null){
                    src.AppendLine("        self.rb_words = "+bank.Data);
                    init.AppendLine("        rb_words = self.rb_words").AppendLine(bank.Load);
                }
            }
            var header=src;
            if(resident!=null)src=new StringBuilder();
            else{
                if(ram!=null)PythonExport.RamanSetup(src,db,ram);
                else src.AppendLine("    @kernel\n    def run(self):\n        self.core.reset()");
                src.Append(init).AppendLine("        self.core.break_realtime()").Append(restore);
            }
            Action<int,SortedDictionary<long,List<string>>,long> record=(idx,events,length)=>{
                if(resident!=null){resident.Frame(idx,events,length,mu);return;}
                src.AppendLine("        with self.core_dma.record('cicero_"+idx+"'):");
                foreach(var pair in events){
                    src.AppendLine("            at_mu(int64("+mu(pair.Key)+"))");
                    foreach(string cmd in pair.Value.OrderBy(x=>x.Contains("write_dac")?3:x.Contains(".load(")?2:x.Contains("pulse_mu")?1:0)){
                        if(banks.Count>0)src.AppendLine("            at_mu(int64("+mu(pair.Key)+"))");
                        src.AppendLine("            "+cmd);
                    }
                }
                src.AppendLine("            at_mu(int64("+mu(length)+"))");
            };
            for(int i=0;i<traces.Count;i++){
                var f=traces[i];
                var ev=new SortedDictionary<long,List<string>>();
                Action<long,string> add=(n,cmd)=>{
                    if(n%tick!=0)throw new InvalidDataException("RAM off clock grid.");
                    if(!ev.ContainsKey(n))ev[n]=new List<string>();
                    ev[n].Add(cmd);
                };
                // DD records only a short marker reset. The kernel schedules the sparse train separately.
                if(f.Rb!=null&&f.Rb.IsEcho)add(0,"self.d0.off()");
                else foreach(var key in pins.Keys){
                    var list=f.Group.Pulses.Where(p=>p.Device==key).OrderBy(p=>p.StartNs).ToArray();
                    bool resting=idle.Any(v=>v.Device==key&&v.On);
                    if(list.Length==0&&!f.Lows.Contains(key))continue;
                    if(list.Length==0 && !resting){add(0,pins[key]+".off()");continue;}
                    bool high=resting;
                    long last=0;
                    foreach(var b in list){
                        if(high&&last<b.StartNs){add(last,pins[key]+".off()");high=false;}
                        if(!high)add(b.StartNs,pins[key]+".on()");
                        high=true;last=b.End;
                    }
                    if(high&&(!resting||last<f.Length)&&!(Immediate&&last==f.Length&&!(key=="ttl4"&&(f.Rb!=null||f.Inline.Count!=0)))){add(last,pins[key]+".off()");high=false;}
                    if(resting&&!high)add(f.Length,pins[key]+".on()");
                }
                Func<Burst,string> dds=b=>"self.d"+keys.IndexOf(b.Device);
                // Single-tone profile 7 is double buffered. Stage writes while the old tone plays.
                foreach(var card in f.Group.Pulses.Where(b=>liveTones.Contains(b.Device)).GroupBy(b=>boardOf(b.Device))){
                    long free=long.MinValue;
                    var active=new Dictionary<string,long>();
                    foreach(var cluster in card.GroupBy(b=>b.StartNs).OrderBy(c=>c.Key)){
                        long at=cluster.Key;
                        if((at+f.Offset)%4!=0)throw new InvalidDataException(card.Key+": align DDS updates to 4 ns.");
                        if(active.Any(p=>p.Value>at&&db.Dds(p.Key).Tracking))
                            throw new InvalidDataException(card.Key+": IO_UPDATE would reset a playing Tracking tone. Align tone boundaries.");
                        long start=at-1408L*cluster.Count();
                        if(start<free)throw new InvalidDataException(card.Key+": insufficient time for tone SPI writes (1408 ns per channel plus 8 ns).");
                        foreach(var b in cluster.OrderBy(p=>p.Device,StringComparer.Ordinal)){
                            int pow=(int)Math.Round(b.Degrees*65536/360);
                            if(db.Dds(b.Device).Tracking)pow+=BoardBank.Phase(b.MHz,at+f.Offset);
                            int hi=((int)Math.Round(b.Amplitude*16383)<<16)|(pow&65535);
                            string format=dds(b)+".write64(21, {0}, {1})";
                            int ftw=BoardBank.Ftw(b.MHz);
                            add(start,resident==null?String.Format(CultureInfo.InvariantCulture,format,hi,ftw):resident.DmaCommand(format,hi,ftw));
                            start+=1408;active[b.Device]=b.End;
                        }
                        add(at,dds(cluster.First())+".cpld.io_update.pulse_mu(8)");
                        free=at+8;
                    }
                }
                foreach(var card in f.Group.Pulses.Where(b=>b.Samples!=null).GroupBy(b=>boardOf(b.Device))){
                    string handle=banks[card.Key].Card;
                    long free=long.MinValue;
                    foreach(var cluster in card.GroupBy(b=>b.StartNs).OrderBy(c=>c.Key)){
                        var writes=cluster.Where(b=>retune.Contains(b.Device)).OrderBy(b=>b.Device,StringComparer.Ordinal).ToArray();
                        long start=cluster.Key-768L*writes.Length;
                        if(start<free)throw new InvalidDataException(card.Key+": leave "+(free-start)+" ns more before this waveform for profile and FTW writes.");
                        foreach(var b in writes){
                            string format=dds(b)+".set_ftw({0})";
                            int ftw=BoardBank.Ftw(b.MHz);
                            add(start,resident==null?String.Format(CultureInfo.InvariantCulture,format,ftw):resident.DmaCommand(format,ftw));
                            start+=768;
                        }
                        free=cluster.Max(b=>b.End)+SingleQubitRb.IdleDelay+SingleQubitRb.ProfileWrite;
                        add(cluster.Key,handle+".set_profile(0, "+cluster.First().Slot+")");
                        add(cluster.Key+448,handle+".io_update.pulse_mu(8)");
                        add(cluster.Max(b=>b.End)+SingleQubitRb.IdleDelay,handle+".set_profile(0, 7)");
                    }
                }
                if(f.Rb!=null&&!f.Rb.IsEcho){
                    add(0,"self.rb.sw.on()");
                    if(f.Rb.ProfileMode){
                        add(SingleQubitRb.Lead,resident!=null?"self.play_profiles(ew)":"self.play_profiles(self.packed)");
                        add(SingleQubitRb.Lead+f.Rb.Width+1104,"self.card.set_profile(0, 7)");
                    }else add(SingleQubitRb.Lead,"self.card.io_update.pulse_mu(8)");
                    add(SingleQubitRb.Lead+f.Rb.Width+1000,"self.rb.sw.off()");
                }
                if(f.Ram!=null){
                    var profile=f.Ram.Build();
                    foreach(long n in f.Starts){
                        foreach(string pin in new[]{"self.ao.sw","self.eo.sw"}){
                            add(n,pin+".on()");if(!Immediate||n+profile.DtNs*profile.A.Count<f.Length)add(n+profile.DtNs*profile.A.Count,pin+".off()");
                        }
                        add(n,"self.board.io_update.pulse_mu(8)");
                    }
                }
                foreach(var pulse in f.Inline){
                    long t=pulse.Time;
                    add(t,pins["ttl4"]+".on()");add(t,"self.rb.sw.on()");
                    add(t,"self.card.set_profile(0, "+bank.Slot(pulse)+")");
                    add(t+448,"self.card.io_update.pulse_mu(8)");
                    add(t+pulse.Window,"self.rb.sw.off()");add(t+pulse.Window,pins["ttl4"]+".off()");
                    add(t+pulse.Window+SingleQubitRb.IdleDelay,"self.card.set_profile(0, 7)");
                }
                if(f.ShortTrigger&&!f.Paired)add(f.Length,"self.rb.sw.off()");
                foreach(var sample in f.Dac)
                    add(sample.Start,"self.d"+keys.IndexOf(sample.Device)+".write_dac("+sample.Port+", "+F(sample.Value)+"*1.0)");
                foreach(var latch in f.Dac.GroupBy(x=>new{x.Device,x.Load}))
                    add(latch.Key.Load,"self.d"+keys.IndexOf(latch.Key.Device)+".load()");
                if(ev.Count==0)throw new InvalidDataException(f.Name+" has no output transitions.");
                if(ev.Any(x=>x.Value.Count>8))throw new InvalidDataException("Too many simultaneous RTIO events.");
                long dmaLength=f.Rb!=null&&f.Rb.IsEcho?16:f.Length;
                if(sparse!=null){
                    if(ev.First().Key<0)throw new InvalidDataException("Allow a setup step before a DDS frequency change in a DD sequence.");
                    sparse.Add(ev);continue;
                }
                // Shift only the DMA origin, keeping every logical timestamp fixed.
                long lead=Math.Max(0,-ev.First().Key);
                if(lead>0){
                    if(f.Offset-lead<5000)throw new InvalidDataException("Increase trigger offset to at least "+(lead+5000)+" ns for DDS staging.");
                    ev=new SortedDictionary<long,List<string>>(ev.ToDictionary(x=>x.Key+lead,x=>x.Value));
                }
                foreach(var same in Frames.Where(x=>x.TraceIndex==f.TraceIndex))same.PreRoll=lead;
                record(i,ev,dmaLength+lead);
            }
            if(sparse!=null){
                for(int i=0;i<sparse.Records.Count;i++)record(i,sparse.Records[i],sparse.Lengths[i]);
                if(resident!=null){if(bank==null)resident.PairSchedule(sparse);else resident.AddInline(bank,sparse);}
            }
            if(resident!=null){
                if(rb!=null)resident.AddRb(rb);
                resident.Build(header,init,restore,Frames,mu,db,ram);
                return resident.Source;
            }
            Func<long,string> window=n=>"int64("+mu(n)+")";
            int records=sparse==null?traces.Count:sparse.Records.Count;
            for(int i=0;i<records;i++)src.AppendLine("        h"+i+" = self.core_dma.get_handle('cicero_"+i+"')");
            if(sparse!=null){
                src.AppendLine("        handles = ["+String.Join(",",Enumerable.Range(0,records).Select(j=>"h"+j))+"]");
                for(int k=0;k<sparse.Schedule.Count;k++)
                    if(bank==null)src.AppendLine("        parts"+k+" = ["+String.Join(",",sparse.Schedule[k].Select(window))+"]");
                    else header.Replace("        self.rb_words =", "        self.parts"+k+" = ["+String.Join(",",sparse.Schedule[k].Select(window))+"]\n        self.rb_words =");
            }
            if(Frames.Count>0){
                if(Immediate)src.AppendLine("        self.core.break_realtime()\n        edge = now_mu()");
                else src.AppendLine(@"        self.core.break_realtime()
        self.trigger.input()
        delay(10*us)
        self.trigger._set_sensitivity(1)
        self.core.wait_until_mu(now_mu())
        self.ready()
        previous = self.core.get_rtio_counter_mu()");
                for(int i=0;i<Frames.Count;i++){
                    var f=Frames[i];
                    long delta=i==0?f.NiStart:f.NiStart-Frames[i-1].NiStart;
                    long tolerance=i==0?10000000000L:Math.Max(5000L,delta/10000);
                    if(!Immediate){
                    src.AppendLine("        deadline = previous + "+window(delta+tolerance));
                    src.AppendLine(@"        edge = int64(-1)
        while edge < 0:
            until = self.core.get_rtio_counter_mu() + self.core.seconds_to_mu(0.1)
            if until > deadline:
                until = deadline
            edge = self.trigger.timestamp_mu(until)
            if edge < 0 and (until == deadline or self.cancelled()):
                break
        if edge < 0 or edge > deadline:
            self.core.break_realtime()
            self.trigger._set_sensitivity(0)
            raise ValueError('Missing NI trigger')");
                    if(i>0)src.AppendLine("        if edge < previous + "+window(delta-tolerance)+" or edge > deadline:\n            self.core.break_realtime()\n            self.trigger._set_sensitivity(0)\n            raise ValueError('Unexpected NI trigger spacing')");
                    }
                    if(sparse!=null){
                        src.AppendLine("        previous = edge\n        offset = "+window(f.Offset)+"\n        parts = "+(bank==null?"parts":"self.parts")+f.TraceIndex);
                        src.AppendLine("        for part in range(len(parts)//2):");
                        foreach(string line in SparseRecords.Dispatch.Split('\n').SkipWhile(x=>!x.Contains("target = edge")))
                            src.AppendLine(line.Substring(8).Replace("self.windows[pos+1+2*part]","parts[2*part]").Replace("self.windows[pos+2+2*part]","parts[1+2*part]"));
                    }else src.AppendLine("        previous = edge\n        at_mu(edge + "+window(f.Offset-f.PreRoll)+")\n        self.core_dma.playback_handle(h"+f.TraceIndex+")");
                    if(f.Rb!=null&&f.Rb.IsEcho)src.AppendLine("        at_mu(edge + "+window(f.Offset+SingleQubitRb.Lead)+")\n        self.play_profiles(self.packed)");
                }
                if(Immediate)src.AppendLine("        self.core.wait_until_mu(edge + "+window(Frames[0].Offset+Frames[0].Length)+")\n        self.core.break_realtime()");
                else src.AppendLine("        self.core.break_realtime()\n        self.trigger._set_sensitivity(0)");
            }
            if(rb!=null||bank!=null)src.AppendLine(RbTrace.Shutdown);
            src.AppendLine(@"        self.core.wait_until_mu(now_mu())

    @rpc
    def cancelled(self) -> TBool:
        import os
        return os.path.exists('cancel')

    @rpc
    def ready(self):
        print('CICERO_NI_READY', flush=True)

    def analyze(self):
        print('CICERO_NI_DONE', flush=True)");
            return src.ToString();
        }
    }
    internal sealed class NiWorker:IDisposable {
        internal static NiPlan PendingStep;
        static volatile NiPlan.EndState confirmed;
        internal static NiPlan.EndState LastOutput(SequenceData seq,Database db){
            var end=confirmed;
            if(Active||end==null||!end.Matches(seq,db)||cached!=null&&!cached.Alive)return null;
            return end;
        }
        internal static void TakeOver(NiPlan.EndState expected,SequenceData seq,Database db){
            if(System.Threading.Interlocked.CompareExchange(ref occupied,1,0)!=0)throw new InvalidOperationException("ARTIQ occupied.");
            try{
                if(expected!=null&&(confirmed!=expected||!expected.Matches(seq,db)||cached!=null&&!cached.Alive))
                    throw new InvalidOperationException("Output state changed. Retry Override.");
                if(PendingStep!=null&&(PendingStep.Terminal==null||!PendingStep.Terminal.SameStation(db)))
                    throw new InvalidOperationException("Unverified Output Now. Use All Off before switching devices.");
                Allowed=null;Drop(true);
            }finally{System.Threading.Interlocked.Exchange(ref occupied,0);}
        }
        internal static SequenceData Allowed;
        internal static string AuthorizedDb;
        internal static Func<bool> Overrides=()=>false;
        static int occupied;
        // This private database never escapes the planner. Re-read and compare full text on every shot.
        static readonly object planGate=new object(), preloadGate=new object();
        static Database parsed;
        static string exactText,canonical,filtered;
        static Task<string> preload;
        internal static int EditVersion;
        internal static Task<string> PreloadEdited(SequenceData seq){
            if(seq==null||Allowed!=seq||owner!=seq||Active||cached==null||!cached.Alive||Overrides())
                throw new InvalidOperationException("Prepare the current sequence first.");
            if(SequenceBook.For(seq).Dwell.Count!=0)throw new InvalidOperationException("Preload edits requires a sequence without Dwell.");
            // Resolve the plan on the UI thread. Never let a background upload read live controls.
            var w=Prepare(seq);
            lock(preloadGate){
                if(w==null||w.plan.Spec==null||owner!=seq||Allowed!=seq||cached==null||!cached.Matches(w.plan)
                    ||Overrides()||System.Threading.Interlocked.CompareExchange(ref occupied,1,0)!=0)
                    throw new InvalidOperationException("Kernel or mapping changed. Prepare again.");
                w.owns=true;
                try{
                    return preload=Task.Run(()=>{
                        using(w){
                            if(Allowed!=seq)throw new InvalidOperationException("Authorization changed.");
                            var watch=Stopwatch.StartNew();
                            string result=cached.Load(w.plan.Spec);
                            w.completed=true;
                            return result+" / "+watch.ElapsedMilliseconds+" ms";
                        }
                    });
                }catch{w.Dispose();throw;}
            }
        }
        static ResidentSession cached;
        static SequenceData owner;
        internal static bool HasSession {get{return cached!=null;}}
        internal static string State {
            get {
                if(Active)return "Busy";
                var session=cached;
                return session==null?"Not loaded":session.Alive?"Resident / disarmed":"Connection lost";
            }
        }
        static void Drop(bool graceful){
            confirmed=null;
            var session=cached;cached=null;owner=null;
            if(session==null)return;
            if(graceful)session.Release();else session.Dispose();
        }
        internal static void Release(){
            if(System.Threading.Interlocked.CompareExchange(ref occupied,1,0)!=0)
                throw new InvalidOperationException("Finish the ARTIQ shot first.");
            try{Drop(true);}
            finally{System.Threading.Interlocked.Exchange(ref occupied,0);}
        }
        internal static void PrepareOnly(SequenceData seq,Action<string> report,System.Threading.CancellationToken cancel=default(System.Threading.CancellationToken)){
            using(var w=Prepare(seq)){
                if(w==null)throw new InvalidOperationException("Assign Dwell or a triggered group first.");
                w.LoadBeforeAtticus(cancel);
                cancel.ThrowIfCancellationRequested();
                w.completed=true;
                report(w.LoadInfo);
            }
        }
        SequenceData sequence;
        internal string LoadInfo;
        bool staged;
        internal void LoadBeforeAtticus(System.Threading.CancellationToken cancel=default(System.Threading.CancellationToken)){
            Task<string> prior;
            lock(preloadGate){prior=preload;}
            if(prior!=null && !prior.IsCompleted)prior.Wait(cancel);
            if(owns||Overrides()||System.Threading.Interlocked.CompareExchange(ref occupied,1,0)!=0)
                throw new InvalidOperationException("ARTIQ occupied.");
            owns=true;
            confirmed=null;
            if(sequence==null||sequence!=Allowed)throw new InvalidOperationException("NI Run authorization changed.");
            cancel.ThrowIfCancellationRequested();
            var clock=Stopwatch.StartNew();
            if(plan.Spec==null){
                Drop(true);
                StartOnce();
                LoadInfo="Dwell applied without NI trigger. Outputs may persist. Use All Off to clear.";
                return;
            }
            if(cached!=null&&(owner!=sequence||!cached.Matches(plan)))Drop(true);
            if(cached==null){cached=new ResidentSession(plan);owner=sequence;}
            if(plan.Spec.DwellOnly){
                LoadInfo=cached.Load(plan.Spec,cancel)+" / "+clock.ElapsedMilliseconds+" ms before Atticus / resident Dwell, no trigger. Release turns off outputs.";
                staged=true;
                return;
            }
            var first=plan.Frames[0];
            LoadInfo=cached.Load(plan.Spec,cancel)+" / "+clock.ElapsedMilliseconds+" ms before Atticus"+
                " / first trigger "+first.NiStart+" ns, offset "+first.Offset+" ns, pre-roll "+first.PreRoll+
                " ns, Dwell channels "+first.Dwell.Count;
            cancel.ThrowIfCancellationRequested();
            staged=true;
        }
        internal static bool Active {get{return occupied!=0;}}
        readonly NiPlan plan;
        Process worker;
        string dir;
        Task<string> errors;
        bool owns,completed;
        internal NiWorker(NiPlan p){plan=p;}
        internal static NiWorker Prepare(SequenceData seq){
            if(PendingStep!=null)throw new InvalidOperationException("Release Output Now first.");
            if(!NiPlan.Required(seq)){
                if(cached!=null)throw new InvalidOperationException("Release the resident ARTIQ kernel before running an unlinked sequence.");
                return null;
            }
            NiPlan p;
            lock(planGate){
                string file=HardwareManager.Profile;
                if(new FileInfo(file).Length>4194304)throw new InvalidDataException("Device file exceeds 4 MB.");
                string text=File.ReadAllText(file,new UTF8Encoding(false,true));
                if(parsed==null||text!=exactText){
                    var input=new StaticReader(text).Parse();
                    var normalized=input.Render();
                    var safe=new OverridePlan(input,new Dictionary<string,Burst>(),1,true);
                    parsed=input;canonical=normalized;filtered=safe.DatabaseText;exactText=text;
                }
                if(Allowed!=seq||AuthorizedDb!=canonical||Overrides())throw new InvalidOperationException("Release Override and enable NI Run in ARTIQ Sequence for this station.");
                p=NiPlan.Create(seq,Storage.settingsData,parsed,SequenceBook.For(seq),residentOnly:true,verifiedDevices:filtered);
            }
            if(p.Spec==null&&p.Code==null)throw new InvalidOperationException("No enabled ARTIQ group. Review disabled steps or remove their links.");
            return new NiWorker(p){sequence=seq};
        }
        internal int EchoTimeout {
            get{
                var f=plan.Frames.FirstOrDefault();
                if(f!=null&&f.ShortTrigger)return checked((int)((f.Length+f.Offset+999999)/1000000)+15000);
                return f==null||f.Rb==null||!f.Rb.IsEcho?0:checked((int)((f.Rb.Evolution+f.Offset+999999)/1000000)+15000);
            }
        }
        internal SequenceData Snapshot {get{return plan.Output;}}
        internal void Start(System.Threading.CancellationToken cancel=default(System.Threading.CancellationToken)){
            cancel.ThrowIfCancellationRequested();
            if(staged){
                if(sequence!=Allowed||Overrides())throw new InvalidOperationException("ARTIQ permission changed.");
                if(!plan.Spec.DwellOnly)cached.Arm(cancel);
                return;
            }
            if(completed||plan.Code==null)return;
            if(sequence!=null)throw new InvalidOperationException("Run requires preloading before Atticus.");
            if((plan!=PendingStep&&(PendingStep!=null||Overrides()))||System.Threading.Interlocked.CompareExchange(ref occupied,1,0)!=0)throw new InvalidOperationException("ARTIQ occupied.");
            owns=true;
            if(plan.Immediate&&HasSession)throw new InvalidOperationException("Release kernel first.");
            Drop(true);
            if(plan.ClearStep!=null){PendingStep=plan.ClearStep;PendingStep.Terminal=plan.Terminal;}
            StartOnce();
            if(plan==PendingStep||plan.Immediate&&!plan.Holds)PendingStep=null;
        }
        void StartOnce(){
            string bin=ArtiqRunner.bin;
            dir=Path.Combine(Path.GetTempPath(),"CiceroShot-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir,"device_db.py"),plan.Devices,new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir,"shot.py"),plan.Code,new UTF8Encoding(false));
            var start=new ProcessStartInfo(Path.Combine(bin,"artiq_run.exe"),"shot.py"){WorkingDirectory=dir,
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.EnvironmentVariables["PATH"]=bin+";"+Environment.GetEnvironmentVariable("PATH");
            start.EnvironmentVariables["PYTHONUTF8"]="1";
            worker=Process.Start(start);errors=worker.StandardError.ReadToEndAsync();
            if(plan.Frames.Count>0&&!plan.Immediate)Wait("CICERO_NI_READY",60000);else Finish();
        }
        void Wait(string marker,int ms){
            var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<ms){
                var line=worker.StandardOutput.ReadLineAsync();
                if(!line.Wait(Math.Max(1,ms-(int)watch.ElapsedMilliseconds)))break;
                if(line.Result==marker)return;
                if(line.Result==null){
                    var e=errors.Wait(1000)?errors.Result:"";
                    throw new IOException("Missing "+marker+". "+e.Substring(Math.Max(0,e.Length-700)));
                }
            }
            throw new TimeoutException("Timeout waiting for "+marker+". Verify physical output state.");
        }
        internal bool Ready {get{return staged?cached!=null&&(plan.Spec.DwellOnly?cached.Alive:cached.AwaitingTrigger):completed||worker==null||!worker.HasExited;}}
        internal void Finish(System.Threading.CancellationToken cancel=default(System.Threading.CancellationToken)){
            if(staged&&!completed){
                if(plan.Spec.DwellOnly){
                    if(cached==null||!cached.Alive)throw new IOException("Dwell kernel disconnected. Check outputs.");
                }else cached.Finish(cancel,Math.Max(15000,EchoTimeout));
                confirmed=plan.Terminal;completed=true;return;
            }
            if(worker==null||completed)return;
            Wait("CICERO_NI_DONE",plan.Immediate?checked(60000+(int)(plan.Frames[0].Length/1000000)):plan==PendingStep?60000:15000);
            if(!worker.WaitForExit(3000)||worker.ExitCode!=0)throw new IOException("ARTIQ execution failed.");
            confirmed=plan==PendingStep?null:plan.Terminal;
            completed=true;
        }
        public void Dispose(){
            try{
                if(owns&&!completed)Drop(false);
                if(worker!=null){
                    try{if(!worker.HasExited){
                        File.WriteAllText(Path.Combine(dir,"cancel"),"");
                        if(!worker.WaitForExit(1500))worker.Kill();
                    }}finally{worker.Dispose();}
                }
                if(dir!=null&&Directory.Exists(dir))Directory.Delete(dir,true);
            }catch(Exception e){Trace.WriteLine(e);}
            finally{if(owns){owns=false;System.Threading.Interlocked.Exchange(ref occupied,0);}}
        }
    }
}

