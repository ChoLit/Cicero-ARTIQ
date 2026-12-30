using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SequenceData=DataStructures.SequenceData;
using System.Windows.Forms;
using System.Drawing;

namespace WordGenerator.Artiq {
    public sealed class StationSnapshot {
        public string Name;
        public byte[] Device;
        public List<ChannelGroup> Pulses=new List<ChannelGroup>();
        public Operation Legacy=new Operation();
        public List<string> Curves=new List<string>();
        public List<byte[]> Csv=new List<byte[]>();
    }
    public sealed class ArtiqSettings {
        public string Active;
        public List<StationSnapshot> Profiles=new List<StationSnapshot>();
        public byte[] Sequence;
        public List<string> Names=new List<string>();
        const long Magic=0x3154455351545241L;
        static ArtiqSettings current=new ArtiqSettings();
        internal static StationSnapshot Library {
            get{
                var name=Stations.Active;
                var p=current.Profiles.FirstOrDefault(x=>x.Name==name);
                if(p==null){p=new StationSnapshot{Name=name};current.Profiles.Add(p);}
                return p;
            }
        }
        internal static byte[] Encode(SequenceData seq,out ArtiqSettings data){
            data=new ArtiqSettings{Active=Stations.Active};
            foreach(var name in Stations.Names()){
                var file=Stations.FileFor(name);
                var p=current.Profiles.FirstOrDefault(x=>x.Name==name)??new StationSnapshot{Name=name};
                var item=new StationSnapshot{Name=name,Pulses=p.Pulses,Legacy=p.Legacy};
                if(File.Exists(file)){
                    item.Device=File.ReadAllBytes(file);
                    if(new FileInfo(file).Length>4194304)throw new IOException("Device file exceeds 4 MB.");
                    foreach(var path in Directory.GetFiles(Path.GetDirectoryName(file),"*.power.csv")){
                        if(!path.StartsWith(file+".",StringComparison.OrdinalIgnoreCase))continue;
                        string key=path.Substring(file.Length+1,path.Length-file.Length-1-".power.csv".Length);
                        if(!ValidKey(key))continue;
                        item.Curves.Add(key);item.Csv.Add(File.ReadAllBytes(path));
                    }
                }
                data.Profiles.Add(item);
            }
            using(var payload=new MemoryStream()){
                SequenceBook.Write(payload,seq);
                if(payload.Length>0){data.Sequence=payload.ToArray();data.Names=seq.TimeSteps.Select(t=>t.StepName??"").ToList();}
            }
            using(var result=new MemoryStream()){
                new System.Xml.Serialization.XmlSerializer(typeof(ArtiqSettings)).Serialize(result,data);
                if(result.Length>128000000)throw new IOException("ARTIQ settings exceed 128 MB.");
                var writer=new BinaryWriter(result);writer.Write(result.Length);writer.Write(Magic);writer.Flush();
                return result.ToArray();
            }
        }
        static bool ValidKey(string key){return !String.IsNullOrEmpty(key)&&key.Length<=200&&key.All(c=>Char.IsLetterOrDigit(c)||c=='_');}
        internal static ArtiqSettings Read(Stream input){
            if(input.Length<16)return null;
            input.Position=input.Length-16;
            var reader=new BinaryReader(input);
            var n=reader.ReadInt64();
            if(reader.ReadInt64()!=Magic)return null;
            if(n<=0||n>128000000||n>input.Length-16)throw new IOException("Invalid ARTIQ settings length.");
            input.Position=input.Length-16-n;
            using(var xml=System.Xml.XmlReader.Create(new MemoryStream(reader.ReadBytes((int)n)),new System.Xml.XmlReaderSettings{DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=128000000})){
                return (ArtiqSettings)new System.Xml.Serialization.XmlSerializer(typeof(ArtiqSettings)).Deserialize(xml);
            }
        }
        internal static void Activate(ArtiqSettings data){
            if(NiWorker.Active||NiWorker.HasSession||NiWorker.PendingStep!=null||NiWorker.Overrides())throw new IOException("Release ARTIQ outputs and overrides before loading settings.");
            var previous=Stations.Workspace;
            try{
                if(data==null){Stations.Workspace=null;}
                else{
                    if(data.Profiles.Count==0||!data.Profiles.Any(p=>p.Name==data.Active)||data.Profiles.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.Profiles.Count)
                        throw new IOException("Invalid ARTIQ station list.");
                    Stations.Workspace=Path.Combine(Path.GetTempPath(),"CiceroSettings-"+Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(Path.Combine(Stations.Workspace,"Profiles"));
                    foreach(var p in data.Profiles){
                        var file=Stations.FileFor(p.Name);
                        if(p.Curves.Count!=p.Csv.Count||p.Curves.Any(k=>!ValidKey(k)))throw new IOException("Invalid AO calibration list.");
                        if(p.Device==null){if(p.Name!=Stations.Default)throw new IOException("Missing device file.");continue;}
                        if(p.Device.Length>4194304)throw new IOException("Device file exceeds 4 MB.");
                        File.WriteAllBytes(file,p.Device);
                        Database.Load(file);
                        for(int i=0;i<p.Curves.Count;i++)File.WriteAllBytes(file+"."+p.Curves[i]+".power.csv",p.Csv[i]);
                    }
                    if(data.Active!=Stations.Default)Stations.Activate(data.Active);
                }
                current=data??new ArtiqSettings();
                NiWorker.Allowed=null;
            }catch{Stations.Workspace=previous;throw;}
        }
        internal static void Saved(ArtiqSettings saved){
            current.Sequence=saved.Sequence;
            current.Names=saved.Names;
        }
        internal static void Restore(SequenceData seq){
            if(current.Sequence==null)throw new IOException("No ARTIQ sequence in this settings file.");
            if(!current.Names.SequenceEqual(seq.TimeSteps.Select(t=>t.StepName??"")))throw new IOException("Open the matching Cicero sequence first. Timestep names and order must match.");
            SequenceBook.Restore(seq,current.Sequence);
            NiWorker.Allowed=null;
        }
    }
    internal static class Stations {
        internal const string Default="Default";
        internal static string Workspace;
        internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Cicero","ARTIQ");
        static string Marker { get {return Path.Combine(Workspace??Root,"active.txt");} }
        static string Folder { get {return Path.Combine(Workspace??Root,"Profiles");} }
        internal static string FileFor(string name) {
            if(name==Default) return Path.Combine(Workspace??Root,"device_db.py");
            if(String.IsNullOrWhiteSpace(name)||name.Length>64||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
                name.Trim(' ','.')!=name || name.Equals(Default,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a unique station name without path characters, leading or trailing dots.");
            return Path.Combine(Folder,name+".py");
        }
        internal static IEnumerable<string> Names() {
            yield return Default;
            if(Directory.Exists(Folder)) foreach(string f in Directory.GetFiles(Folder,"*.py").OrderBy(p=>p))
                yield return Path.GetFileNameWithoutExtension(f);
        }
        internal static string Active {
            get {
                if(File.Exists(Marker)) {
                    var n=File.ReadAllText(Marker).Trim();
                    if(Names().Contains(n)) return n;
                }
                return Default;
            }
        }
        internal static void Activate(string name) {
            if(!File.Exists(FileFor(name))) throw new IOException("Save the station first.");
            var tmp=Marker+"."+Guid.NewGuid().ToString("N");
            try {
                File.WriteAllText(tmp,name);
                if(File.Exists(Marker)) File.Replace(tmp,Marker,null);else File.Move(tmp,Marker);
            } finally {if(File.Exists(tmp)) File.Delete(tmp);}
        }
        internal static string Host(Database db) {
            if(db==null||!db.Devices.ContainsKey("core")) return "";
            var host=db.Devices["core"].Get("arguments").Get("host");
            return host.Literal=="core_addr"?db.Host:host.Text;
        }
        internal static string Caption(string name,Database db) {return name+"   ["+Host(db)+"]";}
    }

    internal sealed partial class HardwareManager {
        readonly ComboBox stations=Choices();
        string station=Stations.Active;
        bool draft;
        sealed class StationChoice {
            internal string Key,Title;
            public override string ToString(){return Title;}
        }
        void ListStations() {
            stations.Items.Clear();
            foreach(var n in Stations.Names().Concat(new[]{station}).Distinct()) {
                string title=n;
                try {
                    if(n==station) title=Stations.Caption(n,data);
                    else if(File.Exists(Stations.FileFor(n))) title=Stations.Caption(n,Database.Load(Stations.FileFor(n)));
                } catch(Exception){title+=" [check file]";}
                int i=stations.Items.Add(new StationChoice{Key=n,Title=title});
                if(n==station) stations.SelectedIndex=i;
            }
        }
        void StationBar() {
            var bar=new FlowLayoutPanel {Dock=DockStyle.Top,Height=36,WrapContents=false,AutoScroll=true};
            stations.Width=245;stations.DropDownWidth=450;
            bar.Controls.Add(LabelFor("Station"));
            bar.Controls.Add(stations);
            stations.SelectionChangeCommitted+=delegate {
                string n=((StationChoice)stations.SelectedItem).Key;
                try {
                    if(n==station || !Discard()) return;
                    var f=Stations.FileFor(n);
                    if(File.Exists(f)) LoadPath(f);
                    else { data=new Database(); path=""; dirty=false; ResetFilter(); }
                    station=n; draft=false;
                    RefreshRows();
                } catch(Exception ex) {MessageBox.Show(this,ex.Message,Text);}
                finally {ListStations();}
            };
            if(Stations.Workspace!=null)ActionButton(bar,"Load local devices...",LoadLocalDevices);
            ActionButton(bar,"Device Wizard...",Wizard);
            ActionButton(bar,"Copy As...",CopyStation);
            ActionButton(bar,"Use Station",()=>{
                if(dirty||draft) throw new Exception("Save Local Settings first.");
                Stations.Activate(station);RefreshRows();
            });
            ActionButton(bar,"I/O Direction...",Direction);
            Controls.Add(bar);
        }
        void LoadLocalDevices(){
            var local=Path.Combine(Stations.Root,station==Stations.Default?"device_db.py":Path.Combine("Profiles",station+".py"));
            if(!File.Exists(local))throw new IOException("No local device file for "+station+". Use Import device_db.py instead.");
            var candidate=Database.Load(local);
            var message="Replace the device list and logical channels in this editor?"+Environment.NewLine+
                "Current: "+Stations.Caption(station,data)+" / "+data.Devices.Count+" devices, "+data.Channels.Count+" channels"+Environment.NewLine+
                "Local: "+Stations.Caption(station,candidate)+" / "+candidate.Devices.Count+" devices, "+candidate.Channels.Count+" channels"+Environment.NewLine+
                "Unsaved device edits will be discarded. Calibration files are unchanged. Check DDS attenuation and channel assignments before Apply to Station.";
            if(MessageBox.Show(this,message,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            LoadPath(local);dirty=true;ListStations();RefreshRows();
        }
        void NewStation(string n, Database db) {
            n=n.Trim();
            if(String.Equals(n,Stations.Default,StringComparison.OrdinalIgnoreCase)|| File.Exists(Stations.FileFor(n)))
                throw new Exception("Enter a new station name. Existing stations are kept.");
            db.Validate();
            station=n; draft=true;path="";search.Clear();pages.SelectedIndex=0;
            Apply(db);filter.SelectedIndex=0;ListStations();
        }
        void CopyStation() {
            using(var f=new Editor("Copy station")) {
                var n=f.Field("New station name","");
                var ip=f.Field("Core IP / host",Stations.Host(data));
                f.Run(this,()=>{
                    var db=data.Copy(); string host=ip.Text.Trim();CheckHost(host);
                    if(!db.Devices.ContainsKey("core"))throw new Exception("Add a Core first.");
                    var args=db.Devices["core"].Get("arguments");
                    if(args.Get("host").Literal=="core_addr")db.Host=host;
                    else args.Fields["host"]=Value.String(host);
                    NewStation(n.Text,db);
                });
            }
        }
        static void CheckHost(string host) {
            if(Uri.CheckHostName(host)==UriHostNameType.Unknown || host.Contains(" "))
                throw new Exception("Enter an IP address or a host name.");
        }
        internal static string[] Bank(Database db,string key) {
            int n;
            if(!key.StartsWith("ttl")||!Int32.TryParse(key.Substring(3),out n)||n<0||key!="ttl"+n)
                throw new InvalidOperationException("Select a numbered DIO channel (ttl0, ttl1, ...). Internal lines are reserved.");
            var names=Enumerable.Range(n-n%4,4).Select(i=>"ttl"+i).ToArray();
            foreach(var s in names)
                if(!db.Devices.ContainsKey(s)||!new[]{"TTLInOut","TTLOut"}.Contains(db.Devices[s].Kind)||db.UsedBy(s)!="")
                    throw new InvalidOperationException("A complete bank of four unreserved DIO channels is required.");
            return names;
        }
        internal static void SetBank(Database db,string key,bool input) {
            foreach(var s in Bank(db,key))db.Devices[s].Fields["class"]=Value.String(input?"TTLInOut":"TTLOut");
            db.Validate();
        }
        void Direction() {
            var row=devices.CurrentRow;
            if(Logical||row==null)throw new Exception("Select a TTL row in Hardware Devices first.");
            var key=(string)row.Tag;
            var keys=Bank(data,key);
            using(var f=new Editor("DIO bank direction")) {
                f.Field("Affected ports",String.Join(", ",keys),true);
                var mode=f.Select("Direction",new[]{"Input","Output"},data.Devices[key].Kind=="TTLInOut"?"Input":"Output");
                f.Field("Configuration only","Match board switches and FPGA gateware.",true);
                f.Run(this,()=>{
                    var db=data.Copy();SetBank(db,key,mode.Text=="Input");
                    Apply(db);filter.SelectedIndex=0;
                });
            }
        }
        static Value Device(Database db,string id,string kind,int rtio=-1) {
            var value=Template(kind);
            db.Devices.Add(id,value);
            var a=value.Get("arguments");
            if(rtio>=0)a.Fields["channel"]=new Value{Literal=rtio.ToString()};
            return a;
        }
        internal static Database Manual(string host,string target,string period,IEnumerable<string[]> boards) {
            CheckHost(host);
            var db=new Database{Host=host};
            var core=Device(db,"core","Core");
            core.Fields["host"]=new Value{Literal="core_addr"};
            core.Fields["target"]=Value.String(target);
            core.Fields["ref_period"]=new StaticReader(period).Single();
            int t=0,u=0,z=0;
            foreach(var row in boards) {
                int rt=Database.Number(row[1]);
                if(rt<0||rt>0xffffff)throw new Exception("Check the RTIO base.");
                if(row[0]=="DIO") {
                    for(int i=0;i<8;i++)
                        Device(db,"ttl"+t++,row[i<4?2:3]=="Input"?"TTLInOut":"TTLOut",rt+i);
                } else if(row[0]=="Urukul") {
                    string id="urukul"+u++;
                    Device(db,"spi_"+id,"SPIMaster",rt);
                    Device(db,"ttl_"+id+"_io_update","TTLOut",rt+1);
                    var c=Device(db,id+"_cpld","CPLD");
                    c.Fields["spi_device"]=Value.String("spi_"+id);
                    c.Fields["io_update_device"]=Value.String("ttl_"+id+"_io_update");
                    c.Fields["clk_sel"]=new Value{Literal="2"};
                    c.Fields["clk_div"]=new Value{Literal="0"};
                    c.Fields["proto_rev"]=new Value{Literal="8"};
                    for(int i=0;i<4;i++){
                        string sw="ttl_"+id+"_sw"+i;
                        Device(db,sw,"TTLOut",rt+2+i);
                        var d=Device(db,id+"_ch"+i,"AD9910");
                        d.Fields["chip_select"]=new Value{Literal=(4+i).ToString()};
                        d.Fields["sw_device"]=Value.String(sw);
                        d.Fields["cpld_device"]=Value.String(id+"_cpld");
                        d.Fields["pll_en"]=new Value{Literal="1"};
                    }
                } else if(row[0]=="Zotino"){
                    string id="zotino"+z++;
                    Device(db,"spi_"+id,"SPIMaster",rt);
                    var a=Device(db,id,"Zotino");
                    a.Fields["spi_device"]=Value.String("spi_"+id);
                    foreach(var s in new[]{"ldac","clr"}){
                        string k="ttl_"+id+"_"+s;
                        Device(db,k,"TTLOut",++rt);
                        a.Fields[s+"_device"]=Value.String(k);
                    }
                } else throw new Exception("Unknown board.");
            }
            db.Validate();return db;
        }
        void Wizard() {
            using(var f=new Form{Text="Device Wizard",ClientSize=new Size(790,490),StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog}) {
                var head=new Label{Dock=DockStyle.Top,Height=48,Padding=new Padding(12),BackColor=SystemColors.Info};
                var body=new Panel{Dock=DockStyle.Fill,Padding=new Padding(12)};
                var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=40,FlowDirection=FlowDirection.RightToLeft};
                f.Controls.Add(body);f.Controls.Add(head);f.Controls.Add(bottom);
                var first=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown};
                var name=new TextBox{Width=320};var host=new TextBox{Width=320};
                var target=Choices();target.Items.AddRange(new[]{"cortexa9","rv32g","rv32ima"});target.SelectedIndex=0;
                var period=new TextBox{Text="1e-9",Width=158};
                first.Controls.AddRange(new Control[]{LabelFor("Station name"),name,LabelFor("Core IP address or host"),host,
                    LabelFor("CPU target"),target,LabelFor("Reference period (seconds)"),period,
                    LabelFor("This wizard creates a separate local device database. No network access or FPGA changes.")});
                var second=new Panel{Dock=DockStyle.Fill};
                var boards=Table("Board","RTIO base","IO0–3","IO4–7");
                var line=new FlowLayoutPanel{Dock=DockStyle.Top,Height=40};
                var kind=Choices();kind.Width=100;kind.Items.AddRange(new[]{"DIO","Urukul","Zotino"});
                var rt=new NumericUpDown{Maximum=0xffffff,Width=85};
                var low=Choices();var high=Choices();
                foreach(var c in new[]{low,high}){c.Width=80;c.Items.AddRange(new[]{"Input","Output"});c.SelectedIndex=1;}
                kind.SelectedIndexChanged+=delegate{low.Enabled=high.Enabled=kind.Text=="DIO";};
                kind.SelectedIndex=0;
                line.Controls.AddRange(new Control[]{kind,LabelFor("Base"),rt,LabelFor("0–3"),low,LabelFor("4–7"),high});
                ActionButton(line,"Add",()=>{
                    int count=kind.Text=="DIO"?8:kind.Text=="Urukul"?6:3;
                    if(rt.Value+count>0x1000000)throw new Exception("RTIO base is too high.");
                    boards.Rows.Add(kind.Text,rt.Value.ToString(),low.Enabled?low.Text:"—",high.Enabled?high.Text:"—");
                    rt.Value=Math.Min(rt.Maximum,rt.Value+count);
                });
                ActionButton(line,"Remove",()=>{if(boards.CurrentRow!=null)boards.Rows.RemoveAt(boards.CurrentRow.Index);});
                second.Controls.Add(boards);second.Controls.Add(line);
                second.Controls.Add(new Label{Dock=DockStyle.Bottom,Height=42,Text="Urukul: AD9910, 125 MHz reference, ProtoRev 8, clock select 2. Edit individual devices after Finish.\r\nVerify RTIO bases and bank directions against the actual gateware. Empty list = Core only."});
                var preview=Table("Device","Type","RTIO","Arguments");var views=new Control[]{first,second,preview};
                body.Controls.AddRange(views);
                int page=0;Database result=null;
                var next=new Button{Text="Next >",AutoSize=true};
                bottom.Controls.Add(next);
                var back=new Button{Text="< Back",AutoSize=true};bottom.Controls.Add(back);
                f.CancelButton=ActionButton(bottom,"Cancel",()=>f.Close());
                Action show=()=>{
                    for(int i=0;i<3;i++)views[i].Visible=i==page;
                    head.Text=new[]{"1 / 3     Identify the ARTIQ station","2 / 3     Add boards in hardware order","3 / 3     Review mapping. Finish, then Add Channels and Save Local Settings."}[page];
                    back.Enabled=page!=0;next.Text=page==2?"Finish":"Next >";
                };
                back.Click+=delegate{page--;show();};
                next.Click+=delegate{Try(()=>{
                    if(page==0){
                        string n=name.Text.Trim();
                        if(n==Stations.Default||File.Exists(Stations.FileFor(n)))throw new Exception("Choose a new station name.");
                        Manual(host.Text.Trim(),target.Text,period.Text.Trim(),new string[0][]);
                    } else if(page==1){
                        result=Manual(host.Text.Trim(),target.Text,period.Text.Trim(),boards.Rows.Cast<DataGridViewRow>().Select(r=>r.Cells.Cast<DataGridViewCell>().Select(c=>c.Value.ToString()).ToArray()));
                        preview.Rows.Clear();
                        foreach(var kv in result.Devices) {
                            var args=kv.Value.Get("arguments");
                            preview.Rows.Add(kv.Key,kv.Value.DisplayKind,args.Get("channel").Text,args.Format().Replace("\n"," "));
                        }
                        preview.Columns[3].FillWeight=275;
                    } else {
                        if(!Discard())return;
                        NewStation(name.Text,result);f.Close();return;
                    }
                    page++;show();
                });};
                show();f.ShowDialog(this);
            }
        }
    }
}

