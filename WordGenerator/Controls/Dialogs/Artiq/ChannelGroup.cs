using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

namespace WordGenerator.Artiq
{
    public sealed class Burst {
        public string Device, Kind;
        internal decimal Volts;
        // Session-only value, excluded from sequence and pulse serialization.
        internal double? OverrideAtt;
        internal double Attenuation(Binding channel){
            double a=OverrideAtt??channel.AttDb;
            if(!(a>=0&&a<=31.5&&a*2==Math.Truncate(a*2)))throw new InvalidDataException("Use 0 to 31.5 dB in 0.5 dB steps.");
            return a;
        }
        internal int[] Samples,Unshifted;
        internal int Tick;
        internal int Slot;
        public long StartNs, WidthNs;
        public double MHz=80, Amplitude=0.5, Degrees;
        public string OpticalCurve;
        public double Power;
        internal void ConvertPower(){
            if(OpticalCurve!=null)Amplitude=new PowerCurve(OpticalCurve,Device,double.NaN,0).Asf(Power);
        }
        public long End { get {return checked(StartNs+WidthNs);} }
        internal bool DDS { get {return Kind=="AD9910";} }
        public Burst Copy() { return (Burst)MemberwiseClone(); }
        internal bool SameTone(Burst other) {
            return MHz==other.MHz && Amplitude==other.Amplitude && Degrees==other.Degrees;
        }
        internal void Validate() {
            if(String.IsNullOrEmpty(Device) || (!DDS && Kind!="TTLOut") || StartNs<0 || WidthNs<=0 || End>1000000000000L)
                throw new InvalidDataException("Check channel, start and positive width (maximum group length 1000 s).");
            if(OpticalCurve!=null&&(!DDS||Amplitude!=new PowerCurve(OpticalCurve,Device,double.NaN,0).Asf(Power)))
                throw new InvalidDataException("Inconsistent optical calibration for "+Device);
            if(DDS && !(MHz>0 && MHz<=500 && Amplitude>=0 && Amplitude<=1 && Degrees>=-360 && Degrees<=360))
                throw new InvalidDataException("DDS requires 0 < MHz <= 500, amplitude 0 to 1, phase -360 to 360 degrees.");
        }
    }

    public sealed class ChannelGroup {
        public string Name="Group 1", Trigger="";
        public long OffsetNs=2000;
        public List<Burst> Pulses=new List<Burst>();
        internal long Length { get { return Pulses.Select(p=>p.End).DefaultIfEmpty(0).Max(); } }
        public ChannelGroup Copy() {
            var copy=(ChannelGroup)MemberwiseClone();
            copy.Pulses=Pulses.Select(p=>p.Copy()).ToList();
            return copy;
        }
        public override string ToString() {return Name;}
        internal void Check() {
            if(string.IsNullOrWhiteSpace(Name) || Pulses.Count>4096 || OffsetNs<0 || OffsetNs>1000000000L)
                throw new InvalidDataException("Check group name, offset (0 to 1 s) and pulse count (4096 maximum).");
            foreach(var b in Pulses) b.Validate();
            foreach(var lane in Pulses.GroupBy(b=>b.Device)) {
                long end=0;
                foreach(var b in lane.OrderBy(b=>b.StartNs)) {
                    if(b.StartNs<end || b.Kind!=lane.First().Kind)
                        throw new InvalidDataException("Overlapping pulses or inconsistent type on "+lane.Key);
                    end=b.End;
                }
            }
        }
        internal static void Save(string path,List<ChannelGroup> groups) {
            foreach(var g in groups) g.Check();
            using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                new XmlSerializer(typeof(List<ChannelGroup>)).Serialize(f,groups);
        }
        internal static List<ChannelGroup> Load(string path) {
            using(var r=XmlReader.Create(path,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5000000})) {
                var list=(List<ChannelGroup>)new XmlSerializer(typeof(List<ChannelGroup>)).Deserialize(r);
                if(list.Count==0 || list.Select(g=>g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=list.Count)
                    throw new InvalidDataException("Expected uniquely named channel groups.");
                foreach(var g in list) g.Check();
                return list;
            }
        }
    }

