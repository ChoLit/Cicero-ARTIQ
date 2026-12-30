using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;

namespace WordGenerator.Artiq
{
    // Static data only. The input is never imported as a Python module.
    internal sealed class Value
    {
        public string Literal;
        public Dictionary<string,Value> Fields;
        public List<Value> Items;
        public static Value Map() { return new Value { Fields=new Dictionary<string,Value>() }; }
        public static Value String(string s) { return new Value { Literal=Quote(s) }; }
        public static string Quote(string s) {
            return "\""+s.Replace("\\","\\\\").Replace("\"","\\\"").Replace("\n","\\n")
                .Replace("\r","\\r").Replace("\t","\\t").Replace("\0","\\x00")+"\"";
        }
        public Value Get(string key) {
            Value item;
            return Fields!=null && Fields.TryGetValue(key,out item) ? item : new Value();
        }
        public string Text {
            get {
                if(Literal==null) return "";
                if(!Literal.StartsWith("\"") || !Literal.EndsWith("\"")) return Literal;
                return Regex.Unescape(Literal.Substring(1,Literal.Length-2));
            }
        }
        public string DisplayKind {get {return Kind=="AD9910"?"DDS":Kind;}}
        public string Kind { get { return Get("class").Text.Length>0 ? Get("class").Text :
            Fields==null ? "Alias" : Get("type").Text; } }
        public string Format(int indent=0) {
            if(Fields==null) return Items==null ? Literal : "["+string.Join(", ", Items.Select(v=>v.Format(indent)))+"]";
            if(Fields.Count==0) return "{}";
            var margin=new string(' ',indent);
            return "{\n"+string.Join(",\n",Fields.Select(kv=>margin+"    "+Quote(kv.Key)+": "+kv.Value.Format(indent+4)))+",\n"+margin+"}";
        }
    }

