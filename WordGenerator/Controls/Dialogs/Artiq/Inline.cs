using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WordGenerator.Artiq {
    // Echo names are intentionally unknown to older clients, which must reject these steps.
    public sealed partial class SingleQubitRb {
        internal bool GateStep { get { return Echo=="Gate 4ns" || Echo=="Gate 16ns" || AutoRate; } }
        internal bool PiOnly { get { return Echo=="XY16 pi" || Echo=="CPMG pi"; } }
        internal bool Inline { get { return GateStep || PiOnly; } }
        // Keep the resolved period in the serialized gate name. Older clients reject unknown gates.
        internal const int MaxTick=65535*4;
        internal bool AutoRate {get{return Echo!=null&&Echo.StartsWith("Gate Auto ",StringComparison.Ordinal);}}
        internal int SampleNs {get{
            if(!AutoRate)return Echo=="Gate 4ns"?4:16;
            int ns;
            if(!int.TryParse(Echo.Substring(10),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out ns)||
                ns<4||ns>MaxTick||ns%4!=0)throw new InvalidDataException("Invalid Auto DDS RAM interval.");
            return ns;
        }}
        internal static int Guard(int tick){return (128+tick-1)/tick;}
        internal static int Count(decimal ns,int min,int tick){
            return checked((int)Math.Max(min,decimal.Round(ns/tick,0,MidpointRounding.AwayFromZero)));
        }
        internal static int ChooseTick(decimal[] targets){
            // The required RAM size decreases monotonically as the period grows.
            Func<int,bool> fits=tick=>{
                long used=Guard(tick)+2;
                for(int i=0;i<targets.Length;i++){
                    if(targets[i]<=0||targets[i]>1024m*tick)return false;
                    used+=Count(targets[i],i%2==0?2:1,tick);
                    if(used>1024)return false;
                }
                return true;
            };
            int lo=1,hi=MaxTick/4;
            if(!fits(MaxTick))throw new InvalidDataException("Auto: waveform exceeds 1024 RAM words even at 262140 ns per point. Shorten it or move long gaps to Sequence.");
            while(lo<hi){
                int mid=(lo+hi)/2;
                if(fits(mid*4))hi=mid;else lo=mid+1;
            }
            // Prefer exact pulse widths when this costs at most 5% in sampling interval.
            for(int step=lo;step<=Math.Min(MaxTick/4,lo*105/100);step++){
                int tick=4*step;
                bool exact=true;
                for(int i=0;i<targets.Length;i+=2)
                    if(targets[i]!=Count(targets[i],2,tick)*tick){exact=false;break;}
                if(exact)return tick;
            }
            return lo*4;
        }
        internal RbTrace ForEditor(){return ForChannel(Dds,80);}
        internal RbTrace ForChannel(string channel,double carrier,Binding limits=null){
            var trace=MakeTrace(channel,carrier,limits);
            if(limits!=null)limits.CheckWords(trace.Words);
            return trace;
        }
        RbTrace MakeTrace(string channel,double carrier,Binding limits){
            if(!Inline)return BuildFor(channel,carrier,Dt,limits);
            var v=Copy();
            if(GateStep){
                if(Segments==null||!Complex||Profiles||Length!=0)throw new InvalidDataException("Missing inline RAM samples.");
                v.Echo="";
            }else{
                if(ReadoutSign!=-1)throw new InvalidDataException("Use pi pulses only, without a readout binding.");
                v.Echo=Echo.Split(' ')[0];
                // Pi-only trains never play the preparation/readout profile.
                if(v.Paired&&(v.Segments==null||!v.Segments.Any(s=>s.Samples==16))){
                    var zero=Rotation(16);zero.Peak=0;
                    v.Segments=(v.Segments??new WaveSegment[0]).Concat(new[]{zero}).ToArray();
                }
            }
            return v.BuildFor(channel,carrier,SampleNs,limits);
        }
        // Includes RF switch window, idle-profile delay and its SPI transaction.
        internal const int RamWindowExtra=1024, IdleDelay=128, ProfileWrite=448;
        internal long RequiredNs(RbTrace t){
            if(PiOnly)return t.Evolution;
            if(GateStep)return (long)RamWindowExtra+IdleDelay+ProfileWrite+t.Words.Count*SampleNs;
            return Math.Max(24000L,t.Width+4000);
        }
    }
    internal sealed class InlinePulse {
        internal long Time,Window;
        internal int Tick;
        internal int[] Data;
        internal static void Append(ShotPlan plan,SingleQubitRb v,RbTrace t,long start){
            int count=v.PiOnly?v.PiCount:1;
            if(plan.Inline.Count+count>8192)throw new InvalidDataException("At most 8192 RF0 pulses per group.");
            for(int k=0;k<count;k++){
                // Gate origin is a command. DD uses the same calibrated pi command shift as the standalone sequence.
                long time=start+(v.PiOnly?t.CommandTime(k+1):0);
                int tick=v.SampleNs;
                int[] words=v.PiOnly?t.Words.Skip(t.EchoIndex(k+1)-8).Take(44).ToArray():
                    Enumerable.Repeat(0,SingleQubitRb.Guard(tick)-1).Concat(t.Words).ToArray();
                if(words.Length>1022)throw new InvalidDataException("RF0 waveform exceeds RAM including the 128 ns guard.");
                plan.Inline.Add(new InlinePulse{Time=time,Tick=tick,Data=words,Window=v.PiOnly?1600:SingleQubitRb.RamWindowExtra+tick*t.Words.Count});
            }
        }
        internal void Preview(ChannelGroup plot,bool overview){
            plot.Pulses.Add(new Burst{Device="ttl4",Kind="TTLOut",StartNs=Time,WidthNs=Window});
            int first=SingleQubitRb.Guard(Tick);
            int best=first;
            if(overview)for(int k=first;k<Data.Length;k++)if((Data[k]&65532)>(Data[best]&65532))best=k;
            for(int i=first;i<Data.Length;i++){
                int w=Data[overview?best:i];
                var p=new Burst{Device="RF0 / ASF",Kind="AD9910",MHz=80,StartNs=Time+448+i*Tick,
                    WidthNs=overview?(Data.Length-first)*Tick:Tick,Amplitude=((w>>2)&16383)/16383.0,Degrees=(w>>16)*360.0/65536};
                plot.Pulses.Add(p);var q=p.Copy();q.Device="RF0 / phase";plot.Pulses.Add(q);
                if(overview)break;
            }
        }
    }
    internal sealed class InlineBank {
        readonly List<InlinePulse> slots=new List<InlinePulse>();
        readonly List<int> words=new List<int>();
        readonly StringBuilder setup=new StringBuilder();
        internal int Slot(InlinePulse p){
            int id=slots.FindIndex(x=>x.Tick==p.Tick&&x.Data.SequenceEqual(p.Data));
            if(id>=0)return id;
            if(slots.Count>=7||words.Count+p.Data.Length>1022)throw new InvalidDataException("RF0 needs more than 7 profiles or 1024 RAM words. Reuse a shape or shorten it.");
            id=slots.Count;
            setup.AppendLine("        self.rb.set_profile_ram(start="+words.Count+", end="+(words.Count+p.Data.Length-1)+", step="+(p.Tick/4)+", profile="+id+", mode=RAM_MODE_RAMPUP)");
            words.AddRange(p.Data);slots.Add(p);return id;
        }
        internal string Data {get{return "[0,0,"+String.Join(",",words.AsEnumerable().Reverse())+"]";}}
        internal string Summary {get{return slots.Count+" / 7 profiles, "+(words.Count+2)+" / 1024 words";}}
        internal string Load {
            get{
                string s=setup.ToString()+"        self.rb.set_profile_ram(start="+words.Count+", end="+(words.Count+1)+", step=4, profile=7, mode=RAM_MODE_RAMPUP)\n        self.card.io_update.pulse_mu(8)\n";
                return RbTrace.Program.Replace("        self.rb.set(80.0*MHz",s+"        self.rb.set(80.0*MHz").Replace("phase_autoclear=1","phase_autoclear=0");
            }
        }
        internal static void Validate(Database db,decimal tick){
            PythonExport.Require(db,SingleQubitRb.Dds,"AD9910");PythonExport.Require(db,"ttl4","TTLOut");
            var args=db.Devices[SingleQubitRb.Dds].Get("arguments");
            if(!db.Devices.ContainsKey("urukul1_cpld"))throw new InvalidDataException("Missing urukul1_cpld.");
            var board=db.Devices["urukul1_cpld"].Get("arguments");
            if(tick!=1||args.Get("cpld_device").Text!="urukul1_cpld"||args.Get("chip_select").Text!="4"||
               args.Get("sw_device").Text!="ttl_urukul1_sw0"||args.Get("pll_en").Text!="1"||
               board.Get("proto_rev").Text!="8"||board.Get("clk_div").Text!="0"||(board.Get("refclk").Text!="125000000.0"&&board.Get("refclk").Text!="125000000"))
                throw new InvalidDataException("RF0 requires the verified Urukul 1 mapping, ProtoRev 8, 125 MHz reference and 1 ns Core.");
        }
    }

    // Split on long empty gaps. Repeated pulse records share a DMA handle.
    internal sealed class SparseRecords {
        internal readonly List<SortedDictionary<long,List<string>>> Records=new List<SortedDictionary<long,List<string>>>();
        internal readonly List<long> Lengths=new List<long>();
        internal readonly List<long[]> Schedule=new List<long[]>();
        readonly Dictionary<string,int> signatures=new Dictionary<string,int>();
        internal void Add(SortedDictionary<long,List<string>> events){
            var offsets=new List<long>();
            var chunk=new SortedDictionary<long,List<string>>();
            long start=0,last=0;
            Action flush=()=>{
                long duration=last-start+512;
                if(duration>100000000)throw new InvalidDataException("Dense sequence exceeds 100 ms without a 0.5 ms gap.");
                string signature=String.Join(";",chunk.Select(e=>e.Key+":"+String.Join(",",e.Value)));
                int id;
                if(!signatures.TryGetValue(signature,out id)){
                    id=Records.Count;
                    if(id>=256)throw new InvalidDataException("Too many distinct DMA fragments (256 maximum).");
                    signatures.Add(signature,id);Records.Add(chunk);Lengths.Add(duration);
                }
                offsets.Add(start);offsets.Add(id);
            };
            foreach(var e in events){
                if(chunk.Count>0&&e.Key-last>=500000){flush();chunk=new SortedDictionary<long,List<string>>();}
                if(chunk.Count==0)start=e.Key;
                chunk.Add(e.Key-start,e.Value);last=e.Key;
            }
            flush();Schedule.Add(offsets.ToArray());
        }
        internal const string Dispatch=@"
                pos = int32(self.windows[idx+2])
                count = int32(self.windows[pos])
                for part in range(count):
                    target = edge + offset + self.windows[pos+1+2*part]
                    while target - self.core.get_rtio_counter_mu() > 240000000:
                        self.core.wait_until_mu(self.core.get_rtio_counter_mu() + 80000000)
                        if self.cancelled():
                            raise ValueError('Sequence cancelled')
                    if target <= self.core.get_rtio_counter_mu():
                        raise ValueError('Sequence missed deadline')
                    at_mu(target)
                    self.core_dma.playback_handle(handles[int32(self.windows[pos+2+2*part])])";
    }
}
namespace WordGenerator.Artiq {
    internal static class InlineDemo {
        internal static SingleQubitRb AutoGate(){
            var gate=Gate(0);gate.Echo="Gate Auto 4";return gate;
        }
        internal static SingleQubitRb Gate(double degrees){
            return new SingleQubitRb{Echo="Gate 4ns",Length=0,Complex=true,Segments=new[]{
                new WaveSegment{Samples=75,Gap=1,Shape="Sine",Peak=.20,Phase=0,Offset=degrees}}};
        }
        internal static List<FastStep> Steps(){
            return new List<FastStep>{
                new FastStep{Name="Science 1",Ns=4000,Rb=Gate(0)},
                new FastStep{Name="XY16",Ns=16000000,Rb=new SingleQubitRb{Profiles=true,Echo="XY16 pi",PiCount=16}},
                new FastStep{Name="Science 2",Ns=4000,Rb=Gate(90)}};
        }
    }
}