    internal static class PythonExport {
        internal static void Save(Form owner,string source) {
            using(var f=new SaveFileDialog {Filter="ARTIQ experiment|*.py",FileName="cicero_group.py",OverwritePrompt=false}) {
                if(f.ShowDialog(owner)!=DialogResult.OK) return;
                using(var w=new StreamWriter(new FileStream(f.FileName,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(false)))
                    w.Write(source);
            }
        }
        internal static decimal Tick(Database db) {
            decimal tick;
            if(db==null || !db.Devices.ContainsKey("core") || !decimal.TryParse(db.Devices["core"].Get("arguments").Get("ref_period").Text,
                NumberStyles.Float,CultureInfo.InvariantCulture,out tick) || tick<=0)
                throw new InvalidDataException("Save a valid core clock in ARTIQ Hardware Configuration.");
            return tick*1000000000m;
        }
        static long Mu(long ns,decimal tick) {
            if(ns%tick!=0) throw new InvalidDataException(ns+" ns is not on the core clock grid.");
            return checked((long)(ns/tick));
        }
        internal static void Require(Database db,string device,string kind) {
            if(db==null || !db.Channels.Any(c=>c.Device==device) || !db.Devices.ContainsKey(device) || db.Devices[device].Kind!=kind)
                throw new InvalidDataException("Select a "+kind+" logical channel in Hardware Configuration: "+device+
                    (kind=="TTLOut"?". For a saved TTL assignment, use Clear on the Unmapped row in ARTIQ Sequence. A required pulse marker needs a mapped output.":""));
            if(kind=="AD9910") {
                var args=db.Devices[device].Get("arguments");
                var sw=args.Get("sw_device").Text;
                if(!db.Devices.ContainsKey(sw) || db.Devices[sw].Kind!="TTLOut")
                    throw new InvalidDataException("Missing RF switch for "+device);
            }
        }
        static string F(double x) {return x.ToString("R",CultureInfo.InvariantCulture);}
        static string Tone(string handle,Burst b) {
            return handle+".set("+F(b.MHz)+" * MHz, amplitude="+F(b.Amplitude)+
                ", phase="+F((b.Degrees+360)%360/360)+", profile=DEFAULT_PROFILE)";
        }
        static StringBuilder Header() {
            return new StringBuilder().AppendLine("# Offline Cicero export. Review wiring, shared CPLDs, RTIO slack and RF levels before use.")
                .AppendLine("from artiq.experiment import EnvExperiment, kernel, at_mu, now_mu, delay, MHz, us, ms")
                .AppendLine("from artiq.coredevice.urukul import DEFAULT_PROFILE")
                .AppendLine("from numpy import int64").AppendLine()
                .AppendLine("class CiceroGroup(EnvExperiment):").AppendLine("    def build(self):")
                .AppendLine("        self.setattr_device('core')");
        }
        static void Bind(StringBuilder b,string field,string name) {
            b.AppendLine("        self."+field+" = self.get_device("+Value.Quote(name)+")");
        }
        static void Arm(StringBuilder b,bool triggered,long offset) {
            b.AppendLine("        self.core.break_realtime()");
            if(triggered) {
                b.AppendLine("        self.trigger.input()").AppendLine("        delay(10 * us)")
                 .AppendLine("        edge = self.trigger.timestamp_mu(self.trigger.gate_rising(1 * ms))")
                 .AppendLine("        if edge < 0:").AppendLine("            return")
                 .AppendLine("        origin = edge + int64("+offset+")");
            } else b.AppendLine("        origin = now_mu() + int64("+offset+")");
        }
        static void Kernel(StringBuilder b) {
            b.AppendLine().AppendLine("    @kernel").AppendLine("    def run(self):").AppendLine("        self.core.reset()");
        }
        public static string Generate(Database db,ChannelGroup group,bool forced,RamanGroup ram=null,IList<long> starts=null,long? delayMu=null) {
            if(forced) throw new InvalidOperationException("Release all overrides before exporting.");
            group.Check();
            if(group.Pulses.Count==0 && ram==null) throw new InvalidDataException("Add a pulse first.");
            decimal tick=Tick(db);
            var src=Header();
            var lanes=group.Pulses.GroupBy(x=>x.Device).ToArray();
            var boards=new Dictionary<string,string>();
            var names=new Dictionary<string,string>();
            var events=new SortedDictionary<long,List<string>>();
            var switches=new HashSet<string>();
            Action<long,string> add=(ns,cmd)=>{
                if(!events.ContainsKey(ns)) events[ns]=new List<string>();
                events[ns].Add(cmd);
            };
            bool trigger=!string.IsNullOrEmpty(group.Trigger);
            if(trigger) {Require(db,group.Trigger,"TTLInOut"); Bind(src,"trigger",group.Trigger);}
            foreach(var lane in lanes) {
                Require(db,lane.Key,lane.First().Kind);
                string name="ch"+names.Count;
                names.Add(lane.Key,name);
                Bind(src,name,lane.Key);
                if(lane.First().DDS) {
                    var args=db.Devices[lane.Key].Get("arguments");
                    if(!switches.Add(args.Get("sw_device").Text)) throw new InvalidDataException("Duplicate DDS switch.");
                    string board=args.Get("cpld_device").Text;
                    if(!boards.ContainsKey(board)) {
                        boards.Add(board,"board"+boards.Count);
                        Bind(src,boards[board],board);
                    }
                }
            }
            if(ram==null)Kernel(src);
            else {
                Require(db,ram.Eom,"AD9910");
                string shared=db.Devices[ram.Eom].Get("arguments").Get("cpld_device").Text;
                if(boards.ContainsKey(shared))throw new InvalidDataException("Reserve "+shared+" for Raman. Move ordinary DDS pulses to another board.");
                RamanSetup(src,db,ram);
                var profile=ram.Build();
                foreach(long t in starts){
                    add(t,"self.ao.sw.on()");
                    add(t,"self.eo.sw.on()");
                    add(t,"self.board.io_update.pulse_mu(8)");
                    long end=t+profile.A.Count*profile.DtNs;
                    add(end,"self.ao.sw.off()");
                    add(end,"self.eo.sw.off()");
                }
            }
            foreach(string board in boards.Values) src.AppendLine("        self."+board+".init()");
            foreach(var lane in lanes) {
                string name="self."+names[lane.Key];
                var list=lane.OrderBy(b=>b.StartNs).ToArray();
                bool dds=list[0].DDS;
                string pin=name+(dds?".sw":"");
                src.AppendLine("        "+pin+".off()");
                if(dds) {
                    src.AppendLine("        "+name+".init()").AppendLine("        "+name+".cfg_sw(False)");
                    var limits=db.Dds(lane.Key);
                    foreach(var pulse in list)limits.CheckBurst(pulse);
                    src.AppendLine("        "+name+".set_att("+limits.AttText+"*dB)");
                    src.AppendLine("        "+Tone(name,list[0])).AppendLine("        self.core.break_realtime()");
                }
                for(int i=0;i<list.Length;i++) {
                    var p=list[i];
                    Mu(p.StartNs,tick); Mu(p.End,tick);
                    if(i>0 && dds && !p.SameTone(list[i-1])) {
                        if(p.StartNs==list[i-1].End) throw new InvalidDataException(
                            "Insert an RF-off interval for SPI retuning on "+lane.Key+". Use Raman RAM for continuous modulation.");
                        add(list[i-1].End,Tone(name,p));
                    }
                    if(i==0 || p.StartNs>list[i-1].End) add(p.StartNs,pin+".on()");
                    if(i==list.Length-1 || p.End<list[i+1].StartNs) add(p.End,pin+".off()");
                }
            }
            src.AppendLine("        # RF switches use absolute timing. SPI tuning runs inside RF-off gaps.")
               .AppendLine("        # Attenuators retain their external settings. Use an exclusive board.");
            Arm(src,trigger,delayMu??Mu(group.OffsetNs,tick));
            var ready=new HashSet<string>();
            foreach(var ev in events) {
                string when="origin + int64("+Mu(ev.Key,tick)+")";
                src.AppendLine("        at_mu("+when+")");
                foreach(string cmd in ev.Value.Where(x=>!x.Contains(".set(")).OrderBy(x=>x.Contains("pulse_mu"))) {
                    string dev=cmd.Split('.')[1];
                    if(cmd.EndsWith(".on()") && ready.Contains(dev)) {
                        src.AppendLine("        if ready_"+dev+" > "+when+":")
                            .AppendLine("            raise ValueError('DDS tuning exceeds RF-off gap')");
                    }
                    src.AppendLine("        "+cmd);
                }
                foreach(string cmd in ev.Value.Where(x=>x.Contains(".set("))) {
                    string dev=cmd.Split('.')[1];
                    src.AppendLine("        "+cmd).AppendLine("        ready_"+dev+" = now_mu()");
                    ready.Add(dev);
                }
            }
            return src.AppendLine("        self.core.wait_until_mu(now_mu())").ToString();
        }
        static string Samples(IEnumerable<double> samples) {
            return "["+String.Join(", ",samples.Reverse().Select(x=>x.ToString("0.0################E+0",CultureInfo.InvariantCulture)))+"]";
        }
        public static string Raman(Database db,RamanGroup group,bool forced) {
            if(forced) throw new InvalidOperationException("Release all overrides before exporting.");
            Require(db,group.Trigger,"TTLInOut");
            return Generate(db,new ChannelGroup{Trigger=group.Trigger},forced,group,new long[]{0},group.DelayMu);
        }
        internal static string CheckRamBoard(Database db,RamanGroup group,RamanProfile p) {
            Require(db,group.Eom,"AD9910"); Require(db,group.Aom,"AD9910");
            db.Dds(group.Eom).CheckLevel(group.AmpE);
            db.Dds(group.Aom).CheckLevel(p.A.Max());
            var e=db.Devices[group.Eom].Get("arguments");
            var a=db.Devices[group.Aom].Get("arguments");
            string board=e.Get("cpld_device").Text;
            if(board!=a.Get("cpld_device").Text || e.Get("sw_device").Text==a.Get("sw_device").Text)
                throw new InvalidDataException("Raman RAM requires two distinct switches on a shared CPLD.");
            if(p.A.Count>256) throw new InvalidDataException("Profile exceeds the repository's 256-word write target.");
            return board;
        }
        internal static void RamanSetup(StringBuilder src,Database db,RamanGroup group) {
            var p=group.Build();
            string board=CheckRamBoard(db,group,p);
            src.Insert(0,"from artiq.coredevice.ad9910 import RAM_MODE_RAMPUP, RAM_DEST_ASF, RAM_DEST_POWASF, RAM_DEST_FTW\n");
            Bind(src,"board",board);
            Bind(src,"eo",group.Eom);
            Bind(src,"ao",group.Aom);
            src.AppendLine()
               .AppendLine("        self.a_words = [0] * "+p.A.Count)
               .AppendLine("        self.e_words = [0] * "+p.E.Count)
               .AppendLine("        self.ao.amplitude_to_ram("+Samples(p.A)+", self.a_words)");
            if(group.Transfer) src.AppendLine("        self.eo.frequency_to_ram("+Samples(p.E.Select(x=>x*1e6))+", self.e_words)");
            else src.AppendLine("        self.eo.turns_amplitude_to_ram("+Samples(p.E)+", ["+F(group.AmpE)+" * 1.0] * "+p.E.Count+", self.e_words)");
            Kernel(src);
            src.AppendLine("        # Two-output RAM template, assuming a 1 GHz system clock and exclusive CPLD.")
               .AppendLine("        self.board.init()")
               .AppendLine("        self.board.set_profile(0, DEFAULT_PROFILE)");
            foreach(string ch in new[]{"ao","eo"}) {
                string d="self."+ch;
                string dest=ch=="ao"?"RAM_DEST_ASF":group.Transfer?"RAM_DEST_FTW":"RAM_DEST_POWASF";
                src.AppendLine("        self.core.break_realtime()")
                   .AppendLine("        "+d+".sw.off()")
                   .AppendLine("        "+d+".init()")
                   .AppendLine("        "+d+".cfg_sw(False)")
                   .AppendLine("        "+d+".set_att("+F(ch=="ao"?group.AttDb:3)+" * 1.0)")
                   .AppendLine("        "+d+".set_cfr1(ram_enable=0)")
                   .AppendLine("        self.board.io_update.pulse_mu(8)")
                   .AppendLine("        "+d+".set_profile_ram(start=0, end="+(p.A.Count-1)+", step="+p.Step+", profile=DEFAULT_PROFILE, mode=RAM_MODE_RAMPUP)")
                   .AppendLine("        self.board.io_update.pulse_mu(8)")
                   .AppendLine("        delay(200 * us)")
                   .AppendLine("        "+d+".write_ram(self."+ch[0]+"_words)")
                   .AppendLine("        delay(200 * us)");
                string tuning=ch=="eo" && group.Transfer?"phase=0.0, amplitude="+F(group.AmpE)+" * 1.0":
                    "frequency="+F(ch=="eo"?group.FreqEMHz:group.FreqAMHz)+" * MHz, amplitude=0.0";
                src.AppendLine("        "+d+".set("+tuning+", ram_destination="+dest+")")
                   .AppendLine("        "+d+".set_cfr1(ram_enable=1, ram_destination="+dest+(dest=="RAM_DEST_FTW"?", osk_enable=1":"")+")")
                   .AppendLine("        self.board.io_update.pulse_mu(8)");
            }
        }
    }
}
