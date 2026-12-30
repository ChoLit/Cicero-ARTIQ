using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text;

namespace WordGenerator.Artiq {
    public sealed class DdsFunction {
        public string Name,Expression;
        public string Title {get{return Name;}}
        internal static string Resolve(DataStructures.SequenceData seq,string name){
            var hits=SequenceBook.For(seq).Functions.Where(f=>f.Name==name).ToList();
            if(String.IsNullOrWhiteSpace(name)||hits.Count!=1)throw new InvalidDataException("Missing or ambiguous Common Function: "+name);
            return hits[0].Expression;
        }
    }
    public sealed class WaveSegment {
        public int Samples,Gap;
        public double Peak,Phase,Offset;
        public string Shape,AmFormula,PmFormula;
        internal double[] amValues,pmValues;
        string amSource,pmSource;
        internal bool Linked {get{return Envelope=="Function"||PhaseShape=="Function"||Envelope=="Common"||PhaseShape=="Common";}}
        internal void SampleCommon(DataStructures.SequenceData seq){
            if(Envelope=="Function")amSource=DdsFunction.Resolve(seq,AmFormula);
            if(PhaseShape=="Function")pmSource=DdsFunction.Resolve(seq,PmFormula);
            if(Envelope=="Common")amValues=ReadCommon(seq,AmFormula);
            if(PhaseShape=="Common")pmValues=ReadCommon(seq,PmFormula);
        }
        double[] ReadCommon(DataStructures.SequenceData seq,string name){
            if(Samples<2||Samples>1024)throw new InvalidDataException("Check sample count.");
            var matches=seq.CommonWaveforms.Where(x=>x.WaveformName==name).ToList();
            if(String.IsNullOrWhiteSpace(name)||matches.Count!=1)throw new InvalidDataException("Missing or ambiguous Common Waveform: "+name);
            var w=matches[0];
            double duration=w.getEffectiveWaveformDuration();
            if(!(duration>0)||double.IsInfinity(duration))throw new InvalidDataException(name+": check duration.");
            var data=Enumerable.Repeat(double.NaN,Samples).ToArray();
            double half=duration/(2*Samples);
            w.getInterpolation(Samples,half,duration+half,data,0,seq.Variables,seq.CommonWaveforms);
            if(data.Any(x=>double.IsNaN(x)||double.IsInfinity(x)))throw new InvalidDataException(name+": invalid Common Waveform sample.");
            return data;
        }
        internal Func<double,double> Compile(bool am,int tick,int segment){
            if((am?Envelope:PhaseShape)=="Common"){
                var values=am?amValues:pmValues;
                if(values==null||values.Length!=Samples)throw new InvalidDataException("Resolve Common Waveforms first.");
                return u=>values[(int)(u*values.Length)];
            }
            bool linked=(am?Envelope:PhaseShape)=="Function";
            if(!linked&&(am?Envelope:PhaseShape)!="Formula")return null;
            string label="Segment "+segment+(am?" AM":" PM");
            try{
                var fn=DdsFormula.Parse(linked?(am?amSource:pmSource):(am?AmFormula:PmFormula),Samples*tick);
                return u=>{
                    try{return fn(u);}
                    catch(InvalidDataException e){throw new InvalidDataException(label+" at u="+u.ToString("G5")+": "+e.Message);}
                };
            }catch(InvalidDataException e){throw new InvalidDataException(label+": "+e.Message);}
        }
        // A compound shape is rejected by older readers instead of silently using sin^2.
        internal string Envelope {get{return Shape!=null&&Shape.Contains("/")?Shape.Split('/')[0]:"Sin²";}}
        internal string PhaseShape {get{return Shape==null?null:Shape.Substring(Shape.IndexOf('/')+1);}}
        internal static string Encode(string am,string pm){return am=="Sin²"?pm:am+"/"+pm;}
        internal double Level(double u){
            switch(Envelope){
                case "Sin²":return Math.Pow(Math.Sin(Math.PI*u),2);
                case "Gaussian":return Math.Exp(-18*(u-.5)*(u-.5));
                case "Flat top":return Math.Pow(Math.Sin(Math.PI*Math.Min(.5,2*Math.Min(u,1-u))),2);
                case "Triangle":return 1-Math.Abs(2*u-1);
                case "Square":return 1;
                default:throw new InvalidDataException("Choose an amplitude envelope.");
            }
        }
        internal WaveSegment Copy(){return (WaveSegment)MemberwiseClone();}
        internal static WaveSegment[] Example(){
            return new[]{
                new WaveSegment{Samples=96,Gap=48,Peak=.18,Shape="Sine",Phase=120},
                new WaveSegment{Samples=152,Gap=80,Peak=.25,Shape="Quadratic",Phase=300},
                new WaveSegment{Samples=192,Gap=8,Peak=.20,Shape="Cosine x2",Phase=135}};
        }
    }
    // Scope fixture for the second Urukul, channel 0. Each signed axis is a pi/2.
    public sealed partial class SingleQubitRb {
        public bool Complex,Profiles;
        public string Interleave="";
        public int Seed=20261228, Length=8;
        internal const string Dds="urukul1_ch0";
        internal const int Dt=16, Lead=2000, Duration=24000;
        // A custom waveform uses Length=0 so pre-editor clients reject it.
        public WaveSegment[] Segments;
        public string OpticalCurve;
        internal bool Linked {get{return Segments!=null&&Segments.Any(s=>s!=null&&s.Linked);}}
        internal void SampleCommon(DataStructures.SequenceData seq){
            if(Linked)foreach(var s in Segments)s.SampleCommon(seq);
        }
        internal SingleQubitRb Copy(){
            var copy=(SingleQubitRb)MemberwiseClone();
            if(Segments!=null)copy.Segments=Segments.Select(x=>x==null?null:x.Copy()).ToArray();
            return copy;
        }
        // Signed permutation of the three Bloch axes. Compose in time order.
        static string Rotate(string basis,int gate){
            string map=new[]{"XZyxzY","XzYxZy","zYXZyx","ZYxzyX"}[gate];
            return new string(basis.Select(x=>map["XYZxyz".IndexOf(x)]).ToArray());
        }
        static string Apply(string state,string gates){
            foreach(char g in gates)state=Rotate(state,g-'0');
            return state;
        }
        static List<string> BuildGroup(){
            var states=new List<string>{"XYZ"};
            var paths=new List<string>{""};
            for(int i=0;i<states.Count;i++)for(int j=0;j<4;j++){
                var state=Rotate(states[i],j);
                if(!states.Contains(state)){states.Add(state);paths.Add(paths[i]+j);}
            }
            if(paths.Count!=24||paths.Max(s=>s.Length)>4)throw new InvalidOperationException("Invalid Clifford group.");
            return paths;
        }
        static readonly List<string> group=BuildGroup();
        // Precompute the 24-state transitions once, keeping the original BFS and RNG order.
        static readonly int[,] nextState=new int[24,24];
        static readonly int[] inverse=new int[24];
        static SingleQubitRb(){
            var states=group.Select(g=>Apply("XYZ",g)).ToList();
            for(int i=0;i<24;i++)for(int j=0;j<24;j++){
                int n=states.IndexOf(Apply(states[i],group[j]));
                if(n<0)throw new InvalidOperationException("Clifford transition");
                nextState[i,j]=n;
                if(n==0)inverse[i]=j;
            }
        }
        // Non-complex modes store fixed-width rotation templates in Segments.
        // Old clients reject these combinations rather than silently playing defaults.
        internal static WaveSegment Rotation(int samples){
            return new WaveSegment{Samples=samples,Gap=4,Peak=.25,Shape="Constant"};
        }
        internal WaveSegment PiShape(){
            var part=(Segments??new WaveSegment[0]).SingleOrDefault(x=>x.Samples==32);
            if(part==null){
                part=Rotation(32);
                Segments=(Segments??new WaveSegment[0]).Concat(new[]{part}).ToArray();
            }
            return part;
        }
        RbTrace RotationData(int samples,Binding limits){
            var part=Segments==null?Rotation(samples):Segments.SingleOrDefault(s=>s.Samples==samples)??Rotation(samples);
            var pulse=new SingleQubitRb{Complex=true,Length=0,Segments=new[]{part},OpticalCurve=OpticalCurve};
            return pulse.BuildFor(Paired?AmChannel:Dds,Paired?AmMHz:80,Dt,limits);
        }
        internal RbTrace Build(){return BuildFor(Dds,80);}
        internal RbTrace BuildFor(string channel,double carrier,int tick=Dt,Binding limits=null){
            string extra="";
            if(!String.IsNullOrEmpty(Interleave)){
                if(Complex||IsEcho)throw new InvalidDataException("Interleaving requires a standalone RB step.");
                switch(Interleave){
                    case "X/2":extra="0";break;
                    case "Y/2":extra="2";break;
                    case "X":extra="00";break;
                    case "Y":extra="22";break;
                    default:throw new InvalidDataException("Unknown interleaved gate.");
                }
            }
            bool custom=Complex&&Segments!=null;
            if(!Complex&&Segments!=null&&(Segments.Length==0||Segments.Length>2||
                Segments.Any(s=>s==null||s.Gap!=4||s.Samples!=16&&(!IsEcho||s.Samples!=32))||
                Segments.Select(s=>s.Samples).Distinct().Count()!=Segments.Length))
                throw new InvalidDataException("Use one 16-sample pi/2 and/or one 32-sample pi pulse, with 4 gap samples.");
            if(custom&&(!Complex||Profiles||IsEcho||Length!=0||Segments.Length<1||Segments.Length>16))
                throw new InvalidDataException("Use 1-16 segments in a dedicated AM+PM waveform.");
            if(IsEcho)return BuildEcho(RotationData(16,limits),RotationData(32,limits));
            if(Seed<0||(!custom&&(Length<1||Length>(Profiles?4096:11)))||Profiles&&Complex)throw new InvalidDataException("Check RB seed and length (1-11 RAM or 1-4096 profiles).");
            if(Complex){
                var train=new RbTrace();
                var curve=OpticalCurve==null?null:new PowerCurve(OpticalCurve,channel,carrier,limits==null?20:limits.AttDb);
                var segments=Segments??WaveSegment.Example();
                for(int k=0;k<segments.Length;k++){
                    var a=segments[k];
                    if(a==null||a.Samples<2||a.Gap<1||train.Words.Count+(long)a.Samples+a.Gap>1024)
                        throw new InvalidDataException("Segment "+(k+1)+": use at least 2 samples and 1 gap sample. Maximum 1024 words including the initial zero.");
                    if(!(a.Peak>=0&&a.Peak<=1&&Math.Abs(a.Phase)<=3600&&Math.Abs(a.Offset)<=3600))
                        throw new InvalidDataException("Segment "+(k+1)+": check peak (0 to 1) and phase values within +/-3600 degrees.");
                    if(limits!=null&&curve==null)limits.CheckLevel(a.Peak);
                    var am=a.Compile(true,tick,k+1);var pm=a.Compile(false,tick,k+1);
                    train.Starts.Add(train.Words.Count);
                    for(int j=0;j<a.Samples;j++){
                        double t=(j+.5)/a.Samples;
                        double f;
                        if(pm!=null)f=pm(t);
                        else switch(a.PhaseShape){
                            case "Constant": f=0;break;
                            case "Sine": f=Math.Sin(2*Math.PI*t);break;
                            case "Quadratic": f=t*t-.5;break;
                            case "Cosine x2": f=Math.Cos(4*Math.PI*t);break;
                            case "Linear": f=t-.5;break;
                            default:throw new InvalidDataException("Choose a phase function.");
                        }
                        double level=am==null?a.Level(t):am(t);
                        if(!(level>=-1e-12&&level<=1+1e-12))throw new InvalidDataException("Segment "+(k+1)+" AM sample "+(j+1)+": formula must return 0 to 1.");
                        double target=a.Peak*Math.Min(1,Math.Max(0,level));
                        double phase=a.Offset+a.Phase*f;
                        if(pm!=null&&!(Math.Abs(phase)<=7200))throw new InvalidDataException("Segment "+(k+1)+" PM sample "+(j+1)+": phase exceeds +/-7200 deg.");
                        double rf=curve==null?target:curve.Asf(target);
                        if(limits!=null)limits.CheckLevel(rf);
                        train.Point(rf,phase,k);
                    }
                    train.Ends.Add(train.Words.Count);
                    for(int j=0;j<a.Gap;j++)train.Point(0,0,k);
                }
                return train;
            }
            var halfPulse=RotationData(16,limits);
            var rng=new Random(Seed);
            var result=new RbTrace();
            int state=0;
            int interleaved=group.FindIndex(path=>Apply("XYZ",path)==Apply("XYZ",extra));
            for(int i=0;i<=Length;i++){
                int id=i==Length?inverse[state]:rng.Next(24);
                var gates=group[id];
                state=nextState[state,id];
                if(i<Length&&extra.Length>0){
                    gates+=extra;
                    state=nextState[state,interleaved];
                }
                result.Ids.Add(id);
                foreach(char g in gates){
                    if(Profiles){
                        result.Codes.Add((g-'0')+4*(result.Codes.Count%2));
                        result.Stages.Add(i);
                        continue;
                    }
                    int angle=new[]{0,180,90,-90}[g-'0'];
                    for(int j=0;j<20;j++){
                        result.Words.Add(j<16?RbTrace.RotateWord(halfPulse.Words[j+1],angle):0);
                        result.Stages.Add(i);
                    }
                }
            }
            if(state!=0)throw new InvalidDataException("Invalid Clifford recovery.");
            if(Profiles){

                result.Words.Clear();
                foreach(int phase in new[]{0,180,90,-90})for(int j=-8;j<20;j++){
                    result.Words.Add(RbTrace.RotateWord(j>=0&&j<16?halfPulse.Words[j+1]:0,phase));
                }
                result.ProfileMode=true;
                return result;
            }
            // An all-identity draw remains a valid RB trial. Keep its drive at zero.
            if(result.Words.Count==1)for(int j=0;j<20;j++)result.Point(0,0,0);
            if(state!=0||result.Words.Count>1024)
                throw new InvalidDataException("Empty or invalid RB trace. Try another seed.");
            return result;
        }
    }
    internal sealed partial class RbTrace {
        internal bool ProfileMode;
        internal const int Period=800;
        internal List<int> Codes=new List<int>();
        internal long Width {get{return IsEcho?Evolution+4000:ProfileMode?Math.Max(1,Codes.Count)*Period:Words.Count*SingleQubitRb.Dt;}}
        internal string Packed {get{
            var words=new List<int>{Codes.Count};
            if(IsEcho)words.Add(Spacing);
            for(int j=0;j<Codes.Count;j+=10){
                int word=0;
                for(int k=0;k<10&&j+k<Codes.Count;k++)word|=Codes[j+k]<<(3*k);
                words.Add(word);
            }
            return "["+String.Join(",",words)+"]";
        }}
        internal List<int> Starts=new List<int>(),Ends=new List<int>();
        internal List<int> Ids=new List<int>(),Words=new List<int>{0},Stages=new List<int>{-1};
        internal void Point(double amplitude,double degrees,int stage){
            Words.Add(unchecked(((int)Math.Round(degrees*65536/360)&65535)<<16 | ((int)Math.Round(16383*amplitude)<<2)));
            Stages.Add(stage);
        }
        internal static int RotateWord(int word,int degrees){
            return unchecked(word+((degrees/90)<<30));
        }
        internal double Amplitude(int i){return ((Words[i]>>2)&16383)/16383.0;}
        internal double Phase(int i){return (Words[i]>>16)*360.0/65536;}
        internal string Summary {get{return IsEcho?EchoName+" / "+(Codes.Count-2)+" pi / spacing "+Spacing+" ns / T = "+(Evolution/1e9)+" s / RF0 + IO4 / NI trigger only":ProfileMode?"Long RB / RF0 / shared profiles / "+(Ids.Count-1)+" Cliffords + recovery / "+Codes.Count+" rotations / 800 ns each":Starts.Count>0?"RF0 / 80 MHz / "+Starts.Count+" AM+PM bursts / "+(2+2*Starts.Count)+" IO4 edges / "+Words.Count+" words":"RB / urukul1_ch0 / 80 MHz / peak amplitude "+Words.Max(w=>(w>>2)&16383)/16383.0+" / "+(Ids.Count-1)+" Cliffords + recovery / "+(Words.Any(w=>w!=0)?(Words.Count-1)/20:0)+" rotations / "+Words.Count+" words";}}
        internal void Preview(ChannelGroup plot){
            if(ProfileMode){
                for(int j=0;j<Codes.Count;j++){
                    bool half=j==0||j==Codes.Count-1;
                    int index=IsEcho?EchoIndex(j)+(half?7:15):(Codes[j]%4)*28+15;
                    var peak=new Burst{Device="RF0 / ASF",Kind="AD9910",StartNs=SingleQubitRb.Lead+(IsEcho?CommandTime(j):j*Period),WidthNs=IsEcho&&!half?512:256,Amplitude=Amplitude(index),Degrees=Phase(index)};
                    plot.Pulses.Add(peak);
                    var angle=peak.Copy();angle.Device="RF0 / phase";plot.Pulses.Add(angle);
                }
                return;
            }
            for(int i=0;i<Words.Count;i++){
                var sample=new Burst{Device="RF0 / ASF",Kind="AD9910",StartNs=SingleQubitRb.Lead+i*SingleQubitRb.Dt,
                    WidthNs=SingleQubitRb.Dt,Amplitude=Amplitude(i),Degrees=Phase(i)};
                plot.Pulses.Add(sample);
                var phase=sample.Copy();phase.Device="RF0 / phase";plot.Pulses.Add(phase);
            }
        }
        internal const string Header="from artiq.coredevice.ad9910 import RAM_MODE_RAMPUP, RAM_DEST_POWASF, _AD9910_REG_RAM\nfrom artiq.coredevice import urukul, spi2 as spi";
        internal const string Devices=@"        self.rb = self.get_device('urukul1_ch0')
        self.card = self.get_device('urukul1_cpld')";
        internal static string SetupFor(Database db){return Setup.Replace("20.0*dB",db.Dds(SingleQubitRb.Dds).AttText+"*dB");}
        internal const string Setup=@"        self.core.break_realtime()
        self.rb.sw.off()
        delay_mu(16)
        self.card.init()
        self.core.break_realtime()
        self.rb.init()
        self.rb.cfg_sw(False)
        self.rb.set_att(20.0*dB)
        self.card.set_profile(0, DEFAULT_PROFILE)";
        internal const string Program=@"        self.core.break_realtime()
        self.rb.sw.off()
        delay(2*us)
        self.rb.set_cfr1(ram_enable=0)
        self.card.io_update.pulse_mu(8)
        self.rb.set_profile_ram(start=0, end=len(rb_words)-1, step=4, profile=DEFAULT_PROFILE, mode=RAM_MODE_RAMPUP)
        self.card.io_update.pulse_mu(8)
        delay(2*ms)
        # Keep CS asserted across all RAM words. Refill SPI scheduling slack before the queue empties.
        if len(rb_words) <= 128:
            self.rb.write_ram(rb_words)
        else:
            self.rb.bus.set_config_mu(urukul.SPI_CONFIG, 8, urukul.SPIT_DDS_WR, self.rb.chip_select)
            self.rb.bus.write(_AD9910_REG_RAM << 24)
            self.rb.bus.set_config_mu(urukul.SPI_CONFIG, 32, urukul.SPIT_DDS_WR, self.rb.chip_select)
            for k in range(len(rb_words)-1):
                self.rb.bus.write(rb_words[k])
                if k % 64 == 63:
                    self.core.break_realtime()
                    delay(200*us)
            self.rb.bus.set_config_mu(urukul.SPI_CONFIG | spi.SPI_END, 32, urukul.SPIT_DDS_WR, self.rb.chip_select)
            self.rb.bus.write(rb_words[len(rb_words)-1])
        self.core.break_realtime()
        delay(2*ms)
        self.rb.set(80.0*MHz, amplitude=0.25, ram_destination=RAM_DEST_POWASF)
        self.rb.set_cfr2(matched_latency_enable=1)
        self.rb.set_cfr1(ram_enable=1, ram_destination=RAM_DEST_POWASF, phase_autoclear=1)
        self.card.io_update.pulse_mu(8)
        delay(30*us)";
        internal const string Playback=@"
    @kernel
    def play_profiles(self, packed: TList(TInt32)):
        start = now_mu()
        for j in range(packed[0]):
            at_mu(start + int64(j)*800)
            profile = (packed[1 + j//10] >> ((j%10)*3)) & 7
            self.card.set_profile(0, profile)
            # Re-latch settled profile pins inside the 128 ns zero prefix (Urukul proto 8).
            at_mu(start + int64(j)*800 + 448)
            self.card.io_update.pulse_mu(8)
";
        internal string LoadProgram {get{
            if(!ProfileMode)return Program;
            return Program.Replace("        self.rb.set(80.0*MHz", IsEcho?EchoSetup:@"        for p in range(8):
            first = (p % 4)*28
            self.rb.set_profile_ram(start=first, end=first+27, step=4, profile=p, mode=RAM_MODE_RAMPUP)
        self.card.io_update.pulse_mu(8)
        self.rb.set(80.0*MHz").Replace("phase_autoclear=1","phase_autoclear=0");
        }}
        internal const string Shutdown=@"        self.rb.sw.off()
        delay_mu(16)
        self.rb.set_cfr1(ram_enable=0)
        self.rb.set_cfr2()
        self.card.io_update.pulse_mu(8)
        self.rb.set_att(31.5*dB)
        self.rb.set(80.0*MHz, amplitude=0.0)";
        internal string Data {get{return "["+String.Join(",",Words.AsEnumerable().Reverse())+"]";}}
        internal string Csv(){
            if(IsEcho)return EchoCsv();
            if(ProfileMode){
                var table=new StringBuilder("index,command_ns,stage,clifford_id,recovery,profile,phase_deg\n");
                for(int i=0;i<Codes.Count;i++){
                    int k=Stages[i+1];
                    table.AppendLine(String.Join(",",i,i*Period,k,Ids[k],k==Ids.Count-1?1:0,Codes[i],Phase((Codes[i]%4)*28+8)));
                }
                return table.ToString();
            }
            var s=new StringBuilder("sample,from_marker_ns,stage,clifford_id,recovery,asf,phase_deg,word_hex\n");
            for(int i=0;i<Words.Count;i++){
                int k=Stages[i];
                s.AppendLine(String.Format(CultureInfo.InvariantCulture,"{0},{1},{2},{3},{4},{5:R},{6},0x{7:X8}",i,i*SingleQubitRb.Dt,k,k<0||Ids.Count==0?-1:Ids[k],k>=0&&k==Ids.Count-1?1:0,Amplitude(i),Phase(i),Words[i]));
            }
            return s.ToString();
        }
    }
}