    internal sealed class StaticReader
    {
        readonly string source;
        int pos;
        bool hasHost;
        static readonly Regex scalar=new Regex(@"\G(?:-?0[xX][0-9a-fA-F]+|-?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?|None|True|False)");
        public StaticReader(string text) { source=text; }
        Exception Error(string why) {
            return new InvalidDataException("Line "+(1+source.Take(pos).Count(c=>c=='\n'))+" — "+why);
        }
        void Skip() {
            while(pos<source.Length) {
                if(Char.IsWhiteSpace(source[pos])) { pos++; continue; }
                if(source[pos]!='#') break;
                while(pos<source.Length && source[pos]!='\n') pos++;
            }
        }
        bool Take(string token) {
            Skip();
            if(String.CompareOrdinal(source,pos,token,0,token.Length)!=0) return false;
            pos+=token.Length;
            return true;
        }
        void Need(string token) { if(!Take(token)) throw Error("Expected "+token); }
        string Str() {
            Skip();
            if(pos>=source.Length || (source[pos]!='\'' && source[pos]!='"')) throw Error("Expected a quoted string.");
            char quote=source[pos++];
            var text=new StringBuilder();
            while(pos<source.Length) {
                char c=source[pos++];
                if(c==quote) return text.ToString();
                if(c=='\n'||c=='\r'||c==0) throw Error("Invalid string.");
                if(c=='\\') {
                    if(pos>=source.Length) break;
                    c=source[pos++];
                    if(c=='n') c='\n';
                    else if(c=='t') c='\t';
                    else if(c=='r') c='\r';
                    else if(c=='x'||c=='u') {
                        int n=c=='x'?2:4;
                        c=(char)Convert.ToInt32(source.Substring(pos,n),16);
                        pos+=n;
                    }
                    else if(c!='\\' && c!='\'' && c!='"') throw Error("Unsupported string escape.");
                }
                text.Append(c);
            }
            throw Error("Unterminated string.");
        }
        Value Read(int depth=0) {
            if(depth>40) throw Error("Nesting limit exceeded.");
            if(Take("{")) {
                var map=Value.Map();
                while(!Take("}")) {
                    string name=Str();
                    Need(":");
                    if(map.Fields.ContainsKey(name)) throw Error("Duplicate key "+name);
                    map.Fields.Add(name,Read(depth+1));
                    if(!Take(",")) { Need("}"); break; }
                }
                return map;
            }
            if(Take("[")) {
                var list=new Value {Items=new List<Value>()};
                while(!Take("]")) {
                    list.Items.Add(Read(depth+1));
                    if(!Take(",")) { Need("]"); break; }
                }
                return list;
            }
            if(hasHost && Take("core_addr")) return new Value {Literal="core_addr"};
            if(pos<source.Length && (source[pos]=='\'' || source[pos]=='"')) {
                var s=Value.String(Str());
                if(Take("+")) {
                    if(!hasHost) throw Error("Missing core_addr.");
                    Need("core_addr");
                    s.Literal+=" + core_addr";
                }
                return s;
            }
            var match=scalar.Match(source,pos);
            if(!match.Success) throw Error("Only static ARTIQ data is supported.");
            if(Regex.IsMatch(match.Value,@"^-?0[0-9]+$")) throw Error("Use decimal without leading zeros, or 0x for hex.");
            pos+=match.Length;
            return new Value {Literal=match.Value};
        }
        public Value Single() {
            var value=Read();
            Skip();
            if(pos!=source.Length) throw Error("Unexpected expression.");
            return value;
        }
        public Database Parse() {
            var db=new Database();
            if(Take("core_addr")) {
                Need("=");
                db.Host=Str();
                hasHost=true;
            }
            Need("device_db"); Need("=");
            var entries=Read();
            if(entries.Fields==null) throw Error("Expected a device_db dictionary.");
            db.Devices=entries.Fields;
            while(Take("device_db")) {
                Need("["); string key=Str(); Need("]"); Need("=");
                if(db.Devices.ContainsKey(key)) throw Error("Duplicate device "+key);
                db.Devices.Add(key,Read());
            }
            Skip();
            if(pos!=source.Length) throw Error("Unsupported code. Import a static device_db.py.");
            foreach(string line in source.Split('\n')) {
                if(!line.StartsWith(Database.Tag,StringComparison.Ordinal)) continue;
                var fields=line.Substring(Database.Tag.Length).TrimEnd('\r').Split('|');
                if(fields.Length!=5&&fields.Length!=7&&(fields.Length!=8||fields[7]!="Tracking")) throw Error("Invalid Cicero channel metadata.");
                db.Channels.Add(new Binding {
                    Id=Int32.Parse(fields[0],CultureInfo.InvariantCulture), Name=Uri.UnescapeDataString(fields[1]),
                    Description=Uri.UnescapeDataString(fields[2]), Device=Uri.UnescapeDataString(fields[3]),
                    Port=Int32.Parse(fields[4],CultureInfo.InvariantCulture),
                    Tracking=fields.Length==8,
                    AttDb=fields.Length>=7?double.Parse(fields[5],NumberStyles.Float,CultureInfo.InvariantCulture):20,
                    MaxAmplitude=fields.Length>=7?double.Parse(fields[6],NumberStyles.Float,CultureInfo.InvariantCulture):1
                });
            }
            db.Validate();
            return db;
        }
    }

    internal sealed class Binding
    {
        public int Id;
        public string Name,Description,Device;
        public int Port=-1;
        internal bool Tracking;
        internal double AttDb=20,MaxAmplitude=1;
        internal string AttText {get{return AttDb.ToString("0.0",CultureInfo.InvariantCulture);}}
        internal void CheckLevel(double level){
            if(!(level>=0&&level<=MaxAmplitude))throw new InvalidDataException(Device+": RF Amplitude must be 0 to "+MaxAmplitude+". Check Maximum Amplitude in Logical Channels.");
        }
        internal void CheckBurst(Burst b){
            if(b.Samples==null)CheckLevel(b.Amplitude);
            else CheckWords(b.Samples);
            if(b.OpticalCurve!=null)new PowerCurve(b.OpticalCurve,Device,b.MHz,AttDb);
        }
        internal void CheckWords(IEnumerable<int> words){
            int limit=(int)Math.Round(16383*MaxAmplitude);
            if(words.Any(w=>((w>>2)&16383)>limit))throw new InvalidDataException(Device+": RAM exceeds Maximum Amplitude "+MaxAmplitude+".");
        }
        public string Hardware { get { return Device+(Port<0?"":" / DAC "+Port); } }
    }

