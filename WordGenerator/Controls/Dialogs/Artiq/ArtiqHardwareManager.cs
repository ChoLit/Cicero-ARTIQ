using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WordGenerator.Artiq
{
    internal sealed partial class HardwareManager : Form
    {
        readonly TabControl pages=new TabControl { Dock=DockStyle.Fill };
        readonly DataGridView devices=Table("Type","Device","RTIO","Direction","Module / Host","Used by","Arguments");
        readonly DataGridView channels=Table("Type","Logical ID","Name","Description","Hardware Channel","Attenuation (dB)","Maximum Amplitude","Phase Mode");
        readonly ComboBox filter=Choices();
        readonly TextBox search=new TextBox {Width=160};
        readonly Label status=new Label {Dock=DockStyle.Bottom, Height=28,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
        readonly Label source=new Label {AutoEllipsis=true,Dock=DockStyle.Top,Height=23,Padding=new Padding(4,3,0,0)};
        readonly Button add,edit,remove;
        Database data=new Database();
        string path="";
        bool dirty;
        bool Logical { get {return pages.SelectedIndex==1;} }
        DataGridView ActiveTable { get {return Logical?channels:devices;} }
        internal static string Profile {
            get {return Stations.FileFor(Stations.Active);}
        }
        static ComboBox Choices() {
            return new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=158 };
        }
        static DataGridView Table(params string[] labels) {
            var t=new DataGridView {Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,
                AllowUserToDeleteRows=false,MultiSelect=false,RowHeadersVisible=false,
                BackgroundColor=SystemColors.Window,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,BorderStyle=BorderStyle.Fixed3D};
            foreach(string s in labels) {
                int i=t.Columns.Add("col"+t.Columns.Count,s);
                t.Columns[i].MinimumWidth=56;
                t.Columns[i].FillWeight=s=="RTIO"?50:s=="Arguments"?190:s=="Logical ID"?60:105;
            }
            return t;
        }
        static Label LabelFor(string text) {
            return new Label {Text=text,AutoSize=true,Margin=new Padding(6,7,2,0)};
        }
        static Button ActionButton(Control parent,string label,Action action) {
            var b=new Button {Text=label,AutoSize=true,Height=26};
            b.Click+=delegate { Try(action); };
            parent.Controls.Add(b);
            return b;
        }
        static void Try(Action action) {
            try {action();}
            catch(Exception e) {MessageBox.Show(e.Message,"ARTIQ Hardware Configuration",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        }
        public HardwareManager() {
            Text="ARTIQ Hardware Configuration";
            StartPosition=FormStartPosition.CenterParent;
            MinimumSize=new Size(870,480);
            ClientSize=new Size(1080,610);
            Padding=new Padding(8);
            var top=new FlowLayoutPanel {Dock=DockStyle.Top,Height=36,AutoScroll=true,WrapContents=false};
            ActionButton(top,"Import device_db.py...",ImportFile);
            ActionButton(top,"Export As...",ExportFile);
            ActionButton(top,Stations.Workspace==null?"Save Local Settings":"Apply to Station",SaveProfile);
            top.Controls.Add(LabelFor("Show device type:"));
            top.Controls.Add(filter);
            top.Controls.Add(LabelFor("Find:"));
            top.Controls.Add(search);
            var bottom=new FlowLayoutPanel {Dock=DockStyle.Bottom,Height=36,AutoScroll=true,WrapContents=false};
            ActionButton(bottom,"Add Channels...",ChooseChannels);
            add=ActionButton(bottom,"Add Device",()=>Modify(true));
            edit=ActionButton(bottom,"Edit",()=>Modify(false));
            remove=ActionButton(bottom,"Delete",Delete);
            ActionButton(bottom,"Close",Close);
            foreach(var t in new[]{devices,channels}) {
                var page=new TabPage(t==devices?"Hardware Devices":"Logical Channels");
                page.Controls.Add(t);
                pages.TabPages.Add(page);
                t.CellDoubleClick+=(o,e)=>{if(e.RowIndex>=0) Try(()=>Modify(false));};
                t.SelectionChanged+=delegate {edit.Enabled=remove.Enabled=ActiveTable.CurrentRow!=null;};
            }
            Controls.Add(pages);
            Controls.Add(source);
            Controls.Add(top);
            StationBar();
            Controls.Add(bottom);
            Controls.Add(status);
            pages.SelectedIndexChanged+=delegate {ResetFilter();};
            filter.SelectedIndexChanged+=delegate {RefreshRows();};
            search.TextChanged+=delegate {RefreshRows();};
            FormClosing+=delegate(object o,FormClosingEventArgs e) {if(!Discard()) e.Cancel=true;};
            ResetFilter();
            if(File.Exists(Profile)) Try(()=>LoadPath(Profile));
            ListStations();
        }
        void ChooseChannels() {
            if(!data.Endpoints().Any()) throw new Exception("Import a device database or add devices first.");
            using(var picker=new ChannelPicker(data)) {
                if(picker.ShowDialog(this)!=DialogResult.OK) return;
                Apply(picker.Result());
                search.Clear();
                pages.SelectedIndex=1;
                filter.SelectedIndex=0;
            }
        }
        bool Discard() {
            return !dirty || MessageBox.Show(this,"Discard station changes not saved locally?",
                Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning)==DialogResult.Yes;
        }
        void LoadPath(string file) {
            var candidate=Database.Load(file);
            data=candidate;
            path=file;
            dirty=false;
            search.Clear();
            pages.SelectedIndex=0;
            ResetFilter();
        }
        void ImportFile() {
            using(var f=new OpenFileDialog {Filter="ARTIQ device database (*.py)|*.py",Title="Import static device database"}) {
                if(f.ShowDialog(this)==DialogResult.OK && Discard()) {LoadPath(f.FileName);dirty=true;ListStations();RefreshRows();}
            }
        }
        void ExportFile() {
            using(var f=new SaveFileDialog {Filter="ARTIQ device database (*.py)|*.py",FileName="device_db.py",
                Title="Export to a new file",DefaultExt="py",OverwritePrompt=false}) {
                if(f.ShowDialog(this)!=DialogResult.OK) return;
                if(File.Exists(f.FileName)) throw new IOException("Choose a new file name. Existing databases are never overwritten by Export.");
                data.Export(f.FileName);
                RefreshRows();
            }
        }
        void SaveProfile() {
            string file=Stations.FileFor(station);
            if(draft && File.Exists(file)) throw new IOException("Station already exists.");
            if(File.Exists(file) && MessageBox.Show(this,"Replace local settings for "+station+" and use this station?",
                Text,MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var tmp=file+"."+Guid.NewGuid().ToString("N");
            try {
                data.Export(tmp);
                if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
            }finally{if(File.Exists(tmp)) File.Delete(tmp);}
            draft=false;Stations.Activate(station);
            path=file;dirty=false;ListStations();RefreshRows();
            if(Stations.Workspace!=null)source.Text="Station updated. Use File > Save SettingsData to keep changes in the .set file.";
        }
        void ResetFilter() {
            string old=filter.Text;
            filter.Items.Clear();
            filter.Items.Add("Show all");
            filter.Items.AddRange(data.Devices.Values.Select(v=>v.DisplayKind).Distinct().OrderBy(k=>k).ToArray());
            filter.SelectedIndex=Math.Max(0,filter.Items.IndexOf(old));
            add.Text=Logical?"Add Logical Device":"Add Device";
            RefreshRows();
        }
        void Row(object tag,params object[] values) {
            if(filter.SelectedIndex>0 && (string)values[0]!=filter.Text) return;
            if(!values.Any(v=>Convert.ToString(v).IndexOf(search.Text,StringComparison.OrdinalIgnoreCase)>=0)) return;
            var row=ActiveTable.Rows[ActiveTable.Rows.Add(values)];
            row.Tag=tag;
        }
        void RefreshRows() {
            ActiveTable.Rows.Clear();
            if(Logical) {
                foreach(var c in data.Channels.OrderBy(c=>c.Id))
                    Row(c.Id,data.Devices[c.Device].DisplayKind,c.Id,c.Name,c.Description,c.Hardware,
                        data.Devices[c.Device].Kind=="AD9910"?c.AttText:"",
                        data.Devices[c.Device].Kind=="AD9910"?c.MaxAmplitude.ToString():"",data.Devices[c.Device].Kind=="AD9910"?(c.Tracking?"Tracking":"Continuous"):"");
            } else foreach(var kv in data.Devices) {
                Value v=kv.Value, args=v.Get("arguments");
                string module=v.Get("module").Text;
                if(v.Kind=="Core") module=args.Get("host").Literal=="core_addr"?data.Host:args.Get("host").Text;
                if(v.Kind=="controller") module=v.Get("host").Text;
                string detail=args.Fields==null?v.Text:string.Join(", ",args.Fields.Select(p=>p.Key+"="+p.Value.Format()));
                Row(kv.Key,v.DisplayKind,kv.Key,args.Get("channel").Text,v.Kind=="TTLInOut"?"Input":v.Kind=="TTLOut"?"Output":"",module,data.UsedBy(kv.Key),detail);
            }
            source.Text="Editing: "+Stations.Caption(station,data)+"     Active: "+Stations.Active+"     "+(dirty?"* ":"")+(path==""?"Import a static device_db.py or add a new hardware device.":path);
            status.Text=String.Format("  {0} devices    |    {1} logical channels    |    {2} shown    |    Save Local Settings to apply to the ARTIQ tab",
                data.Devices.Count,data.Channels.Count,ActiveTable.Rows.Count);
            edit.Enabled=remove.Enabled=ActiveTable.CurrentRow!=null;
        }
        void Apply(Database candidate) {
            candidate.Validate();
            data=candidate;
            dirty=true;
            ResetFilter();ListStations();
        }
        void Delete() {
            var row=ActiveTable.CurrentRow;
            if(row==null) return;
            if(MessageBox.Show(this,"Delete "+row.Cells[Logical?2:1].Value+"?",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
            var candidate=data.Copy();
            if(Logical) candidate.Channels.RemoveAll(c=>c.Id==(int)row.Tag);
            else candidate.Devices.Remove((string)row.Tag);
            Apply(candidate);
        }
        void Modify(bool create) {
            if(!create && ActiveTable.CurrentRow==null) return;
            object tag=create?null:ActiveTable.CurrentRow.Tag;
            var candidate=data.Copy();
            if(Logical) EditLogical(candidate,tag);
            else EditHardware(candidate,(string)tag);
        }
        void EditLogical(Database candidate,object tag) {
            var existing=tag==null?null:candidate.Channels.Single(c=>c.Id==(int)tag);
            var available=candidate.Endpoints().Where(p=>!candidate.Channels.Any(c=>c!=existing && c.Hardware==p.Hardware)).ToList();
            if(available.Count==0) throw new InvalidOperationException("No free TTL, DDS or Zotino channels. Import or add devices first.");
            using(var f=new Editor(existing==null?"Add Logical Device":"Edit Logical Device")) {
                int next=0;
                while(candidate.Channels.Any(c=>c.Id==next)) next++;
                var id=f.Field("Logical ID",(existing==null?next:existing.Id).ToString());
                var name=f.Field("Name",existing==null?"":existing.Name);
                var description=f.Field("Description",existing==null?"":existing.Description);
                var type=f.Select("Type",available.Select(b=>candidate.Devices[b.Device].DisplayKind).Distinct(),existing==null?null:candidate.Devices[existing.Device].DisplayKind);
                var channel=f.Select("Hardware Channel",new string[0],null);
                var att=f.Field("Attenuation (dB)", "20");
                var max=f.Field("Maximum Amplitude", "1");
                var phase=f.Select("Phase Mode",new[]{"Continuous","Tracking"},"Continuous");
                channel.SelectedIndexChanged+=delegate{
                    var prior=existing!=null&&existing.Hardware==channel.Text?existing:null;
                    att.Text=prior==null?"20":prior.AttDb.ToString();
                    phase.SelectedIndex=prior!=null&&prior.Tracking?1:0;
                    max.Text=prior==null?"1":prior.MaxAmplitude.ToString();
                };
                Action populate=()=>{
                    phase.Enabled=att.Enabled=max.Enabled=type.Text=="DDS";
                    channel.Items.Clear();
                    channel.Items.AddRange(available.Where(b=>candidate.Devices[b.Device].DisplayKind==type.Text).Select(b=>b.Hardware).ToArray());
                    if(existing!=null) channel.SelectedItem=existing.Hardware;
                };
                type.SelectedIndexChanged+=delegate {populate();};
                populate();
                f.Run(this,()=>{
                    if(channel.SelectedIndex<0) throw new Exception("Select a hardware channel.");
                    var endpoint=available.Single(b=>b.Hardware==channel.Text);
                    var copy=data.Copy();
                    if(existing!=null) copy.Channels.RemoveAll(c=>c.Id==existing.Id);
                    copy.Channels.Add(new Binding {Id=Database.Number(id.Text.Trim()),Name=name.Text.Trim(),
                        Description=description.Text,Device=endpoint.Device,Port=endpoint.Port,
                        AttDb=att.Enabled?double.Parse(att.Text,System.Globalization.NumberStyles.Float):20,
                        Tracking=phase.Enabled&&phase.SelectedIndex==1,
                        MaxAmplitude=max.Enabled?double.Parse(max.Text,System.Globalization.NumberStyles.Float):1});
                    Apply(copy);
                });
            }
        }
        static Value Template(string kind) {
            var modules=new Dictionary<string,string> {
                {"TTLOut","ttl"},{"TTLInOut","ttl"},{"SPIMaster","spi2"},{"AD9910","ad9910"},
                {"Zotino","zotino"},{"Core","core"},{"CPLD","urukul"} };
            var device=Value.Map();
            device.Fields["type"]=Value.String("local");
            device.Fields["class"]=Value.String(kind);
            device.Fields["module"]=Value.String("artiq.coredevice."+modules[kind]);
            var args=Value.Map();
            device.Fields["arguments"]=args;
            switch(kind) {
                case "Core":
                    args.Fields["host"]=Value.String("");
                    args.Fields["ref_period"]=new Value {Literal="1e-9"};
                    args.Fields["target"]=Value.String("cortexa9");
                    break;
                case "AD9910":
                    args.Fields["cpld_device"]=Value.String("");
                    args.Fields["chip_select"]=new Value {Literal="4"};
                    args.Fields["sw_device"]=Value.String("");
                    break;
                case "Zotino":
                    foreach(string key in new[]{"spi_device","ldac_device","clr_device"}) args.Fields[key]=Value.String("");
                    break;
                case "CPLD":
                    args.Fields["spi_device"]=Value.String("");
                    args.Fields["io_update_device"]=Value.String("");
                    args.Fields["refclk"]=new Value {Literal="125000000.0"};
                    break;
                default: args.Fields["channel"]=new Value {Literal=""}; break;
            }
            return device;
        }
        void EditHardware(Database candidate,string key) {
            Value dev;
            if(key==null) {
                using(var pick=new Editor("Add Device")) {
                    var kind=pick.Select("Device type",new[]{"TTLOut","TTLInOut","SPIMaster","CPLD","DDS","Zotino","Core"},"TTLOut");
                    if(!pick.Run(this,()=>{})) return;
                    dev=Template(kind.Text=="DDS"?"AD9910":kind.Text);
                }
            } else dev=candidate.Devices[key];
            if(dev.Fields==null) throw new Exception("Alias definitions are preserved on export. Edit the target device.");
            using(var f=new Editor(key==null?"Add "+dev.DisplayKind:"Edit "+key)) {
                var name=f.Field("Device name",key??(dev.Kind=="Core"?"core":""),key!=null);
                f.Field("Type",dev.DisplayKind,true);
                ComboBox direction=null;
                if(key!=null && (dev.Kind=="TTLInOut"||dev.Kind=="TTLOut") && candidate.UsedBy(key)=="") {
                    string[] bank=null;
                    try {bank=Bank(candidate,key);} catch(InvalidOperationException) {}
                    if(bank!=null) {
                        direction=f.Select("Bank direction",new[]{"Input","Output"},dev.Kind=="TTLInOut"?"Input":"Output");
                        f.Field("Applies to",String.Join(", ",bank)+" (match gateware)",true);
                    }
                }
                var args=dev.Get("arguments");
                var fields=args.Fields??dev.Fields;
                var changes=new List<Action<Database,Value>>();
                foreach(var pair in fields) {
                    var k=pair.Key;
                    var value=pair.Value;
                    if(k=="type" || k=="class" || k=="module") continue;
                    if(value.Literal=="core_addr") {
                        var host=f.Field(k,candidate.Host);
                        changes.Add((db,target)=>{
                            if(host.Text.Trim()=="") throw new Exception("Enter the core host.");
                            db.Host=host.Text.Trim();
                        });
                    } else if(k.EndsWith("_device") && value.Literal!="None") {
                        string required=k=="cpld_device"?"CPLD":k=="spi_device"?"SPIMaster":
                            (k=="sw_device" || k=="ldac_device" || k=="clr_device" || k=="io_update_device")?"TTLOut":null;
                        var choice=f.Select(k,candidate.Devices.Where(x=>x.Key!=key &&
                            (required==null || x.Value.Kind==required || x.Key==value.Text)).Select(x=>x.Key),value.Text);
                        changes.Add((db,target)=>{
                            if(choice.SelectedIndex<0) throw new Exception("Choose "+k+".");
                            target.Fields[k]=Value.String(choice.Text);
                        });
                    } else if(value.Literal==null || k=="command" || value.Literal.EndsWith(" + core_addr")) {
                        f.Field(k,value.Format().Replace("\n"," "),true);
                    } else if(value.Literal.StartsWith("\"")) {
                        var box=f.Field(k,value.Text);
                        changes.Add((db,target)=>{
                            if(k=="host" && String.IsNullOrWhiteSpace(box.Text)) throw new Exception("Enter a host.");
                            target.Fields[k]=Value.String(box.Text);
                        });
                    } else {
                        var box=f.Field(k,value.Literal);
                        changes.Add((db,target)=>{
                            var parsed=new StaticReader(box.Text.Trim()).Single();
                            if(parsed.Literal==null || parsed.Literal.StartsWith("\"")) throw new Exception("Invalid scalar for "+k);
                            target.Fields[k]=parsed;
                        });
                    }
                }
                f.Run(this,()=>{
                    string id=name.Text.Trim();
                    if(key==null && (id=="" || candidate.Devices.ContainsKey(id))) throw new Exception("Enter a unique device name.");
                    var db=data.Copy();
                    if(key==null) db.Devices.Add(id,Template(dev.Kind));
                    var target=db.Devices[id];
                    foreach(var change in changes) change(db,args.Fields==null?target:target.Get("arguments"));
                    if(direction!=null && (direction.Text=="Input")!=(dev.Kind=="TTLInOut"))
                        SetBank(db,key,direction.Text=="Input");
                    Apply(db);
                });
            }
        }

        sealed class Editor : Form
        {
            readonly TableLayoutPanel form=new TableLayoutPanel {Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,Padding=new Padding(10)};
            readonly Panel panel=new Panel {Dock=DockStyle.Fill,AutoScroll=true};
            public Editor(string title) {
                Text=title;
                StartPosition=FormStartPosition.CenterParent;
                MinimizeBox=MaximizeBox=false;
                MinimumSize=new Size(460,220);
                form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,160));
                form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                panel.Controls.Add(form);
                Controls.Add(panel);
            }
            void Add(string label, Control editor) {
                int row=form.RowCount++;
                editor.Dock=DockStyle.Fill;
                form.Controls.Add(LabelFor(label),0,row);
                form.Controls.Add(editor,1,row);
            }
            public TextBox Field(string title,string value,bool locked=false) {
                var box=new TextBox {Text=value,ReadOnly=locked};
                Add(title,box);
                return box;
            }
            public ComboBox Select(string title,IEnumerable<string> options,string selected) {
                var combo=Choices();
                combo.Items.AddRange(options.ToArray());
                if(selected!=null) combo.SelectedItem=selected;
                else if(combo.Items.Count>0) combo.SelectedIndex=0;
                Add(title,combo);
                return combo;
            }
            public bool Run(Form owner,Action save) {
                var buttons=new FlowLayoutPanel {Dock=DockStyle.Bottom,Height=42,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(5)};
                CancelButton=ActionButton(buttons,"Cancel",()=>DialogResult=DialogResult.Cancel);
                AcceptButton=ActionButton(buttons,"OK",()=>{save(); DialogResult=DialogResult.OK;});
                Controls.Add(buttons);
                ClientSize=new Size(540,Math.Min(560,Math.Max(184,form.RowCount*32+74)));
                return ShowDialog(owner)==DialogResult.OK;
            }
        }
    }
}
