using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using System.Xml.Serialization;

namespace WordGenerator.Artiq
{
    // Host-side preview of RobustPulse (theta = pi) and SeqTransfer, in playback order.
    public class RamanGroup
    {
        public string Name="Raman Pi", Pulse="Normal";
        public string Trigger="ttl0", Eom="urukul0_ch0", Aom="urukul0_ch2";
        public double PiUs=1.5, AxisDegrees=0, GapNs=1500, RiseANs=40, RiseENs=100;
        public double FreqEMHz=20, FreqAMHz=80, AmpE=0.8, AmpA=0.75, AttDb=3;
        public double Tau1Us=2, Tau2Us=2, Delta1MHz=0, Delta2MHz=5;
        public int DelayMu=2000;
        public string OpticalCurve;
        public bool Transfer { get {return Pulse=="SeqTransfer";} }
        public RamanGroup Copy() { return (RamanGroup)MemberwiseClone(); }
        public override string ToString() { return Name; }

        internal static readonly string[] Types={"Normal","BB1","SCROFULOUS","Knill","SeqTransfer"};
        internal static void Save(string path,List<RamanGroup> groups) {
            foreach(var group in groups) group.Build();
            using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                new XmlSerializer(typeof(List<RamanGroup>)).Serialize(f,groups);
        }
        internal static List<RamanGroup> Load(string path) {
            using(var reader=XmlReader.Create(path,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,
                XmlResolver=null, MaxCharactersInDocument=1000000 })) {
                var list=(List<RamanGroup>)new XmlSerializer(typeof(List<RamanGroup>)).Deserialize(reader);
                if(list.Count==0 || list.Any(g=>g==null || String.IsNullOrWhiteSpace(g.Name)) ||
                   list.Select(g=>g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=list.Count)
                    throw new InvalidDataException("Each group needs a unique name.");
                foreach(var group in list) group.Build();
                return list;
            }
        }
        static void Range(double n,double lo,double hi,string name) {
            if(!(n>=lo && n<=hi)) throw new InvalidDataException("Check "+name+" ("+lo+" to "+hi+").");
        }
        internal RamanProfile Build() {
            if(!Types.Contains(Pulse)) throw new InvalidDataException("Unknown pulse.");
            Range(PiUs,0.004,10000,"t_pi"); Range(GapNs,0,1000000,"gap");
            Range(RiseANs,-1,1000000,"AOM rise"); Range(RiseENs,0,1000000,"EOM rise");
            Range(AmpA,0,1,"AOM amplitude"); Range(AmpE,0,1,"EOM amplitude");
            Range(AttDb,0,31.5,"AOM attenuation"); Range(AxisDegrees,-360,360,"axis");
            Range(FreqEMHz,0,500,"EOM frequency"); Range(FreqAMHz,0,500,"AOM frequency");
            Range(DelayMu,0,1000000000,"trigger delay");
            Range(Tau1Us,0.004,10000,"tau 1"); Range(Tau2Us,0.004,10000,"tau 2");
            Range(Delta1MHz,-500,500,"df 1"); Range(Delta2MHz,-500,500,"df 2");
            if(String.IsNullOrWhiteSpace(Trigger)||String.IsNullOrWhiteSpace(Eom)||String.IsNullOrWhiteSpace(Aom)||Eom==Aom)
                throw new InvalidDataException("Use one trigger and two distinct DDS channels.");
            double phi=AxisDegrees/360.0;
            double[] levels, times;
            if(Transfer) {
                levels=new[]{FreqEMHz+Delta1MHz,FreqEMHz+Delta2MHz};
                foreach(double n in levels) Range(n,0,500,"EOM frequency + offset");
                times=new[]{Tau1Us*1e-6,Tau2Us*1e-6};
            } else {
                double bb=Math.Acos(-0.25)/(2*Math.PI);
                if(Pulse=="BB1") levels=new[]{phi+bb,phi+3*bb,phi+bb,phi};
                else if(Pulse=="Knill") levels=new[]{phi+1.0/12,phi,phi+0.25,phi,phi+1.0/12};
                else if(Pulse=="SCROFULOUS") levels=new[]{1.0/6,5.0/6,1.0/6};
                else levels=new[]{phi};
                times=Enumerable.Repeat(PiUs*1e-6,levels.Length).ToArray();
                if(Pulse=="BB1") times[1]*=2;
            }
            // get_profile: a trailing EOM transition back to the first value is included.
            const double tick=4e-9;
            double gap=GapNs*1e-9,rise=RiseENs*1e-9;
            double total=times.Sum()+(gap+rise)*times.Length;
            int step=Math.Max(1,(int)Math.Ceiling(Math.Round(total/tick)/256));
            if(step>65535) throw new InvalidDataException("AD9910 RAM step exceeds 65535.");
            double dt=tick*step;
            int ng=(int)Math.Ceiling(gap/dt), nr=(int)Math.Ceiling(rise/dt);
            var p=new RamanProfile {Step=step};
            double fraction=RiseANs*1e-9/times.Min();
            for(int i=0;i<times.Length;i++) {
                int n=Math.Max(1,(int)Math.Round(times[i]/tick/step));
                int edge=fraction<=0?0:Math.Max(1,(int)Math.Round(fraction*n));
                if(2*edge>n) throw new InvalidDataException("AOM ramps overlap. Shorten the rise time.");
                double next=levels[(i+1)%times.Length];
                p.Segments.Add(new[]{(double)p.A.Count, (double)n, levels[i],times[i]*1e9});
                for(int j=0;j<n;j++) {
                    double amp=1;
                    if(fraction<0) amp=Math.Exp(-0.5*Math.Pow((j-0.5*n)/n*6,2));
                    else if(edge>0) amp=Math.Min(1,Math.Min(j,n-1-j)/(double)edge);
                    p.A.Add(amp*AmpA);
                    p.E.Add(levels[i]);
                }
                double end=nr>1?Erf((nr-1)*0.5*6/nr/Math.Sqrt(2)):1;
                for(int j=0;j<nr+ng;j++) {
                    double t=j>=nr || nr==1?1:0.5*(1+Erf((j-0.5*(nr-1))*6/nr/Math.Sqrt(2))/end);
                    p.A.Add(0);
                    p.E.Add(levels[i]+(next-levels[i])*t);
                }
            }
            p.A[p.A.Count-1]=0;
            if(OpticalCurve!=null){
                var curve=new PowerCurve(OpticalCurve,Aom,FreqAMHz,AttDb);
                for(int k=0;k<p.A.Count;k++)p.A[k]=curve.Asf(p.A[k]);
            }
            if(p.A.Count>1024) throw new InvalidDataException("AD9910 RAM capacity exceeded.");
            return p;
        }
        // The normalized erf ramp only uses |x| <= 3/sqrt(2).
        static double Erf(double x) {
            double term=x,sum=x;
            for(int k=1;k<=40;k++) {
                term*=-x*x/k;
                sum+=term/(2*k+1);
            }
            return sum*2/Math.Sqrt(Math.PI);
        }
    }

    internal sealed class RamanProfile
    {
        public int Step;
        public int DtNs { get {return Step*4;} }
        public readonly List<double> A=new List<double>(), E=new List<double>();
        public readonly List<double[]> Segments=new List<double[]>();
        public void Export(string path,RamanGroup g) {
            using(var f=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write))) {
                f.WriteLine("time_from_ram_ns,aom_asf,eom_asf,"+(g.Transfer?"eom_frequency_mhz":"eom_phase_turns")+
                    ",aom_carrier_mhz,eom_base_mhz,trigger_offset_mu");
                for(int i=0;i<A.Count;i++)
                    f.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1:R},{2:R},{3:R},{4:R},{5:R},{6}",
                        i*DtNs,A[i],g.AmpE,E[i],g.FreqAMHz,g.FreqEMHz,g.DelayMu));
            }
        }
    }
}
