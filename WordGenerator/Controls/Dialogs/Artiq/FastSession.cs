using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;

namespace WordGenerator.Artiq {
    // One synchronous host RPC waits on stdin. Its next invocation acknowledges the
    // previous RTIO transaction after wait_until_mu. No recompilation between edits.
    internal sealed class FastSession : IDisposable {
        internal readonly OverridePlan Snapshot;
        readonly Dictionary<string,Binding> mapped;
        readonly Database db;
        Process worker;
        Task<string> stderr;
        string directory;
        internal FastSession(Database hardware) {
            db=hardware.Copy();
            Snapshot=new OverridePlan(db,new Dictionary<string,Burst>(),1,true,true);
            mapped=db.Channels.Where(b=>db.Devices[b.Device].Kind!="TTLInOut").ToDictionary(b=>b.Hardware);
        }
        internal static void Render(Database db,Func<string,string,string> bind,HashSet<string> gates,
            IEnumerable<string> dacs,StringBuilder header,StringBuilder body) {
            var dispatch=new StringBuilder();
            var stop=new StringBuilder();
            foreach(string gate in gates)stop.AppendLine("                "+gate+".off()\n                delay_mu(16)");
            foreach(string dac in dacs)stop.AppendLine("                delay(200*us)\n                "+bind(dac,"Zotino")+".set_dac([0.0]*32)");
            foreach(var channel in db.Channels.OrderBy(x=>x.Id)) {
                string kind=db.Devices[channel.Device].Kind;
                if(kind=="TTLInOut")continue;
                string dev=bind(channel.Device,kind);
                dispatch.AppendLine("            elif index == "+channel.Id+":");
                if(kind=="TTLOut"){
                    if(!gates.Contains(dev))throw new InvalidDataException("Reserved line: "+channel.Device);
                    dispatch.AppendLine("                "+dev+".set_o(enabled != 0)");
                }else if(kind=="AD9910"){
                    string last="att"+channel.Id;
                    string initial=channel.AttText;
                    stop.AppendLine("                self.core.break_realtime()\n                "+dev+".set(10.0*MHz, amplitude=0.0)\n                "+last+" = "+initial+"\n                "+dev+".set_att((31.5 if index == -1 else "+last+")*dB)");
                    body.AppendLine("        self.core.break_realtime()\n        "+dev+".init()\n        "+last+" = "+initial+"\n        "+dev+".set_att("+last+"*dB)");
                    body.AppendLine("        "+dev+".set(10.0*MHz, amplitude=0.0)");
                    // When edits coalesce, apply increases in attenuation before raising
                    // drive, and decreases after programming the new drive.
                    dispatch.AppendLine("                if enabled == 0:\n                    "+dev+".sw.off()");
                    dispatch.AppendLine("                if att > "+last+":\n                    "+dev+".set_att(att*dB)");
                    dispatch.AppendLine("                if enabled != 0:\n                    "+dev+".set(freq*MHz, phase=phase, amplitude=amp)");
                    dispatch.AppendLine("                if att < "+last+":\n                    "+dev+".set_att(att*dB)");
                    dispatch.AppendLine("                "+last+" = att\n                if enabled != 0:\n                    "+dev+".sw.on()");
                }else if(kind=="Zotino"){
                    dispatch.AppendLine("                "+dev+".write_dac("+channel.Port+", amp)\n                delay(2*us)\n                "+dev+".load()");
                }else throw new InvalidDataException("Unsupported channel: "+channel.Device);
            }
            header.AppendLine(@"
    @rpc
    def next_change(self) -> TTuple([TInt32, TInt32, TFloat, TFloat, TFloat, TFloat]):
        import sys
        try:
            print('CICERO_READY', flush=True)
            parts = sys.stdin.readline().lstrip(chr(65279)).split()
            if len(parts) == 6:
                return (int(parts[0]), int(parts[1]), float(parts[2]), float(parts[3]), float(parts[4]), float(parts[5]))
        except (OSError, ValueError):
            pass
        return (-1, 0, 0., 0., 0., 31.5)");
            body.AppendLine(@"        while True:
            self.core.wait_until_mu(now_mu())
            index, enabled, freq, amp, phase, att = self.next_change()
            self.core.break_realtime()
            if index == -1 or index == -2:");
            body.Append(stop);
            body.AppendLine("                if index == -1:\n                    break");
            body.Append(dispatch);
            body.AppendLine("        self.core.wait_until_mu(now_mu())");
        }
        internal const string Clear="-2 0 0 0 0 0", Close="-1 0 0 0 0 0", Ping="-3 0 0 0 0 0";
        internal string Encode(string key,Burst value) {
            Binding b;
            if(!mapped.TryGetValue(key,out b))throw new InvalidDataException("Unmapped output: "+key);
            bool on=false;
            double freq=0,amp=0,phase=0,att=b.AttDb;
            if(value!=null){
                if(value.Device!=b.Device || value.Kind!=db.Devices[b.Device].Kind)
                    throw new InvalidDataException("Incorrect channel kind.");
                on=value.WidthNs>0;
                if(value.DDS)att=value.Attenuation(b);
                if(value.DDS && on) {
                    value.Validate();b.CheckBurst(value);
                    if(value.MHz>=500)throw new InvalidDataException("Use a frequency below 500 MHz.");
                    freq=value.MHz;amp=value.Amplitude;phase=((value.Degrees+360)%360)/360;
                }
                if(value.Kind=="Zotino"){
                    if(value.Volts< -10m||value.Volts>9.9997m)throw new InvalidDataException("DAC out of range.");
                    amp=(double)value.Volts;
                }
            }
            return String.Format(CultureInfo.InvariantCulture,"{0} {1} {2:R} {3:R} {4:R} {5:R}",b.Id,on?1:0,freq,amp,phase,att);
        }
        internal void Start() {
            string bin=ArtiqRunner.bin;
            string exe=Path.Combine(bin,"artiq_run.exe");
            if(!File.Exists(exe))throw new FileNotFoundException("Missing ARTIQ executable: "+exe);
            directory=Path.Combine(Path.GetTempPath(),"CiceroFast-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory,"device_db.py"),Snapshot.DatabaseText,new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(directory,"live.py"),Snapshot.Program,new UTF8Encoding(false));
            var start=new ProcessStartInfo(exe,"live.py"){UseShellExecute=false,CreateNoWindow=true,
                WorkingDirectory=directory,RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true};
            start.EnvironmentVariables["PATH"]=bin+";"+Environment.GetEnvironmentVariable("PATH");
            start.EnvironmentVariables["PYTHONUTF8"]="1";
            start.EnvironmentVariables["PYTHONUNBUFFERED"]="1";
            worker=Process.Start(start);
            stderr=worker.StandardError.ReadToEndAsync();
            WaitFor("CICERO_READY",45000);
        }
        void WaitFor(string token,int timeout){
            var clock=Stopwatch.StartNew();
            while(true) {
                var read=worker.StandardOutput.ReadLineAsync();
                if(!read.Wait(Math.Max(1,timeout-(int)clock.ElapsedMilliseconds)))
                    throw new TimeoutException("Core did not acknowledge the command.");
                if(read.Result==token)return;
                if(read.Result==null || clock.ElapsedMilliseconds>timeout) {
                    string err=stderr.Wait(1000)?stderr.Result:"";
                    throw new IOException("ARTIQ session ended. "+err.Substring(Math.Max(0,err.Length-900)));
                }
            }
        }
        internal void Send(string message) {
            worker.StandardInput.WriteLine(message);
            worker.StandardInput.Flush();
            WaitFor(message==Close?OverridePlan.Done:"CICERO_READY",5000);
        }
        public void Dispose(){
            if(worker!=null) {
                try{
                    worker.StandardInput.Close();
                    if(!worker.WaitForExit(2500))worker.Kill();
                }catch(InvalidOperationException){}catch(IOException){}
                worker.Dispose();worker=null;
            }
            if(directory!=null){
                try{Directory.Delete(directory,true);}catch(IOException){}catch(UnauthorizedAccessException){}
                directory=null;
            }
        }
    }
}
