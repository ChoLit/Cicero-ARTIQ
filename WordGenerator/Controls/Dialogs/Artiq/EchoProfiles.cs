using System;
using System.IO;
using System.Linq;
using System.Text;

namespace WordGenerator.Artiq {
    public sealed partial class SingleQubitRb {
        public string Echo="";
        public string AmChannel, PmChannel;
        public double AmMHz=80, PmMHz=27, PmLevel=0.12;
        internal bool Paired {get{return !String.IsNullOrEmpty(AmChannel)||!String.IsNullOrEmpty(PmChannel);}}
        internal string PmCurve;
        internal double PmDrive(Binding channel){
            return PmCurve==null?PmLevel:new PowerCurve(PmCurve,PmChannel,PmMHz,channel.AttDb).Asf(PmLevel);
        }
        internal void ValidatePair(Database db){
            if(!Paired)return;
            if(!IsEcho||GateStep||String.IsNullOrEmpty(AmChannel)||String.IsNullOrEmpty(PmChannel)||AmChannel==PmChannel)
                throw new InvalidDataException("Choose two different DD channels.");
            var ao=db.Dds(AmChannel);var eo=db.Dds(PmChannel);
            if(db.Devices[AmChannel].Get("arguments").Get("cpld_device").Text!=db.Devices[PmChannel].Get("arguments").Get("cpld_device").Text)
                throw new InvalidDataException("AM and PM must use the same Urukul.");
            if(ao.Tracking||eo.Tracking)throw new InvalidDataException("Select Continuous on both DDS channels to reuse DD phase profiles.");
            if(!(AmMHz>0&&AmMHz<500&&PmMHz>0&&PmMHz<500&&PmLevel>0))throw new InvalidDataException("Check AM/PM frequencies and PM amplitude.");
            eo.CheckLevel(PmDrive(eo));
            PythonExport.Require(db,"ttl4","TTLOut");
            if(db.UsedBy("ttl4")!="")throw new InvalidDataException("IO4 is reserved.");
        }
        internal void AppendPair(Database db,ShotPlan plan,long start,long duration){
            ValidatePair(db);
            if(plan.Dwell.Any(x=>x.On&&(x.Device==AmChannel||x.Device==PmChannel||x.Device=="ttl4")))
                throw new InvalidDataException("Disable active Dwell on DD outputs.");
            var trace=ForChannel(AmChannel,AmMHz,db.Dds(AmChannel));
            if(duration<RequiredNs(trace))throw new InvalidDataException("Increase DD step to "+RequiredNs(trace)+" ns.");
            plan.Paired=true;
            int eoLevel=(int)Math.Round(PmDrive(db.Dds(PmChannel))*16383)<<2;
            for(int j=PiOnly?1:0;j<trace.Codes.Count-(PiOnly?1:0);j++){
                long t=start+(PiOnly?0:Lead)+trace.CommandTime(j);
                int samples=j==0||j==trace.Codes.Count-1?16:32;
                var am=new int[44];var pm=new int[44];
                for(int k=0;k<samples;k++){
                    int word=trace.Words[trace.EchoIndex(j)+k];
                    am[k+8]=word&65532;
                    pm[k+8]=(word&unchecked((int)0xffff0000))|eoLevel;
                }
                plan.Group.Pulses.Add(new Burst{Device="ttl4",Kind="TTLOut",StartNs=t,WidthNs=1600});
                foreach(bool a in new[]{true,false}){
                    var words=a?am:pm;
                    plan.Group.Pulses.Add(new Burst{Device=a?AmChannel:PmChannel,Kind="AD9910",MHz=a?AmMHz:PmMHz,
                        Amplitude=words.Max(w=>(w>>2)&16383)/16383.0,StartNs=t,WidthNs=1600,Tick=16,Samples=words});
                }
            }
        }
        public int PiCount=256,SpacingNs=1000000,ReadoutSign=-1;
        internal bool IsEcho {get{return !String.IsNullOrEmpty(Echo);}}
        internal RbTrace BuildEcho(RbTrace halfPulse,RbTrace fullPulse){
            if(Complex||!Profiles||(Echo!="CPMG"&&Echo!="XY16"))
                throw new InvalidDataException("Unknown refocusing mode.");
            if(PiCount<1||PiCount>4096||(Echo=="XY16"&&PiCount%16!=0))
                throw new InvalidDataException("Use 1-4096 pi pulses, in multiples of 16 for XY16.");
            if(SpacingNs<1000000||SpacingNs%16!=0||SpacingNs>1000000000||ReadoutSign!=1&&ReadoutSign!=-1)
                throw new InvalidDataException("DD spacing must be 1000000-1000000000 ns on a 16 ns grid. Readout sign must be +1 or -1.");
            var t=new RbTrace{ProfileMode=true,EchoName=Echo,Spacing=SpacingNs};
            if((long)SpacingNs*PiCount+10000>1000000000000L)throw new InvalidDataException("DD exceeds the 1000 s step limit.");
            t.Words.Clear();
            // Two analysis profiles and four refocusing profiles. 6/7 replay 3/5.
            foreach(int phase in new[]{0,180,0,90,180,-90}){
                int samples=t.Words.Count<88?16:32;
                var pulse=samples==16?halfPulse:fullPulse;
                for(int j=-8;j<36;j++){
                    t.Words.Add(RbTrace.RotateWord(j>=0&&j<samples?pulse.Words[j+1]:0,phase));
                    t.Stages.Add(0);
                }
            }
            t.Codes.Add(0);
            int[] xy={2,3,2,3,3,2,3,2,4,5,4,5,5,4,5,4};
            for(int j=0;j<PiCount;j++){
                int code=Echo=="CPMG"?3:xy[j%16];
                if(t.Codes.Last()==code)code=code==3?6:7;
                t.Codes.Add(code);
            }
            t.Codes.Add(ReadoutSign<0?1:0);
            return t;
        }
    }
    internal sealed partial class RbTrace {
        internal string EchoName;
        internal int Spacing;
        internal bool IsEcho {get{return EchoName!=null;}}
        internal long Evolution {get{return (long)(Codes.Count-2)*Spacing;}}
        internal long CommandTime(int j){
            if(j==0)return 0;
            if(j==Codes.Count-1)return Evolution;
            return (2L*j-1)*Spacing/2-128;
        }
        internal int EchoIndex(int j){
            int p=Codes[j];
            return (p==6?3:p==7?5:p)*44+8;
        }
        internal string EchoCsv(){
            var s=new StringBuilder("index,role,command_ns,relative_center_ns,rotation_deg,width_ns,phase_deg,profile\n");
            for(int j=0;j<Codes.Count;j++){
                bool half=j==0||j==Codes.Count-1;
                s.AppendLine(String.Join(",",j,j==0?"prepare":half?"analyze":"refocus",
                    CommandTime(j),CommandTime(j)+(half?0:128),half?90:180,half?256:512,Phase(EchoIndex(j)),Codes[j]));
            }
            return s.ToString();
        }
        internal string PlaybackCode {get{return IsEcho?EchoPlayback:Playback;}}
        internal const string EchoPlayback=@"
    @kernel
    def play_profiles(self, packed: TList(TInt32)):
        start = now_mu()
        interval = int64(packed[1])
        # Reserve nominally 160 ms for host cancellation RPC and scheduling.
        for j in range(packed[0]):
            t = start
            if j == packed[0]-1:
                t = start + int64(j-1)*interval
            elif j > 0:
                t = start + int64(2*j-1)*(interval//2) - 128
            profile = (packed[2 + j//10] >> ((j%10)*3)) & 7
            # Absolute deadlines prevent phase drift from accumulating across gaps.
            while t - self.core.get_rtio_counter_mu() > 240000000:
                wake = self.core.get_rtio_counter_mu() + 80000000
                self.core.wait_until_mu(wake)
                if self.cancelled():
                    raise ValueError('DD cancelled')
            if t <= self.core.get_rtio_counter_mu():
                raise ValueError('DD missed deadline')
            at_mu(t)
            self.d0.on()
            self.rb.sw.on()
            self.card.set_profile(0, profile)
            at_mu(t+448)
            self.card.io_update.pulse_mu(8)
            at_mu(t+1600)
            self.rb.sw.off()
            self.d0.off()
        delay_mu(1000)
        self.card.set_profile(0, 7)
";
        internal const string EchoSetup=@"        for p in range(8):
            bank = p
            if p == 6:
                bank = 3
            if p == 7:
                bank = 5
            first = bank*44
            self.rb.set_profile_ram(start=first, end=first+43, step=4, profile=p, mode=RAM_MODE_RAMPUP)
        self.card.io_update.pulse_mu(8)
        self.rb.set(80.0*MHz";
    }
}