    internal sealed class Database
    {
        public const string Tag="# CiceroChannel.v1 ";
        public string Host;
        public Dictionary<string,Value> Devices=new Dictionary<string,Value>();
        public List<Binding> Channels=new List<Binding>();
        internal Binding Dds(string device){
            var binding=Channels.SingleOrDefault(c=>c.Device==device&&c.Port<0);
            if(binding==null||Devices[device].Kind!="AD9910")throw new InvalidDataException("Select DDS in Logical Channels: "+device);
            return binding;
        }
        public static Database Load(string file) {
            if(new FileInfo(file).Length>4194304) throw new InvalidDataException("Device file exceeds 4 MB.");
            return new StaticReader(File.ReadAllText(file,new UTF8Encoding(false,true))).Parse();
        }
        public string Render() {
            var s=new StringBuilder();
            s.AppendLine("# ARTIQ device database");
            if(Host!=null) s.AppendLine("core_addr = "+Value.Quote(Host));
            var baseMap=Value.Map();
            foreach(var kv in Devices)
                if(kv.Key=="core" || kv.Value.Get("type").Text!="local" || kv.Value.Get("arguments").Get("address").Literal!=null ||
                   kv.Value.Kind=="CoreDMA" || kv.Value.Kind=="CoreCache") baseMap.Fields.Add(kv.Key,kv.Value);
            s.AppendLine("device_db = "+baseMap.Format());
            foreach(var kv in Devices)
                if(!baseMap.Fields.ContainsKey(kv.Key)) s.AppendLine("\ndevice_db["+Value.Quote(kv.Key)+"] = "+kv.Value.Format());
            foreach(var c in Channels) s.AppendLine(Tag+c.Id+"|"+Uri.EscapeDataString(c.Name)+"|"+
                Uri.EscapeDataString(c.Description)+"|"+Uri.EscapeDataString(c.Device)+"|"+c.Port+
                (!c.Tracking&&c.AttDb==20&&c.MaxAmplitude==1?"":"|"+c.AttDb.ToString("R",CultureInfo.InvariantCulture)+"|"+c.MaxAmplitude.ToString("R",CultureInfo.InvariantCulture))+(c.Tracking?"|Tracking":""));
            return s.ToString();
        }
        public Database Copy() { return new StaticReader(Render()).Parse(); }
        public void Export(string path) {
            Validate();
            var text=Render();
            new StaticReader(text).Parse();
            using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
            using(var writer=new StreamWriter(stream,new UTF8Encoding(false))) writer.Write(text);
        }
        public static int Number(string s) {
            int n;
            if(s.StartsWith("0x",StringComparison.OrdinalIgnoreCase))
                return Int32.TryParse(s.Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out n)?n:-1;
            return Int32.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out n)?n:-1;
        }
        public string UsedBy(string key) {
            return string.Join(", ", Devices.Where(p=>p.Value.Get("arguments").Fields!=null &&
                p.Value.Get("arguments").Fields.Any(f=>f.Key.EndsWith("_device") && f.Value.Text==key))
                .Select(p=>p.Key));
        }
        public IEnumerable<Binding> Endpoints() {
            foreach(var kv in Devices) {
                string type=kv.Value.Kind;
                if(type=="Zotino") {
                    for(int i=0;i<32;i++) yield return new Binding {Device=kv.Key,Port=i};
                } else if(((type=="TTLOut" || type=="TTLInOut") && UsedBy(kv.Key)=="") || type=="AD9910")
                    yield return new Binding {Device=kv.Key};
            }
        }
        public void Validate() {
            var rtio=new HashSet<int>();
            var dds=new HashSet<string>();
            foreach(var kv in Devices) {
                var device=kv.Value;
                var args=device.Get("arguments");
                if(String.IsNullOrWhiteSpace(kv.Key)) throw new InvalidDataException("Missing device name.");
                if(device.Fields==null) {
                    if(!Devices.ContainsKey(device.Text) || device.Text==kv.Key)
                        throw new InvalidDataException("Invalid alias "+kv.Key);
                    continue;
                }
                if(String.IsNullOrEmpty(device.Get("type").Text) ||
                   (device.Get("type").Text=="local" && (device.Get("class").Text=="" || device.Get("module").Text=="")))
                    throw new InvalidDataException("Missing type, module or class for "+kv.Key);
                if(device.Kind=="Core") {
                    if(kv.Key!="core") throw new InvalidDataException("Name the ARTIQ core device 'core'.");
                    double period;
                    if(!Double.TryParse(args.Get("ref_period").Literal,NumberStyles.Float,CultureInfo.InvariantCulture,out period)
                       || !(period>0) || Double.IsInfinity(period)) throw new InvalidDataException("Invalid core reference period.");
                }
                if(args.Get("channel").Literal!=null || device.Kind=="TTLOut" || device.Kind=="TTLInOut" || device.Kind=="SPIMaster") {
                    int n=Number(args.Get("channel").Literal??"");
                    if(n<0 || n>0xffffff || !rtio.Add(n)) throw new InvalidDataException("Invalid or duplicate RTIO channel at "+kv.Key);
                }
                if(args.Fields!=null) foreach(var field in args.Fields) {
                    if(!field.Key.EndsWith("_device") || field.Value.Literal=="None") continue;
                    if(!Devices.ContainsKey(field.Value.Text) || field.Value.Text==kv.Key)
                        throw new InvalidDataException(kv.Key+" refers to missing or invalid device "+field.Value.Text);
                }
                if(device.Kind=="CPLD" && (args.Get("spi_device").Text=="" ||
                    Devices[args.Get("spi_device").Text].Kind!="SPIMaster"))
                    throw new InvalidDataException("Check SPI device for "+kv.Key);
                if(device.Kind=="Zotino" && (!Devices.ContainsKey(args.Get("spi_device").Text) ||
                    Devices[args.Get("spi_device").Text].Kind!="SPIMaster"))
                    throw new InvalidDataException("Check SPI device for "+kv.Key);
                if(device.Kind=="AD9910") {
                    int chip=Number(args.Get("chip_select").Literal??"");
                    string bus=args.Get("cpld_device").Text;
                    if(chip<0 || chip>7 || !Devices.ContainsKey(bus) || Devices[bus].Kind!="CPLD" ||
                       !dds.Add(bus+"/"+chip)) throw new InvalidDataException("Check CPLD and chip select for "+kv.Key);
                }
            }
            var ids=new HashSet<int>();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ports=new HashSet<string>();
            var allowed=new HashSet<string>(Endpoints().Select(b=>b.Hardware));
            foreach(var c in Channels) {
                if(c.Tracking&&Devices[c.Device].Kind!="AD9910")throw new InvalidDataException("Tracking requires a DDS channel.");
                if(!(c.AttDb>=0&&c.AttDb<=31.5&&c.AttDb*2==Math.Truncate(c.AttDb*2)&&c.MaxAmplitude>=0&&c.MaxAmplitude<=1))
                    throw new InvalidDataException(c.Device+": use attenuation 0 to 31.5 dB in 0.5 dB steps and Maximum Amplitude 0 to 1.");
                if(c.Id<0 || !ids.Add(c.Id) || String.IsNullOrWhiteSpace(c.Name) || !names.Add(c.Name))
                    throw new InvalidDataException("Logical IDs and names must be unique.");
                if(!Devices.ContainsKey(c.Device) || !allowed.Contains(c.Hardware) || !ports.Add(c.Hardware))
                    throw new InvalidDataException("Missing or duplicate hardware channel: "+c.Hardware);
            }
        }
    }
}
