using System;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Diagnostics;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace WordGenerator.Artiq {
    // Build against a snapshot of the selected station. Never execute the imported file.
    internal sealed class OverridePlan {
        internal readonly string Host, DatabaseText, Program, Summary;
        internal readonly bool Hold, Zero;
        internal const string Done="CICERO_OVERRIDE_COMPLETED";
        static string F(double v) {return v.ToString("0.0############",CultureInfo.InvariantCulture);}
        internal static string Address(Database db) {
            string h=Stations.Host(db);
            if(String.IsNullOrWhiteSpace(h)||h.StartsWith("-")||Uri.CheckHostName(h)==UriHostNameType.Unknown ||
                h.Any(ch=>!Char.IsLetterOrDigit(ch)&&".:-".IndexOf(ch)<0))
                throw new InvalidDataException("Save a valid Core host in Hardware Configuration.");
            return h;
        }
        static readonly Dictionary<string,string> drivers=new Dictionary<string,string>{
            {"Core","core"},{"CPLD","urukul"},{"AD9910","ad9910"},{"TTLOut","ttl"},
            {"SPIMaster","spi2"},{"Zotino","zotino"}
        };
        internal OverridePlan(Database source,IDictionary<string,Burst> values,int ms,bool zero,bool resident=false) {
            Host=Address(source);
            if(ms<0 || ms>5000)throw new InvalidDataException("Use 1 to 5000 ms or Hold.");
            Zero=zero;Hold=!zero && ms==0;
            if(!zero && values.Count==0)throw new InvalidDataException("Check Override? for at least one output.");
            var all=source.Copy();
            var db=new Database{Host=all.Host};
            foreach(var pair in all.Devices) {
                Value v=pair.Value;
                string module;
                if(!drivers.TryGetValue(v.Kind,out module))continue;
                if(v.Get("type").Text!="local"||v.Get("module").Text!="artiq.coredevice."+module)
                    throw new InvalidDataException("Unexpected ARTIQ driver: "+pair.Key);
                db.Devices.Add(pair.Key,v);
            }
            db.Validate();
            if(!db.Devices.ContainsKey("core")||db.Devices["core"].Kind!="Core")
                throw new InvalidDataException("Missing Core.");
            DatabaseText=db.Render();
            var lines=new StringBuilder("from artiq.experiment import *\n\nclass CiceroOverride(EnvExperiment):\n    def build(self):\n        self.setattr_device('core')\n");
            var refs=new Dictionary<string,string>();
            Func<string,string,string> bind=(key,kind)=>{
                if(!db.Devices.ContainsKey(key)||db.Devices[key].Kind!=kind)
                    throw new InvalidDataException("Invalid "+kind+" device: "+key);
                if(!refs.ContainsKey(key)) {
                    string alias="ch"+refs.Count;
                    lines.AppendLine("        self."+alias+" = self.get_device("+Value.Quote(key)+")");
                    refs[key]="self."+alias;
                }
                return refs[key];
            };
            var code=new StringBuilder();
            Action<string> emit=s=>code.AppendLine("        "+s);
            var gates=new HashSet<string>();
            var switches=new HashSet<string>();
            var rf=new List<Tuple<string,Burst>>();
            var dac=new Dictionary<string,double[]>();
            var drive=new List<string>();
            var info=new StringBuilder();
            foreach(var kv in db.Devices.Where(p=>p.Value.Kind=="AD9910")) {
                var a=kv.Value.Get("arguments");
                string sw=a.Get("sw_device").Text;
                if(!switches.Add(sw)||Database.Number(a.Get("chip_select").Text)<4)
                    throw new InvalidDataException("Check RF switch or AD9910 chip select: "+kv.Key);
                gates.Add(bind(sw,"TTLOut"));
            }
            foreach(var kv in db.Devices.Where(p=>p.Value.Kind=="TTLOut" && all.UsedBy(p.Key)==""))
                if(!kv.Key.StartsWith("led",StringComparison.Ordinal)||all.Channels.Any(b=>b.Device==kv.Key))
                    gates.Add(bind(kv.Key,"TTLOut"));
            foreach(var kv in db.Devices.Where(p=>p.Value.Kind=="Zotino")){
                var a=kv.Value.Get("arguments");
                foreach(string k in new[]{"ldac_device","clr_device"})bind(a.Get(k).Text,"TTLOut");
                dac.Add(kv.Key,new double[32]);
            }
            if(!zero)foreach(var item in values.OrderBy(p=>p.Key)){
                var b=all.Channels.SingleOrDefault(x=>x.Hardware==item.Key);
                Burst v=item.Value;
                if(b==null||v==null||b.Device!=v.Device||v.Kind!=all.Devices[b.Device].Kind)
                    throw new InvalidDataException("Stale mapping: "+item.Key);
                info.Append(b.Hardware+"   ");
                bool on=v.WidthNs>0;
                switch(v.Kind){
                    case "TTLOut":
                        if(all.UsedBy(b.Device)!="")throw new InvalidDataException("Reserved TTL.");
                        if(on)drive.Add(bind(b.Device,"TTLOut"));
                        info.AppendLine(on?"HIGH":"LOW");break;
                    case "AD9910":
                        if(on){
                            v.Validate();b.CheckBurst(v);
                            if(v.MHz>=500)throw new InvalidDataException("DDS frequency must be below 500 MHz.");
                            rf.Add(Tuple.Create(bind(b.Device,"AD9910"),v));
                            drive.Add(bind(db.Devices[b.Device].Get("arguments").Get("sw_device").Text,"TTLOut"));
                            info.AppendLine(F(v.MHz)+" MHz, RF Amplitude "+F(v.Amplitude)+", "+F(v.Degrees)+" deg, "+F(v.Attenuation(b))+" dB");
                        } else info.AppendLine("RF OFF");
                        break;
                    case "Zotino":
                        if(b.Port<0||b.Port>=32||v.Volts< -10m||v.Volts>9.9997m)throw new InvalidDataException("Invalid DAC value.");
                        dac[b.Device][b.Port]=(double)v.Volts;
                        info.AppendLine(F((double)v.Volts)+" V");break;
                    default:throw new InvalidDataException("Inputs cannot be driven.");
                }
            }
            Summary=info.ToString();
            emit("self.core.reset()");
            foreach(string output in gates){emit(output+".off()");emit("delay(1*us)");}
            foreach(var kv in db.Devices.Where(p=>p.Value.Kind=="CPLD")){
                var a=kv.Value.Get("arguments");
                if(a.Get("proto_rev").Text!="8")throw new InvalidDataException("Live override supports Urukul ProtoRev 8 only: "+kv.Key);
                bind(a.Get("io_update_device").Text,"TTLOut");
                string ctrl=bind(kv.Key,"CPLD");
                emit("self.core.break_realtime()");
                emit(ctrl+".init()");
                emit(ctrl+".cfg_switches(0)");
                emit(ctrl+".set_all_att_mu(0)");
            }
            foreach(var kv in dac){
                string z=bind(kv.Key,"Zotino");
                emit("self.core.break_realtime()");emit(z+".init()");emit("delay(5*ms)");
                emit(z+".set_dac([0.0]*32)");emit("delay(1*ms)");
            }
            foreach(var pair in rf){
                var v=pair.Item2;string d=pair.Item1;
                emit("self.core.break_realtime()");
                emit(d+".init()");emit(d+".set_att("+F(v.Attenuation(all.Dds(v.Device)))+"*dB)");
                emit(d+".set("+F(v.MHz)+"*MHz, amplitude="+F(v.Amplitude)+", phase="+F((v.Degrees+360)%360/360)+")");
            }
            if(!zero){
                emit("self.core.break_realtime()");emit("delay(10*ms)");
                var active=dac.Where(p=>p.Value.Any(x=>x!=0)).ToArray();
                foreach(var kv in active) {
                    emit(bind(kv.Key,"Zotino")+".set_dac(["+String.Join(",",kv.Value.Select(F))+"])");
                    emit("delay(100*us)");
                }
                // Debug output: stagger edges across large sets to avoid exhausting RTIO lanes.
                foreach(string output in drive){emit(output+".on()");emit("delay_mu(8)");}
                if(!Hold){
                    emit("delay("+ms+"*ms)");
                    foreach(string output in drive){emit(output+".off()");emit("delay_mu(8)");}
                    foreach(var kv in active) {
                        emit("delay(100*us)");emit(bind(kv.Key,"Zotino")+".set_dac([0.0]*32)");
                    }
                    foreach(var pair in rf){
                        emit("delay(10*us)");
                        emit(pair.Item1+".set_att(31.5*dB)");
                        emit(pair.Item1+".set("+F(pair.Item2.MHz)+"*MHz, amplitude=0.0)");
                    }
                }
            }
            emit("self.core.wait_until_mu(now_mu())");
            if(resident)FastSession.Render(all,bind,gates,dac.Keys,lines,code);
            lines.AppendLine("\n    def analyze(self):\n        print('"+Done+"')\n\n    @kernel\n    def run(self):");
            Program=lines.ToString()+code;
        }
    }

    internal static class ArtiqRunner {
        internal static readonly string bin=Environment.GetEnvironmentVariable("CICERO_ARTIQ_BIN")??@"C:\msys64\clang64\bin";
        internal static void Probe(string host) {
            Execute(null,host);
        }
        internal static void Send(OverridePlan plan) {
            Execute(plan,plan.Host);
        }
        static void Execute(OverridePlan plan,string host) {
            bool probe=plan==null;
            string exe=Path.Combine(bin,probe?"artiq_coremgmt.exe":"artiq_run.exe");
            if(!File.Exists(exe))throw new FileNotFoundException("Set CICERO_ARTIQ_BIN to the ARTIQ bin folder. Missing "+exe);
            string dir=Path.Combine(Path.GetTempPath(),"CiceroOverride-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                if(!probe){
                    File.WriteAllText(Path.Combine(dir,"device_db.py"),plan.DatabaseText,new UTF8Encoding(false));
                    File.WriteAllText(Path.Combine(dir,"override.py"),plan.Program,new UTF8Encoding(false));
                }
                using(var p=new Process()) {
                    p.StartInfo=new ProcessStartInfo(exe,probe?"-D "+host+" log":"override.py"){
                        UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=dir,
                        RedirectStandardError=true,RedirectStandardOutput=true};
                    p.StartInfo.EnvironmentVariables["PATH"]=bin+";"+Environment.GetEnvironmentVariable("PATH");
                    p.StartInfo.EnvironmentVariables["PYTHONUTF8"]="1";
                    p.Start();
                    var stdout=p.StandardOutput.ReadToEndAsync();
                    var stderr=p.StandardError.ReadToEndAsync();
                    if(!p.WaitForExit(probe?12000:60000)){
                        try {p.Kill();} catch(InvalidOperationException){}
                        throw new TimeoutException("ARTIQ timed out. Check the Core and network.");
                    }
                    string output=stdout.Result,err=stderr.Result;
                    if(p.ExitCode!=0||(!probe&&!output.Contains(OverridePlan.Done))){
                        string details=(err+(probe?"":"\n"+output)).Trim();
                        throw new IOException("ARTIQ command failed. "+details.Substring(Math.Max(0,details.Length-1400)));
                    }
                }
            } finally {
                try {Directory.Delete(dir,true);} catch(IOException){} catch(UnauthorizedAccessException){}
            }
        }
    }
}
