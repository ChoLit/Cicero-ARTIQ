using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using System.IO;
using InvalidDataException=System.IO.InvalidDataException;
using System.Runtime.CompilerServices;
using DataStructures;

namespace WordGenerator.Artiq {
    public sealed class StepVariable {
        public string Target,Variable;
    }
    public sealed class DdsCell {
        public string Device,Mode="Off",Name="";
        public double MHz=80,Amplitude=.1,Degrees;
        public SingleQubitRb Wave;
        // XML keeps the link. Portable Python exports use the materialized snapshot.
        public string LibraryName {get;set;}
        internal bool FromLibrary {get{return !String.IsNullOrEmpty(LibraryName);}}
        internal void Follow(DdsCell source){
            if(source==null||source.Mode!="RAM"||source.FromLibrary||source.Wave==null||Mode!="RAM"||Wave==null)
                throw new InvalidDataException(Device+": missing waveform "+LibraryName);
            var curve=Wave.OpticalCurve;
            Name=LibraryName=source.Name;MHz=source.MHz;Wave=source.Wave.Copy();Wave.OpticalCurve=curve;
        }
        internal string Prefix {get{return Device+" / DDS / ";}}
        internal IEnumerable<KeyValuePair<string,Action<double>>> Parameters(){
            if(Mode!="Constant"&&Mode!="RAM")yield break;
            if(Mode=="Constant"||Wave.OpticalCurve==null)
                yield return new KeyValuePair<string,Action<double>>(Prefix+"MHz",v=>MHz=v);
            if(Mode=="Constant"){
                yield return new KeyValuePair<string,Action<double>>(Prefix+"ASF",v=>Amplitude=v);
                yield return new KeyValuePair<string,Action<double>>(Prefix+"deg",v=>Degrees=v);
                yield break;
            }
            for(int i=0;i<Wave.Segments.Length;i++){
                var part=Wave.Segments[i];var path=Prefix+"Segment "+(i+1)+" / ";
                yield return new KeyValuePair<string,Action<double>>(path+(Wave.OpticalCurve==null?"Peak ASF":"Peak power"),v=>part.Peak=v);
                yield return new KeyValuePair<string,Action<double>>(path+"Scale (deg)",v=>part.Phase=v);
                yield return new KeyValuePair<string,Action<double>>(path+"Offset (deg)",v=>part.Offset=v);
                yield return new KeyValuePair<string,Action<double>>(path+"Samples",v=>part.Samples=Count(v,2));
                yield return new KeyValuePair<string,Action<double>>(path+"Gap",v=>part.Gap=Count(v,1));
            }
        }
        static int Count(double v,int min){
            if(v!=Math.Floor(v)||v<min||v>1024)throw new InvalidDataException("Use integer samples >= 2 and gap >= 1.");
            return (int)v;
        }
        internal DdsCell Copy(){
            var c=(DdsCell)MemberwiseClone();
            if(Wave!=null)c.Wave=Wave.Copy();
            return c;
        }
        internal DdsCell[] SplitModulation(string target,double frequency,double level){
            if(Mode!="RAM"||Wave==null||!Wave.GateStep||Wave.Segments==null||Wave.Segments.Length==0||
               String.IsNullOrWhiteSpace(target)||target==Device||!(frequency>0&&frequency<500&&level>0&&level<=1))
                throw new InvalidDataException("Select two different DDS channels, a valid EO carrier and a positive RF amplitude.");
            var ao=Copy();var eo=Copy();
            ao.LibraryName=eo.LibraryName=null;
            ao.Name="AO AM";eo.Name="EO PM";
            eo.Device=target;eo.MHz=frequency;eo.Wave.OpticalCurve=null;
            foreach(var a in ao.Wave.Segments){
                a.Shape=WaveSegment.Encode(a.Envelope,"Constant");
                a.Phase=a.Offset=0;a.PmFormula=null;a.pmValues=null;
            }
            foreach(var e in eo.Wave.Segments){
                e.Shape=WaveSegment.Encode("Square",e.PhaseShape);
                e.Peak=level;e.AmFormula=null;e.amValues=null;
            }
            return new[]{ao,eo};
        }
        internal string StaticCurve;
        internal Burst Pulse(long n,Binding limits=null){
            var b=new Burst{Device=Device,Kind="AD9910",WidthNs=n,MHz=MHz,Amplitude=Amplitude,Degrees=Degrees};
            b.Validate();
            if(MHz>=500)throw new InvalidDataException(Device+": frequency must be below 500 MHz.");
            if(Mode=="Constant"){
                if(StaticCurve!=null){
                    if(limits==null)throw new InvalidDataException("Select a DDS channel for optical power.");
                    b.OpticalCurve=StaticCurve;b.Power=Amplitude;
                    b.Amplitude=new PowerCurve(StaticCurve,Device,MHz,limits.AttDb).Asf(Amplitude);
                }
                if(limits!=null)limits.CheckLevel(b.Amplitude);
                return b;
            }
            if(Mode!="RAM"||Wave==null||!Wave.GateStep)throw new InvalidDataException(Device+": invalid DDS waveform.");
            var trace=Wave.ForChannel(Device,MHz,limits);
            b.Tick=Wave.SampleNs;
            b.Samples=Enumerable.Repeat(0,SingleQubitRb.Guard(b.Tick)-1).Concat(trace.Words).ToArray();
            if(b.Samples.Length>1022)throw new InvalidDataException(Device+": waveform exceeds RAM including guard.");
            b.WidthNs=SingleQubitRb.RamWindowExtra+b.Tick*trace.Words.Count;
            b.Amplitude=b.Samples.Max(x=>(x>>2)&16383)/16383.0;
            if(n<Wave.RequiredNs(trace))throw new InvalidDataException(Device+": increase step duration to "+Wave.RequiredNs(trace)+" ns.");
            return b;
        }
    }
    public sealed class FastStep {
        public List<DdsCell> Cells=new List<DdsCell>();
        internal FastStep WithPrevious(SequenceData seq,Database db,IEnumerable<FastStep> previous){
            if(!Cells.Any(c=>c.Mode=="Inherit"))return this;
            var result=Copy();
            foreach(var c in result.Cells.Where(x=>x.Mode=="Inherit").ToList()){
                var prior=previous.Reverse().FirstOrDefault(s=>s.Enabled&&!s.Cells.Any(x=>x.Device==c.Device&&x.Mode=="Inherit"));
                var tone=prior==null?null:prior.ResolveBindings(seq,db).Cells.SingleOrDefault(x=>x.Device==c.Device&&x.Mode=="Constant");
                result.Cells.Remove(c);result.Cells.Add(tone==null?new DdsCell{Device=c.Device}:tone.Copy());
            }
            return result;
        }
        public List<StepVariable> Bindings=new List<StepVariable>();
        internal IEnumerable<string> Targets(Database db){
            if(Rb!=null&&Rb.GateStep){
                yield return "Repeat";
                if(Rb.Segments!=null)for(int i=1;i<=Rb.Segments.Length;i++){
                    yield return "Segment "+i+" / Peak";yield return "Segment "+i+" / Offset";yield return "Segment "+i+" / Phase";
                }
                yield break;
            }
            if(Rb!=null&&Rb.IsEcho&&!Rb.GateStep){
                yield return "DD / PiPeak";yield return "DD / PiOffsetDeg";
            }
            if(Rb!=null&&Rb.PiOnly){yield return "DD / PiCount";yield return "DD / SpacingNs";yield return "Repeat";yield break;}
            if(Rb!=null&&Rb.IsEcho){yield return "DD / PiCount";yield return "DD / SpacingNs";yield return "DD / ReadoutSign";yield break;}
            if(Rb!=null){if(Rb.Complex)yield break;yield return "RB / Seed";yield return "RB / Length";yield break;}
            yield return "Repeat";
            foreach(var b in db.Channels.Where(x=>db.Devices[x.Device].Kind=="TTLOut"))yield return b.Device+" / TTL";
            foreach(var c in Cells)foreach(var param in c.Parameters())yield return param.Key;
            if(Time!=null)foreach(var key in Time.Pulses.Where(x=>x.DDS).Select(x=>x.Device).Distinct()){
                yield return key+" / MHz";
                var lane=Time.Pulses.Where(p=>p.Device==key);
                if(lane.All(p=>p.OpticalCurve==null))yield return key+" / ASF";
                if(lane.All(p=>p.OpticalCurve!=null))yield return key+" / Power";
                yield return key+" / deg";
            }
            if(Raman!=null)foreach(var key in new[]{"PiUs","AxisDegrees","FreqAMHz","FreqEMHz","AmpA","AmpE","AttDb","GapNs","RiseANs","RiseENs","Tau1Us","Tau2Us","Delta1MHz","Delta2MHz"})
                yield return "RAM / "+key;
        }
        internal FastStep ResolveBindings(SequenceData seq,Database db){
            if(Bindings.Count==0&&!(Rb!=null&&Rb.Linked)&&!Cells.Any(c=>c.FromLibrary||c.Wave!=null&&c.Wave.Linked))return this;
            var step=Copy();
            foreach(var cell in step.Cells.Where(c=>c.FromLibrary))
                cell.Follow(SequenceBook.For(seq).WaveLibrary.SingleOrDefault(t=>t.Name==cell.LibraryName));
            foreach(var target in Bindings.Where(x=>x.Target!=null&&x.Target.EndsWith(" / TTL",StringComparison.Ordinal)))
                PythonExport.Require(db,target.Target.Substring(0,target.Target.Length-6),"TTLOut");
            var targets=new HashSet<string>(step.Targets(db));
            var parameters=step.Cells.SelectMany(c=>c.Parameters()).ToDictionary(p=>p.Key,p=>p.Value);
            foreach(var b in Bindings){
                if(!targets.Remove(b.Target))throw new InvalidDataException("Missing or duplicate variable target: "+b.Target);
                double v=Resolve(seq,b.Variable);
                Action<double> apply;
                if(parameters.TryGetValue(b.Target,out apply)){apply(v);continue;}
                if(b.Target=="Repeat"){
                    if(v<1||v>4096||v!=Math.Truncate(v))throw new InvalidDataException("Repeat requires an integer from 1 to 4096.");
                    step.Repeat=(int)v;continue;
                }
                int split=b.Target.LastIndexOf(" / ",StringComparison.Ordinal);
                string key=b.Target.Substring(0,split),field=b.Target.Substring(split+3);
                if(step.Rb!=null&&step.Rb.GateStep&&key.StartsWith("Segment ")){
                    var a=step.Rb.Segments[int.Parse(key.Substring(8))-1];
                    if(field=="Peak")a.Peak=v;else if(field=="Offset")a.Offset=v;else a.Phase=v;
                }else if(key=="DD"&&step.Rb!=null){
                    if(field=="PiPeak"){step.Rb.PiShape().Peak=v;continue;}
                    if(field=="PiOffsetDeg"){step.Rb.PiShape().Offset=v;continue;}
                    if(v< -1||v>Int32.MaxValue||v!=Math.Floor(v))throw new InvalidDataException("DD requires integer parameters.");
                    if(field=="PiCount")step.Rb.PiCount=(int)v;
                    else if(field=="SpacingNs")step.Rb.SpacingNs=(int)v;
                    else step.Rb.ReadoutSign=(int)v;
                }else if(key=="RB"&&step.Rb!=null){
                    if(v<0||v>Int32.MaxValue||v!=Math.Floor(v))throw new InvalidDataException("Use integer RB parameters.");
                    if(field=="Seed")step.Rb.Seed=(int)v;else step.Rb.Length=(int)v;
                }else if(field=="TTL"){
                    if(v!=0&&v!=1)throw new InvalidDataException(key+" requires 0 or 1.");
                    step.High.Remove(key);step.Low.Remove(key);
                    (v==1?step.High:step.Low).Add(key);
                }else if(field!="MHz"&&field!="ASF"&&field!="deg"&&key=="RAM"&&step.Raman!=null){
                    typeof(RamanGroup).GetField(field).SetValue(step.Raman,v);
                }else{
                    foreach(var pulse in step.Time.Pulses.Where(x=>x.Device==key)){
                        if(field=="MHz"){
                            if(!String.IsNullOrEmpty(step.FrequencyVariable))throw new InvalidDataException("Use either group MHz or channel MHz.");
                            pulse.MHz=v;
                        }else if(field=="ASF")pulse.Amplitude=v;
                        else if(field=="Power"){pulse.Power=v;pulse.ConvertPower();}
                        else pulse.Degrees=v;
                    }
                }
            }
            if(step.Rb!=null)step.Rb.SampleCommon(seq);
            foreach(var c in step.Cells)if(c.Wave!=null)c.Wave.SampleCommon(seq);
            return step;
        }
        public string Name="Step",DurationVariable="",FrequencyVariable="";
        public long Ns=10000;
        public int AnalogIndex=-1;
        public int DurationUnit;
        internal long UnitScale {get{if(DurationUnit<0||DurationUnit>3)throw new InvalidDataException("Invalid duration unit.");return new long[]{1,1000,1000000,1000000000}[DurationUnit];}}
        public int Repeat=1;
        public bool Enabled=true;
        public List<string> High=new List<string>();
        public List<string> Low=new List<string>();
        public ChannelGroup Time;
        public RamanGroup Raman;
        public SingleQubitRb Rb;
        internal IEnumerable<string> TtlReferences(){
            foreach(var key in High.Concat(Low))yield return key;
            foreach(var link in Bindings){
                const string suffix=" / TTL";
                if(link.Target!=null&&link.Target.EndsWith(suffix,StringComparison.Ordinal))
                    yield return link.Target.Substring(0,link.Target.Length-suffix.Length);
            }
            if(Time!=null)foreach(var p in Time.Pulses.Where(x=>x.Kind=="TTLOut"))yield return p.Device;
        }
        internal FastStep WithoutTtl(string key){
            var next=Copy();
            next.High.RemoveAll(x=>x==key);next.Low.RemoveAll(x=>x==key);
            next.Bindings.RemoveAll(x=>x.Target==key+" / TTL");
            if(next.Time!=null)next.Time.Pulses.RemoveAll(x=>x.Kind=="TTLOut"&&x.Device==key);
            return next;
        }
        internal FastStep Copy(){
            var copy=(FastStep)MemberwiseClone();
            copy.Cells=Cells.Select(c=>c.Copy()).ToList();
            copy.Bindings=Bindings.Select(x=>new StepVariable{Target=x.Target,Variable=x.Variable}).ToList();
            copy.Low=new List<string>(Low);
            copy.High=new List<string>(High);
            if(Rb!=null)copy.Rb=Rb.Copy();
            if(Time!=null)copy.Time=Time.Copy();
            if(Raman!=null)copy.Raman=Raman.Copy();
            return copy;
        }
        internal static double Resolve(SequenceData seq,string name){
            var v=seq.Variables.SingleOrDefault(x=>x.VariableName==name);
            if(v==null || double.IsNaN(v.VariableValue)||double.IsInfinity(v.VariableValue))
                throw new InvalidDataException("Missing or invalid variable: "+name);
            return v.VariableValue;
        }
        internal long Length(SequenceData seq){
            decimal n=String.IsNullOrEmpty(DurationVariable)?Ns:checked((decimal)Resolve(seq,DurationVariable)*UnitScale);
            if(n<1||n>1000000000000L||n!=Math.Truncate(n)||Repeat<1||Repeat>4096)
                throw new InvalidDataException(Name+": use integer ns and 1 to 4096 repeats.");
            return (long)n;
        }
    }
    public sealed class FastGroup {
        public string Id=Guid.NewGuid().ToString("N"),Name="Group 1";
        public bool TriggerOnly;
        public long OffsetNs=100000;
        public List<FastStep> Steps=new List<FastStep>();
        public override string ToString(){return Name;}
        internal long Append(SequenceData seq,Database db,ShotPlan plan,long origin){
            return AppendWithTiming(seq,db,plan,origin,null);
        }
        internal long AppendWithTiming(SequenceData seq,Database db,ShotPlan plan,long origin,Action<FastStep,FastStep,long> timing){
            long cursor=origin;
            decimal tick=PythonExport.Tick(db);
            if(OffsetNs<0||OffsetNs>1000000000||OffsetNs%tick!=0)throw new InvalidDataException("Check trigger offset and Core clock grid.");
            var active=Steps.Where(x=>x.Enabled).ToList();
            for(int index=0;index<active.Count;index++){
                var original=active[index];
                try{
                var resolved=original.ResolveBindings(seq,db).WithPrevious(seq,db,Steps.TakeWhile(x=>x!=original));
                var step=SequenceBook.For(seq).OutputStep(resolved,db);
                if(step.Cells.Count>0&&(step.Rb!=null||step.Raman!=null))
                    throw new InvalidDataException("Use a separate step for legacy RF0 or Raman.");
                if(step.Cells.GroupBy(x=>x.Device).Any(x=>x.Count()>1))throw new InvalidDataException("Duplicate DDS cell.");
                long n=step.Length(seq);
                if(timing!=null)timing(original,step,n);
                if(step.AnalogIndex>=0){
                    if(step.Rb!=null&&!step.Rb.Inline)throw new InvalidDataException("Use a separate step for standalone RF tests.");
                    var library=plan.Analog??SequenceBook.For(seq).Analog;
                    // Continue keeps the running DAC clock until the next explicit group.
                    long span=n;
                    if(step.Repeat==1){
                        for(int j=index+1;j<active.Count&&active[j].AnalogIndex<0;j++){
                            var following=active[j].ResolveBindings(seq,db);
                            span=checked(span+following.Length(seq)*following.Repeat);
                        }
                    }
                    library.Append(seq,db,step,plan,cursor,span,tick);
                }
                if(n%tick!=0)throw new InvalidDataException(step.Name+" is off the Core clock grid.");
                if(step.Rb!=null&&step.Rb.Paired){
                    if(step.Time!=null||step.Raman!=null||step.High.Count+step.Low.Count!=0||step.AnalogIndex>=0||!String.IsNullOrEmpty(step.FrequencyVariable))
                        throw new InvalidDataException("Use a separate DD step. IO4 is the pulse marker.");
                    if(!step.Rb.PiOnly&&(active.Count!=1||step.Repeat!=1))throw new InvalidDataException("Use a pi train inside a multi-step group.");
                    for(int rep=0;rep<step.Repeat;rep++){
                        if(cursor>1000000000000L-n||plan.Group.Pulses.Count+3L*(step.Rb.PiCount+2)>25000)throw new InvalidDataException("DD sequence too long.");
                        step.Rb.AppendPair(db,plan,cursor,n);cursor+=n;
                    }
                    continue;
                }
                RbTrace inline=null;
                if(step.Rb!=null&&step.Rb.Inline){
                    if(step.Time!=null||step.Raman!=null||!String.IsNullOrEmpty(step.FrequencyVariable))
                        throw new InvalidDataException("Use a separate column for a Time Group or Raman snapshot.");
                    InlineBank.Validate(db,tick);
                    inline=step.Rb.ForChannel(SingleQubitRb.Dds,80,db.Dds(SingleQubitRb.Dds));
                    long need=step.Rb.RequiredNs(inline);
                    if(n<need)throw new InvalidDataException(step.Name+": needs at least "+need+" ns.");
                }else if(step.Rb!=null){
                    if(Steps.Count(x=>x.Enabled)!=1||step.Repeat!=1||n<SingleQubitRb.Duration||step.High.Count+step.Low.Count>0||
                        step.Time!=null||step.Raman!=null||plan.Dwell.Count!=0||!String.IsNullOrEmpty(step.FrequencyVariable))
                        throw new InvalidDataException("RB needs one dedicated step >= 24000 ns. Clear Dwell, TTL overrides and repeats.");
                    InlineBank.Validate(db,tick);
                    plan.Rb=step.Rb.ForChannel(SingleQubitRb.Dds,80,db.Dds(SingleQubitRb.Dds));
                    if(plan.Rb.ProfileMode&&n<SingleQubitRb.Lead+plan.Rb.Width+2000)
                        throw new InvalidDataException("Increase RF0 step duration to "+(SingleQubitRb.Lead+plan.Rb.Width+2000)+" ns or longer.");
                    if(plan.Rb.IsEcho){
                        for(int j=0;j<plan.Rb.Codes.Count;j++)plan.Group.Pulses.Add(new Burst{Device="ttl4",Kind="TTLOut",
                            StartNs=SingleQubitRb.Lead+plan.Rb.CommandTime(j),WidthNs=1600});
                    }else if(step.Rb.Complex){
                        plan.Group.Pulses.Add(new Burst{Device="ttl4",Kind="TTLOut",StartNs=0,WidthNs=512});
                        for(int k=0;k<plan.Rb.Starts.Count;k++)plan.Group.Pulses.Add(new Burst{Device="ttl4",Kind="TTLOut",
                            StartNs=SingleQubitRb.Lead+SingleQubitRb.Dt*plan.Rb.Starts[k],WidthNs=SingleQubitRb.Dt*(plan.Rb.Ends[k]-plan.Rb.Starts[k])});
                    }else plan.Group.Pulses.Add(new Burst{Device="ttl4",Kind="TTLOut",StartNs=SingleQubitRb.Lead,WidthNs=plan.Rb.Width});
                    return n;
                }
                if(step.Time!=null && step.Raman!=null)throw new InvalidDataException("Choose one source per step.");
                var block=step.Time==null?new ChannelGroup():step.Time.Copy();
                block.Check();
                if(block.Length>n)throw new InvalidDataException(step.Name+": increase duration to at least "+block.Length+" ns.");
                if(!String.IsNullOrEmpty(step.FrequencyVariable)){
                    var tones=block.Pulses.Where(b=>b.DDS).ToList();
                    if(tones.Count==0)throw new InvalidDataException("MHz variable needs a DDS group.");
                    foreach(var b in tones)b.MHz=FastStep.Resolve(seq,step.FrequencyVariable);
                }
                foreach(var cell in step.Cells){
                    PythonExport.Require(db,cell.Device,"AD9910");
                    if(block.Pulses.Any(x=>x.Device==cell.Device))throw new InvalidDataException(cell.Device+" already assigned in Pulse Library.");
                    if(plan.Dwell.Any(x=>x.Device==cell.Device&&x.On))throw new InvalidDataException("Remove active Dwell on "+cell.Device+" before assigning a DDS cell.");
                    if(cell.Mode=="Off")plan.Lows.Add(cell.Device);
                    else block.Pulses.Add(cell.Pulse(n,db.Dds(cell.Device)));
                }
                foreach(var key in step.Low){
                    PythonExport.Require(db,key,"TTLOut");
                    if(step.High.Contains(key)||block.Pulses.Any(b=>b.Device==key))throw new InvalidDataException("Conflicting TTL on "+key);
                    plan.Lows.Add(key);
                }
                foreach(var key in step.High.Concat(plan.Dwell.Where(d=>d.Kind=="TTLOut"&&d.On&&!step.Low.Contains(d.Device)&&!step.High.Contains(d.Device)&&!block.Pulses.Any(b=>b.Device==d.Device)).Select(d=>d.Device))){
                    PythonExport.Require(db,key,"TTLOut");
                    if(block.Pulses.Any(b=>b.Device==key))throw new InvalidDataException(key+" already driven by the selected group.");
                    block.Pulses.Add(new Burst{Device=key,Kind="TTLOut",WidthNs=n});
                }
                block.Check();
                foreach(var p in block.Pulses){
                    PythonExport.Require(db,p.Device,p.Kind);
                    if(p.DDS)db.Dds(p.Device).CheckBurst(p);
                    if(p.StartNs%tick!=0||p.End%tick!=0)throw new InvalidDataException("Pulse off clock grid.");
                    if(!p.DDS&&db.UsedBy(p.Device)!="")throw new InvalidDataException("Reserved TTL "+p.Device);
                }
                long ramNs=0;
                if(step.Raman!=null){
                    var r=step.Raman;
                    var profile=r.Build();ramNs=(long)profile.A.Count*profile.DtNs;
                    if(ramNs<=8*tick||ramNs%tick!=0)throw new InvalidDataException("RAM timing incompatible with Core clock.");
                    if(ramNs>n)throw new InvalidDataException(step.Name+": RAM needs "+ramNs+" ns.");
                    if(plan.Ram!=null && !Operation.SameProfile(plan.Ram,r))
                        throw new InvalidDataException("Use one distinct Raman profile per shot.");
                    plan.Ram=r;
                }
                for(int k=0;k<step.Repeat;k++){
                    if(cursor>1000000000000L-n)throw new InvalidDataException("Sequence exceeds 1000 s.");
                    if(step.Raman!=null){
                        if(plan.Starts.Count>0&&cursor-plan.Starts.Last()-ramNs<8*tick)throw new InvalidDataException("Leave at least 8 mu between RAM gates.");
                        plan.Starts.Add(cursor);
                    }
                    if(inline!=null)InlinePulse.Append(plan,step.Rb,inline,cursor);
                    foreach(var b in block.Pulses){var p=b.Copy();p.StartNs+=cursor;plan.Group.Pulses.Add(p);}
                    if(plan.Group.Pulses.Count+plan.Starts.Count*2>(plan.Paired?25000:4096))throw new InvalidDataException("Limit is 4096 pulses per shot.");
                    cursor+=n;
                }
                }catch(InvalidDataException e){throw new InvalidDataException("Step "+(Steps.IndexOf(original)+1)+" / "+original.Name+": "+e.Message,e);}
            }
            if(plan.Inline.Count>0){
                if(plan.Ram!=null||plan.Dwell.Count!=0||plan.Lows.Contains("ttl4")||plan.Group.Pulses.Any(p=>p.Device=="ttl4"))
                    throw new InvalidDataException("Inline RF0 reserves IO4. Remove manual IO4, Raman and Dwell.");
                var bank=new InlineBank();foreach(var pulse in plan.Inline)bank.Slot(pulse);
                plan.InlineInfo=bank.Summary;
            }
            return cursor-origin;
        }
    }
    public sealed class IdleValue {
        public string Key,Device,Kind;
        public bool On;
        public double MHz,Amplitude,Degrees;
        public decimal Volts;
        internal Burst Burst(){return new Burst{Device=Device,Kind=Kind,WidthNs=On?1:0,MHz=MHz,Amplitude=Amplitude,Degrees=Degrees,Volts=Volts};}
    }
    internal sealed class DacSample {
        internal string Device,Key;
        internal long Start,Load;
        internal int Port;
        internal double Value;
    }
    [Serializable]
    public sealed class DacLibrary {
        internal List<AnalogGroup> Groups=new List<AnalogGroup>();
        internal Dictionary<int,string> Pins=new Dictionary<int,string>();
        internal int Pin(Binding b){
            foreach(var pair in Pins)if(pair.Value==b.Hardware)return pair.Key;
            int id=b.Id;while(Pins.ContainsKey(id))id++;
            Pins.Add(id,b.Hardware);return id;
        }
        internal void Rebind(SequenceData seq){
            Action<DimensionedParameter> reconnect=p=>{
                if(p==null||p.parameter.variable==null)return;
                var name=p.parameter.variable.VariableName;
                p.parameter.variable=seq.Variables.SingleOrDefault(v=>v.VariableName==name)??throw new InvalidDataException("Missing DAC variable "+name);
            };
            Func<Waveform,Waveform> common=w=>seq.CommonWaveforms.SingleOrDefault(x=>x.WaveformName==w.WaveformName)??throw new InvalidDataException("Missing common waveform "+w.WaveformName);
            foreach(var g in Groups){
                reconnect(g.TimeResolution);
                foreach(var ch in g.ChannelDatas.Values){
                    var w=ch.waveform;
                    if(w==null)continue;
                    if(ch.ChannelWaveformIsCommon){ch.waveform=common(w);continue;}
                    reconnect(w.WaveformDuration);
                    foreach(var param in w.XValues.Concat(w.YValues).Concat(w.ExtraParameters))reconnect(param);
                    if(w.ReferencedWaveforms!=null)for(int j=0;j<w.ReferencedWaveforms.Count;j++)
                        if(w.ReferencedWaveforms[j]!=null)w.ReferencedWaveforms[j]=common(w.ReferencedWaveforms[j]);
                }
            }
        }
        internal void Append(SequenceData seq,Database db,FastStep step,ShotPlan frame,long start,long length,decimal tick){
            if(step.AnalogIndex>=Groups.Count)throw new InvalidDataException("Missing ARTIQ analog group.");
            var group=Groups[step.AnalogIndex];
            long dt=checked((long)Math.Round(group.TimeResolution.getBaseValue()*1e9));
            var channels=group.ChannelDatas.Where(x=>x.Value.ChannelEnabled).OrderBy(x=>x.Key).ToList();
            if(channels.Count==0)throw new InvalidDataException(group.GroupName+": enable at least one DAC channel.");
            long settle=4000L*channels.Count;
            if(dt<=settle||dt%tick!=0||settle%tick!=0||4000%tick!=0)throw new InvalidDataException("Increase DAC time resolution above "+settle+" ns on the Core grid.");
            var bindings=channels.Select(x=>db.Channels.SingleOrDefault(b=>b.Hardware==Pins[x.Key])).ToArray();
            if(bindings.Any(b=>b==null||b.Port<0||b.Port>31||db.Devices[b.Device].Kind!="Zotino"))throw new InvalidDataException("Check selected Zotino ports.");
            if(channels.Any(x=>x.Value.waveform==null||x.Value.waveform.isWaveformReferenceRecursive()))throw new InvalidDataException("Missing or recursive DAC waveform.");
            long duration=checked((long)Math.Round(group.getEffectiveDuration()*1e9));
            if(duration<=0||duration>length||length<=settle)throw new InvalidDataException(group.GroupName+": waveform must fit before the next analog group, repeat or end of this sequence.");
            if((duration-1)/dt+1>(4096-frame.Dac.Count)/channels.Count/step.Repeat)throw new InvalidDataException("Limit is 4096 DAC samples per group.");
            for(int k=0;k<step.Repeat;k++)for(long t=0;t<duration;t+=dt){
                if(t+settle+32>length)throw new InvalidDataException("Leave time for the last DAC load.");
                for(int j=0;j<channels.Count;j++){
                    var b=bindings[j];var w=channels[j].Value.waveform;
                    var v=w.getValueAtTime(Math.Min(t*1e-9,w.getEffectiveWaveformDuration()),seq.Variables,seq.CommonWaveforms);
                    if(!(v>=-10&&v<=9.9997))throw new InvalidDataException(b.Hardware+": voltage out of range.");
                    long origin=start+length*k+t;
                    frame.Dac.Add(new DacSample{Device=b.Device,Key=b.Hardware,Port=b.Port,Start=origin+4000L*j,Load=origin+settle,Value=v});
                }
            }
        }
    }
    public sealed class DdsPowerMode {
        public string Device,Curve;
    }
    public sealed class SequenceBook {
        // No entry means preserve the original per-pulse interpretation of older sequences.
        public List<DdsPowerMode> PowerModes=new List<DdsPowerMode>();
        internal string CurveFor(string key,string legacy=null){
            var mode=PowerModes.SingleOrDefault(x=>x.Device==key);
            return mode==null?legacy:mode.Curve;
        }
        internal DdsCell ForOutput(DdsCell item){
            var mode=PowerModes.SingleOrDefault(x=>x.Device==item.Device);
            if(mode==null)return item;
            var c=item.Copy();
            if(c.Mode=="RAM"&&c.Wave!=null)c.Wave.OpticalCurve=mode.Curve;
            if(c.Mode=="Constant")c.StaticCurve=mode.Curve;
            return c;
        }
        internal FastStep OutputStep(FastStep resolved,Database db){
            if(PowerModes.Count==0)return resolved;
            var step=resolved.Copy();
            step.Cells=step.Cells.Select(ForOutput).ToList();
            var rb=step.Rb;
            if(rb!=null){
                rb.OpticalCurve=CurveFor(rb.Paired?rb.AmChannel:SingleQubitRb.Dds,rb.OpticalCurve);
                if(rb.Paired)rb.PmCurve=CurveFor(rb.PmChannel);
            }
            var r=step.Raman;
            if(r!=null){
                r.OpticalCurve=CurveFor(r.Aom,r.OpticalCurve);
                if(CurveFor(r.Eom)!=null)throw new InvalidDataException("Legacy Raman EOM uses a frequency sweep. Use DDS cells for calibrated output.");
            }
            if(step.Time!=null)foreach(var b in step.Time.Pulses.Where(x=>x.DDS)){
                var mode=PowerModes.SingleOrDefault(x=>x.Device==b.Device);
                if(mode==null)continue;
                double input=b.OpticalCurve==null?b.Amplitude:b.Power;
                b.OpticalCurve=mode.Curve;b.Power=input;b.Amplitude=input;
                if(mode.Curve!=null)b.ConvertPower();
            }
            return step;
        }
        [XmlIgnore] public DacLibrary Analog=new DacLibrary();
        public byte[] AnalogData {
            get{
                if(Analog.Groups.Count==0)return null;
                using(var stream=new MemoryStream()){
                    new System.Runtime.Serialization.DataContractSerializer(typeof(DacLibrary)).WriteObject(stream,Analog);
                    return stream.ToArray();
                }
            }
            set{
                if(value!=null)using(var stream=new MemoryStream(value))
                    Analog=(DacLibrary)new System.Runtime.Serialization.DataContractSerializer(typeof(DacLibrary)).ReadObject(stream);
            }
        }
        public List<IdleValue> Dwell=new List<IdleValue>();
        public List<DdsFunction> Functions=new List<DdsFunction>();
        public List<DdsCell> WaveLibrary=new List<DdsCell>();
        public List<FastGroup> Groups=new List<FastGroup>();
        public string Station="",Host="",Input="",Line="";
        public int Output=-1;
        public long WidthNs=10000;
        public List<string> Links=new List<string>();
        static readonly ConditionalWeakTable<SequenceData,SequenceBook> books=new ConditionalWeakTable<SequenceData,SequenceBook>();
        sealed class Link {internal string Id;}
        static readonly ConditionalWeakTable<TimeStep,Link> links=new ConditionalWeakTable<TimeStep,Link>();
        internal static SequenceBook For(SequenceData s){return books.GetOrCreateValue(s);}
        internal static string Id(TimeStep step){
            Link link;
            return links.TryGetValue(step.loopOriginalCopy??step,out link)?link.Id:"";
        }
        internal static void Assign(TimeStep step,string id){
            links.Remove(step);
            if(!String.IsNullOrEmpty(id))links.Add(step,new Link{Id=id});
        }
        internal static bool Used(SequenceData s){return s!=null&&s.TimeSteps.Any(t=>Id(t)!="");}
        // Keep the native binary object intact for legacy readers and Atticus.
        const long Magic=0x3151455351545241L;
        internal static void Write(Stream stream,SequenceData s){
            if(s==null)return;
            var book=For(s);
            if(book.PowerModes.Count==0&&book.Functions.Count==0&&book.WaveLibrary.Count==0&&book.Analog.Groups.Count==0&&book.Dwell.Count==0&&book.Groups.Count==0&&!Used(s)&&book.Output<0&&String.IsNullOrEmpty(book.Input))return;
            book.Links=s.TimeSteps.Select(Id).ToList();
            long pos=stream.Position;
            new XmlSerializer(typeof(SequenceBook)).Serialize(stream,book);
            var writer=new BinaryWriter(stream);
            writer.Write(stream.Position-pos);writer.Write(Magic);writer.Flush();
        }
        internal static void Restore(SequenceData target,byte[] snapshot){
            var copy=(SequenceData)Common.createDeepCopyBySerialization(target);
            using(var input=new MemoryStream(snapshot))Read(input,copy);
            SequenceBook restored;
            if(!books.TryGetValue(copy,out restored))throw new IOException("Missing ARTIQ sequence extension.");
            restored.Analog.Rebind(target);
            books.Remove(target);books.Add(target,restored);
            for(int i=0;i<target.TimeSteps.Count;i++)Assign(target.TimeSteps[i],restored.Links[i]);
        }
        internal static void Read(Stream stream,SequenceData s){
            if(s==null||stream.Length<16)return;
            stream.Position=stream.Length-16;
            var reader=new BinaryReader(stream);
            long n=reader.ReadInt64();
            if(reader.ReadInt64()!=Magic)return;
            try{
                if(n<=0||n>stream.Length-16||n>64000000)throw new InvalidDataException("Invalid ARTIQ extension.");
                stream.Position=stream.Length-16-n;
                using(var xml=XmlReader.Create(new MemoryStream(reader.ReadBytes((int)n)),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=64000000})){
                    var book=(SequenceBook)new XmlSerializer(typeof(SequenceBook)).Deserialize(xml);
                    if(book.Links.Count!=s.TimeSteps.Count||book.Groups.Any(g=>String.IsNullOrWhiteSpace(g.Id))||
                        book.Groups.Select(g=>g.Id).Distinct().Count()!=book.Groups.Count||
                        book.Links.Any(id=>id!=""&&id!="@dwell"&&!book.Groups.Any(g=>g.Id==id)))throw new InvalidDataException("Invalid group references.");
                    book.Analog.Rebind(s);books.Add(s,book);
                    for(int i=0;i<s.TimeSteps.Count;i++)Assign(s.TimeSteps[i],book.Links[i]);
                }
            }catch(Exception e){throw new IOException("Cannot load ARTIQ groups: "+e.Message,e);}
        }
    }
}


