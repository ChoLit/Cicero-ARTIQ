using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Collections.Generic;
using System.Windows.Forms;

namespace WordGenerator.Artiq
{
    internal sealed class ChannelEditor : UserControl
    {
        internal Func<string,string,string> ChannelCurve=(key,legacy)=>legacy;
        string curve;
        readonly List<ChannelGroup> groups=ArtiqSettings.Library.Pulses;
        readonly Dictionary<string,Burst> forced=new Dictionary<string,Burst>();
        internal bool HasOverrides {get{return forced.Count!=0;}}
        readonly ComboBox picker=Choice(138),trigger=Choice(145);
        readonly TextBox name=new TextBox {Width=128};
        readonly DataGridView channels=Grid("Channel","Type","Override");
        readonly DataGridView steps=Grid("Start (ns)","Width (ns)","End (ns)","MHz","Amplitude","Phase (deg)");
        readonly NumericUpDown offset=Number(0,1000000000,2000), start=Number(0,1000000000000,0),
            width=Number(1,1000000000000,1000), gap=Number(0,1000000000000,1000), repeat=Number(1,4096,1),
            freq=Number(0,500,80,6), amp=Number(0,1,0.5m,5), phase=Number(-360,360,0,3);
        readonly Label status=new Label {Dock=DockStyle.Bottom,Height=38,Padding=new Padding(5,3,0,0)};
        readonly Label header=new Label {Dock=DockStyle.Top,Height=28,TextAlign=ContentAlignment.MiddleLeft};
        readonly Panel scroll=new Panel {Dock=DockStyle.Fill,AutoScroll=true};
        readonly LaneView graph=new LaneView();
        internal Database Hardware {get{return db;}}
        internal Dictionary<string,Burst> Forced {get{return forced;}}
        internal event Action ResetOverrides;
        readonly ListBox inputs=new ListBox {Dock=DockStyle.Top,HorizontalScrollbar=true,IntegralHeight=false,Name="ttlInputs"};
        readonly Label inputTitle=new Label {Dock=DockStyle.Top,Height=22,Text="TTL inputs   ·   Select trigger under Start"};
        readonly FlowLayoutPanel actions;
        ChannelGroup current;
        internal IEnumerable<ChannelGroup> Library {get{return groups;}}
        Database db;
        bool loading;
        string error="";
        string selected {get{return channels.CurrentRow==null?null:(string)channels.CurrentRow.Tag;}}
        bool IsDds {get{return selected!=null && db!=null && db.Devices[selected].Kind=="AD9910";}}
        static ComboBox Choice(int width) {
            return new ComboBox {Width=width,DropDownStyle=ComboBoxStyle.DropDownList};
        }
        static NumericUpDown Number(decimal min,decimal max,decimal value,int digits=0) {
            return new NumericUpDown {Minimum=min,Maximum=max,Value=value,Width=max>1000000?110:digits>0?91:60,
                DecimalPlaces=digits,Increment=digits==0?1:0.01m};
        }
        static DataGridView Grid(params string[] names) {
            var grid=new DataGridView {Dock=DockStyle.Fill,ReadOnly=true,RowHeadersVisible=false,AllowUserToAddRows=false,
                AllowUserToDeleteRows=false,MultiSelect=false,BackgroundColor=Color.White,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
            foreach(var s in names) {
                var col=grid.Columns[grid.Columns.Add("c"+grid.Columns.Count,s)];
                col.SortMode=DataGridViewColumnSortMode.NotSortable;
                col.MinimumWidth=48;
            }
            return grid;
        }
        static FlowLayoutPanel Bar(DockStyle dock=DockStyle.Top) {
            return new FlowLayoutPanel {Dock=dock,Height=34,AutoScroll=true,WrapContents=false};
        }
        static Label Caption(string s) {return new Label {Text=s,AutoSize=true,Margin=new Padding(4,7,2,0)};}
        static Button Tap(Control bar,string text,Action click) {
            var b=new Button {Text=text,AutoSize=true,Height=26};
            b.Click+=delegate {try {click();} catch(Exception ex){MessageBox.Show(ex.Message,"ARTIQ Pulse Library");}};
            bar.Controls.Add(b);
            return b;
        }
        internal Action OpenOperations;
        public ChannelEditor() {
            Name="channelGroups";
            Padding=new Padding(5);
            var top=Bar();
            top.Controls.AddRange(new Control[]{Caption("Group"),picker,name});
            Tap(top,"New",()=>Add(false)); Tap(top,"Duplicate",()=>Add(true)); Tap(top,"Rename",Rename);
            Tap(top,"Delete",Delete);
            var files=new Button{Text="Files...",AutoSize=true};
            var menu=new ContextMenuStrip();
            files.ContextMenuStrip=menu;
            files.Click+=delegate{menu.Show(files,0,files.Height);};
            files.Disposed+=delegate{menu.Dispose();};
            top.Controls.Add(files);
            Action<string,Action> entry=(title,run)=>menu.Items.Add(title,null,delegate{
                try{run();}catch(Exception ex){MessageBox.Show(this,ex.Message,"Pulse Library");}
            });
            entry("Open...",Open);entry("Save As...",Save);
            entry("Export Python...",()=>PythonExport.Save(FindForm(),PythonExport.Generate(db,current,HasOverrides)));
            menu.Items.Add(new ToolStripSeparator());
            entry("Legacy Operations...",()=>OpenOperations());
            var sync=Bar();
            var display=Choice(118);
            display.Items.AddRange(new object[]{"Amplitude","Frequency","Phase"});
            display.SelectedIndex=0;
            display.SelectedIndexChanged+=delegate {graph.Mode=display.SelectedIndex;graph.Invalidate();};
            sync.Controls.AddRange(new Control[]{Caption("Start"),trigger,Caption("Offset (ns)"),offset,
                Caption("DDS view"),display,Caption("Station: "+Stations.Active+"   ·   Group-relative times")});
            var left=new Panel {Dock=DockStyle.Left,Width=295,Padding=new Padding(0,0,6,0)};
            channels.Columns[0].FillWeight=160;
            left.Controls.Add(channels);
            left.Controls.Add(new Label {Text="Selected outputs   ·   Preview only",Dock=DockStyle.Top,Height=27,TextAlign=ContentAlignment.MiddleLeft});
            left.Controls.Add(inputs);left.Controls.Add(inputTitle);
            var right=new Panel {Dock=DockStyle.Fill};
            var edit=new Panel {Dock=DockStyle.Bottom,Height=231};
            var timing=Bar();
            timing.Controls.AddRange(new Control[]{Caption("Start ns"),start,Caption("Width ns"),width,Caption("Gap ns"),gap,Caption("Count"),repeat});
            var tone=Bar();
            tone.Controls.AddRange(new Control[]{Caption("DDS MHz"),freq,Caption("Level"),amp,Caption("Phase °"),phase});
            actions=Bar(DockStyle.Bottom);
            Tap(actions,"Add / Train",()=>Change("add"));
            Tap(actions,"Update",()=>Change("update"));
            Tap(actions,"Delete pulse",()=>Change("remove"));
            Tap(actions,"Clear lane",()=>Change("clear"));
            Tap(actions,"Next start",()=>start.Value=Math.Min(start.Maximum,LastEnd()+gap.Value));
            edit.Controls.Add(steps); edit.Controls.Add(actions); edit.Controls.Add(tone); edit.Controls.Add(timing); edit.Controls.Add(header);
            scroll.Controls.Add(graph);
            scroll.Resize+=delegate {ResizeGraph();};
            graph.SelectLane=key=>{
                foreach(DataGridViewRow row in channels.Rows)
                    if((string)row.Tag==key) channels.CurrentCell=row.Cells[0];
            };
            right.Controls.Add(scroll); right.Controls.Add(edit);
            Controls.Add(right); Controls.Add(left); Controls.Add(status); Controls.Add(sync); Controls.Add(top);
            picker.SelectionChangeCommitted+=delegate {ShowGroup((ChannelGroup)picker.SelectedItem);};
            trigger.SelectionChangeCommitted+=delegate {
                current.Trigger=trigger.SelectedIndex==0?"":((BindingOption)trigger.SelectedItem).Key;
                UpdatePreview();
            };
            offset.ValueChanged+=delegate {if(!loading) {current.OffsetNs=(long)offset.Value;UpdatePreview();}};
            channels.CurrentCellChanged+=delegate {if(!loading) SelectOutput();};
            steps.SelectionChanged+=delegate {if(!loading) ReadStep();};
            if(groups.Count==0)groups.Add(new ChannelGroup());
            current=groups[0];
            ReloadHardware();
        }
        internal sealed class BindingOption {
            public string Key,Label;
            public override string ToString() {return Label;}
        }
        public void ReloadHardware() {
            Database saved=null;
            error="";
            try {if(File.Exists(HardwareManager.Profile)) saved=Database.Load(HardwareManager.Profile);}
            catch(Exception e) {error=e.Message;}
            SetHardware(saved);
        }
        internal void SetHardware(Database configured) {
            if(db!=null && (configured==null || db.Render()!=configured.Render())) forced.Clear();
            db=configured;
            loading=true;
            channels.Rows.Clear();inputs.Items.Clear();
            if(db!=null) foreach(var binding in db.Channels.OrderBy(c=>c.Id)) {
                string type=db.Devices[binding.Device].Kind;
                if(type=="TTLInOut")inputs.Items.Add(binding.Name+"   ·   "+binding.Device+"   (Input)");
                if(type!="TTLOut" && type!="AD9910") continue;
                var row=channels.Rows[channels.Rows.Add(binding.Name,type=="TTLOut"?"TTL":"DDS","")];
                row.Tag=binding.Device;
                row.Cells[0].ToolTipText=binding.Device+"   "+binding.Description;
            }
            inputs.Visible=inputTitle.Visible=inputs.Items.Count>0;
            inputs.Height=Math.Min(4,inputs.Items.Count)*inputs.ItemHeight+6;
            inputs.SelectionMode=SelectionMode.None;
            ShowGroup(current);
            if(ResetOverrides!=null)ResetOverrides();
        }
        void ShowGroup(ChannelGroup group) {
            loading=true;
            current=group;
            picker.Items.Clear(); picker.Items.AddRange(groups.ToArray()); picker.SelectedItem=current;
            name.Text=current.Name;
            trigger.Items.Clear(); trigger.Items.Add("Internal start");
            trigger.SelectedIndex=0;
            if(db!=null) foreach(var b in db.Channels.Where(c=>db.Devices[c.Device].Kind=="TTLInOut")) {
                int index=trigger.Items.Add(new BindingOption {Key=b.Device,Label=b.Name+" ↑ ("+b.Device+")"});
                if(b.Device==current.Trigger) trigger.SelectedIndex=index;
            }
            if(!String.IsNullOrEmpty(current.Trigger) && trigger.SelectedIndex==0)
                trigger.SelectedIndex=trigger.Items.Add(new BindingOption {Key=current.Trigger,Label="Missing: "+current.Trigger});
            offset.Value=current.OffsetNs;
            loading=false;
            SelectOutput();
        }
        internal void SelectDevice(string device){
            if(device==null)return;
            foreach(DataGridViewRow row in channels.Rows)
                if((string)row.Tag==device){channels.CurrentCell=row.Cells[0];SelectOutput();break;}
        }
        void ResizeGraph() {
            graph.Size=new Size(Math.Max(220,scroll.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-1),
                Math.Max(scroll.ClientSize.Height-2,Math.Max(115,38+channels.Rows.Count*61)));
        }
        long LastEnd() {return current.Pulses.Where(p=>p.Device==selected).Select(p=>p.End).DefaultIfEmpty(0).Max();}
        internal void SelectOutput() {
            loading=true;
            steps.Rows.Clear();curve=IsDds?ChannelCurve(selected,null):null;
            string key=selected;
            header.Text=key==null?"Select output channels in ARTIQ Hardware Configuration":
                key+"   ·   "+(IsDds?(curve==null?"DDS RF amplitude (0–1)":"Normalized optical power (0–1)"):"TTL high pulses");
            TimingControls(key!=null);
            for(int i=3;i<6;i++) steps.Columns[i].Visible=IsDds;
            foreach(var b in current.Pulses.Where(b=>b.Device==key).OrderBy(b=>b.StartNs))
                steps.Rows[steps.Rows.Add(b.StartNs,b.WidthNs,b.End,b.MHz,b.OpticalCurve==null?"RF Amplitude "+b.Amplitude:"P "+b.Power+" / RF Amplitude "+b.Amplitude.ToString("G5"),b.Degrees)].Tag=b;
            start.Value=0; repeat.Value=1;
            loading=false;
            ReadStep(); UpdatePreview();
        }
        void TimingControls(bool enabled) {
            actions.Enabled=start.Enabled=width.Enabled=gap.Enabled=repeat.Enabled=enabled;
            freq.Enabled=amp.Enabled=phase.Enabled=IsDds;
        }
        void ReadStep() {
            if(steps.CurrentRow==null) return;
            var b=steps.CurrentRow.Tag as Burst;
            if(b==null) return;
            start.Value=b.StartNs; width.Value=b.WidthNs;
            if(b.DDS) {freq.Value=(decimal)b.MHz; curve=ChannelCurve(selected,b.OpticalCurve);amp.Value=(decimal)(b.OpticalCurve==null?b.Amplitude:b.Power); phase.Value=(decimal)b.Degrees;}
        }
        Burst Input() {
            var item=new Burst {Device=selected,Kind=IsDds?"AD9910":"TTLOut",StartNs=(long)start.Value,
                WidthNs=(long)width.Value,MHz=(double)freq.Value,Amplitude=(double)amp.Value,Degrees=(double)phase.Value};
            if(IsDds)curve=ChannelCurve(selected,curve);
            if(IsDds&&curve!=null){
                item.OpticalCurve=curve;item.Power=(double)amp.Value;item.ConvertPower();
            }
            if(IsDds)db.Dds(selected).CheckBurst(item);
            return item;
        }
        void Change(string action) {
            if(selected==null) return;
            var next=current.Copy();
            var b=action=="add"||action=="update"?Input():new Burst();
            if(action=="clear") {
                if(MessageBox.Show(this,"Clear all pulses on "+selected+"?","ARTIQ",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
                next.Pulses.RemoveAll(x=>x.Device==selected);
            } else if(action=="add") {
                for(int i=0;i<(int)repeat.Value;i++) {
                    var item=b.Copy();
                    item.StartNs+=i*(b.WidthNs+(long)gap.Value);
                    next.Pulses.Add(item);
                }
            } else {
                if(steps.CurrentRow==null) throw new Exception("Select a pulse.");
                int index=current.Pulses.IndexOf((Burst)steps.CurrentRow.Tag);
                if(action=="update") next.Pulses[index]=b;
                else next.Pulses.RemoveAt(index);
            }
            next.Check();
            current.Pulses=next.Pulses;
            SelectOutput();
            foreach(DataGridViewRow row in steps.Rows)
                if(((Burst)row.Tag).StartNs==b.StartNs) steps.CurrentCell=row.Cells[0];
        }
        internal void Override(string key,Burst value) {
            if(value==null)forced.Remove(key);
            else {
                var b=db.Channels.Single(x=>x.Hardware==key);
                string type=db.Devices[b.Device].Kind;
                if(type=="TTLInOut" || type!=value.Kind || b.Device!=value.Device)
                    throw new InvalidOperationException("Not a mapped output.");
                forced[key]=value;
            }
            UpdatePreview();
        }
        internal void ReleaseAll() {
            forced.Clear();UpdatePreview();
            if(ResetOverrides!=null)ResetOverrides();
        }
        void UpdatePreview() {
            foreach(DataGridViewRow row in channels.Rows) {
                Burst b;
                bool active=forced.TryGetValue((string)row.Tag,out b);
                row.Cells[2].Value=active?(b.WidthNs==0?"OFF":"ON"):"—";
                row.Cells[2].Style.BackColor=active?Color.PeachPuff:Color.White;
            }
            var keys=channels.Rows.Cast<DataGridViewRow>().Select(r=>(string)r.Tag).ToList();
            string missing=String.Join(", ",current.Pulses.Select(p=>p.Device).Distinct().Except(keys));
            status.ForeColor=HasOverrides || missing!=""?Color.Firebrick:SystemColors.ControlText;
            status.Text=error!=""?error:keys.Count==0?
                "ARTIQ Hardware Configuration → Add Channels... → Save Local Settings. TTLOut and DDS are waveform outputs. TTLInOut is a trigger input.":
                (missing!=""?"Missing channels: "+missing+". Restore bindings or remove the group. ":
                current.Pulses.Count+" pulses   |   "+current.Length+" ns   |   "+(HasOverrides?"Override active. Release before export.":"Offline preview"))+
                "\nDDS retuning requires an RF-off gap for SPI. Save SettingsData to keep the library. Python export does not run hardware.";
            ResizeGraph();
            graph.Set(keys,current,forced,selected);
        }
        void Add(bool clone) {
            var next=clone?current.Copy():new ChannelGroup();
            string prefix=clone?current.Name+" copy ":"Group ";
            int i=1;
            while(groups.Any(g=>String.Equals(g.Name,prefix+i,StringComparison.OrdinalIgnoreCase))) i++;
            next.Name=prefix+i;
            groups.Add(next); ShowGroup(next);
        }
        void Rename() {
            string label=name.Text.Trim();
            if(label=="" || groups.Any(x=>x!=current && String.Equals(x.Name,label,StringComparison.OrdinalIgnoreCase)))
                throw new Exception("Enter a unique name.");
            current.Name=label;
            ShowGroup(current);
        }
        void Delete() {
            if(groups.Count<2) throw new Exception("Keep at least one group.");
            if(MessageBox.Show(this,"Delete "+current.Name+"?","ARTIQ",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
            groups.Remove(current); ShowGroup(groups[0]);
        }
        void Save() {
            using(var f=new SaveFileDialog {Filter="Channel groups|*.xml",FileName="ChannelGroups.xml",OverwritePrompt=false})
                if(f.ShowDialog(this)==DialogResult.OK) ChannelGroup.Save(f.FileName,groups);
        }
        void Open() {
            using(var f=new OpenFileDialog {Filter="Channel groups|*.xml"}) {
                if(f.ShowDialog(this)!=DialogResult.OK) return;
                var loaded=ChannelGroup.Load(f.FileName);
                if(MessageBox.Show(this,"Replace the current channel groups and release overrides?","ARTIQ",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
                groups.Clear(); groups.AddRange(loaded);
                ReleaseAll(); ShowGroup(groups[0]);
            }
        }
    }

    internal sealed class LaneView : Control {
        List<string> keys;
        ChannelGroup group;
        Dictionary<string,Burst> overrides;
        string selected;
        public Action<string> SelectLane;
        internal Func<string,int,string> CellLabel;
        const int LeftEdge=133;
        internal List<Binding> Channels;
        internal int RowHeight=36;
        internal long[] Durations=new long[0];
        internal Func<string,bool> LeftEdit;
        internal int ClickColumn=-1;
        internal bool Zoomed;
        internal int ChannelHeight {get{return 26+(Channels==null?0:Channels.Count*RowHeight);}}
        internal Func<string,CheckState> PowerState;
        internal Action<string,bool> SetPower;
        static readonly Font CalFont=new Font("Segoe UI",11F,FontStyle.Regular,GraphicsUnit.Pixel);
        readonly ToolTip calTip=new ToolTip();
        readonly Dictionary<string,CheckBox> switches=new Dictionary<string,CheckBox>();
        internal void SyncPower(){
            if(Channels==null||PowerState==null)return;
            foreach(var key in switches.Keys.Where(k=>!Channels.Any(c=>c.Port<0&&c.Hardware==k)).ToList()){
                switches[key].Dispose();switches.Remove(key);
            }
            for(int i=0;i<Channels.Count;i++){
                if(Channels[i].Port>=0)continue;
                var key=Channels[i].Hardware;
                CheckBox box;
                if(!switches.TryGetValue(key,out box)){
                    box=new CheckBox{Name="Optical_"+key,Text="cal?",AutoCheck=false,Font=CalFont,AccessibleName=key+" optical power calibration",
                        BackColor=SystemColors.Control,ForeColor=Color.DarkSlateGray,UseVisualStyleBackColor=false,Width=56,Height=18};
                    switches.Add(key,box);Controls.Add(box);
                    box.Click+=delegate{
                        try{SetPower(key,PowerState(key)==CheckState.Unchecked);}
                        catch(Exception ex){MessageBox.Show(this,ex.Message,"Optical Power");}
                        if(!box.IsDisposed)box.CheckState=PowerState(key);
                    };
                }
                box.Location=new Point(6,24+i*RowHeight+RowHeight/2-1);
                box.CheckState=PowerState(key);
                calTip.SetToolTip(box,key+" / "+(box.CheckState==CheckState.Indeterminate?"Legacy per-pulse calibration. Click to switch to RF amplitude.":box.Checked?"Normalized optical power (0–1). Clear to use RF amplitude.":"RF amplitude. Check for calibrated optical power (0–1).")+" All groups. Dwell and Override use RF amplitude.");
            }
        }
        internal void FitChannels(Size size){
            if(Channels==null)return;
            RowHeight=Math.Max(PowerState==null?32:42,Math.Min(65,(size.Height-28)/Math.Max(1,Channels.Count)));
            Size=new Size(Math.Max(Zoomed?520:152+130*Durations.Length,size.Width-18),ChannelHeight);SyncPower();Invalidate();
        }
        static readonly StringFormat CellFormat=new StringFormat{LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
        void DrawChannels(Graphics g){
            const int left=151;
            int w=Math.Max(1,Width-left-14);long ns=Math.Max(1,Duration);
            bool columns=!Zoomed&&Durations.Length!=0;
            long[] edges=new long[Durations.Length+1];
            for(int i=0;i<Durations.Length;i++)edges[i+1]=edges[i]+Durations[i];
            Func<long,bool,float> position=(n,endPoint)=>{
                if(!columns)return left+w*(float)(n/(double)ns);
                int index=Array.BinarySearch(edges,endPoint&&n>0?n-1:n);
                if(index<0)index=~index-1;
                while(index<Durations.Length&&Durations[index]==0)index++;
                if(index>=Durations.Length)return left+130*Durations.Length;
                return left+130*index+130*(float)((n-edges[index])/(double)Durations[index]);
            };
            double hovered=(cursor-left)*ns/(double)w;
            if(columns){
                int col=(cursor-left)/130;
                hovered=cursor<left||col>=Durations.Length||Durations[col]==0?-1:edges[col]+(cursor-left-col*130)/130.0*Durations[col];
                w=130*Durations.Length;
                g.DrawString("DDS / DAC",Font,Brushes.Black,6,4);
                for(int j=0;j<Durations.Length;j++){
                    long d=Durations[j];var text=d==0?"Disabled":d>=1000000000?d/1e9+" s":d>=1000000?d/1e6+" ms":d>=1000?d/1e3+" µs":d+" ns";
                    int x=left+j*130;
                    g.DrawString("#"+(j+1)+"   "+text,Font,Brushes.DimGray,x+5,4);
                    if(d==0)g.FillRectangle(SystemBrushes.Control,x,22,130,Height-22);
                    g.DrawLine(Pens.Silver,x,0,x,Height);
                    g.DrawLine(Pens.Silver,x+130,0,x+130,Height);
                }
            }else if(Zoomed){
                g.DrawString("Zoom (ns)",Font,Brushes.Black,6,4);
                for(int j=0;j<=5;j++)g.DrawString((ns*j/5).ToString(),Font,Brushes.DimGray,Math.Min(Width-83,left+w*j/5),4);
            }else g.DrawString("DDS / DAC",Font,Brushes.Black,6,4);
            for(int i=0;i<Channels.Count;i++){
                var channel=Channels[i];string key=channel.Hardware;
                bool dac=channel.Port>=0;
                int y=24+i*RowHeight,h=RowHeight-7;
                var label=channel.Name==channel.Device?key:channel.Name;
                g.FillRectangle(SystemBrushes.Control,0,y,left-2,RowHeight-1);
                g.DrawString(label,Font,SystemBrushes.ControlText,new RectangleF(5,y,left-9,!dac&&PowerState!=null?RowHeight/2:RowHeight),CellFormat);
                bool labeled=!dac&&columns&&CellLabel!=null&&Enumerable.Range(0,Durations.Length).Any(col=>CellLabel(key,col)!=null);
                if(labeled)h-=14;
                float baseline=y+h*(dac?.5f:1)+(labeled?14:0);
                g.DrawLine(Pens.LightGray,left,baseline,left+w,baseline);
                g.DrawLine(Pens.Gainsboro,0,y+RowHeight-1,Width,y+RowHeight-1);
                var list=group.Pulses.Where(p=>p.Device==key).OrderBy(p=>p.StartNs).ToArray();
                if(!dac&&columns&&CellLabel!=null)for(int col=0;col<Durations.Length;col++){
                    string text=CellLabel(key,col);
                    if(text!=null)g.DrawString(text,Font,Brushes.DarkSlateGray,new RectangleF(left+col*130+3,y,123,16),CellFormat);
                }
                Burst hit=null;
                float last=left,previous=baseline;
                double t=hovered;
                foreach(var p in list){
                    float x=position(p.StartNs,false),end=position(p.End,true);
                    bool ram=p.Kind=="TTLOut";
                    float level=baseline-h*(dac?(float)p.Volts/20:ram?.75f:(float)p.Amplitude);
                    if(!dac&&x-last>.01f){g.DrawLine(Pens.Teal,last,previous,last,baseline);previous=baseline;}
                    g.DrawLine(Pens.Teal,x,previous,x,level);g.DrawLine(Pens.Teal,x,level,end,level);
                    if(p.DDS){
                        float phase=y+(labeled?14:0)+h*(.5f-(float)Math.IEEERemainder(p.Degrees,360)/360);
                        g.DrawLine(Pens.SlateBlue,x,phase,Math.Max(end,x+1),phase);
                    }
                    if(t>=p.StartNs&&t<p.End)hit=p;
                    previous=level;last=end;
                }
                if(!dac)g.DrawLine(Pens.Teal,last,previous,last,baseline);
                Burst ov;
                if(overrides.TryGetValue(key,out ov)){
                    float level=baseline-h*(dac?(float)ov.Volts/20:ov.WidthNs==0?0:(float)ov.Amplitude);
                    g.DrawLine(Pens.DarkOrange,left,level,left+w,level);
                    g.DrawString(dac?"Override "+ov.Volts+" V":ov.WidthNs==0?"Override OFF":"Override "+ov.MHz+" MHz / "+ov.Amplitude+" / "+ov.Degrees+"°",Font,Brushes.DarkRed,left+5,y+1);
                }else if(hit!=null){
                    string value=dac?hit.Volts.ToString("G6")+" V":hit.DDS?hit.MHz+" MHz   RF Amplitude "+hit.Amplitude.ToString("G5")+"   "+hit.Degrees.ToString("G5")+"°":"Raman RAM gate";
                    g.FillRectangle(Brushes.White,left+4,y,Math.Min(320,w-4),Font.Height+2);
                    g.DrawString(value,Font,Brushes.Navy,left+5,y+1);
                }else if(list.Length==0&&!labeled&&dac)g.DrawString("Continue",Font,Brushes.Gray,left+5,y+3);
            }
            if(cursor>=left&&cursor<=left+w)g.DrawLine(Pens.SlateGray,cursor,22,cursor,Height);
        }
        public int Mode;
        public long Duration {get;set;}
        int cursor=-1;
        float HeightOf(Burst b) {
            if(b.Kind=="Zotino")return 14+(float)b.Volts*1.4f;
            if(!b.DDS) return 28;
            if(b.Device=="RF0 / phase")return (float)(28*(b.Degrees+180)/360);
            if(b.Device=="RF0 / ASF")return (float)(28*b.Amplitude);
            if(Mode==1) return (float)(28*b.MHz/500);
            if(Mode==2) return (float)(28*(b.Degrees+360)/720);
            return (float)(28*b.Amplitude);
        }
        string Reading(Burst b) {
            if(!b.DDS) return "High";
            if(b.Device=="RF0 / phase")return b.Degrees.ToString("F2")+" deg";
            if(b.Device=="RF0 / ASF")return "RF Amplitude "+b.Amplitude.ToString("F5");
            if(Mode==1) return b.MHz+" MHz";
            if(Mode==2) return b.Degrees+"°";
            return "A "+b.Amplitude;
        }
        public LaneView() {Disposed+=delegate{calTip.Dispose();};DoubleBuffered=true; BackColor=Color.White; ResizeRedraw=true;}
        public void Set(List<string> labels,ChannelGroup next,Dictionary<string,Burst> forced,string active) {
            keys=labels;group=next;overrides=forced;selected=active;Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if(Channels!=null){
                int i=(e.Y-24)/RowHeight;
                ClickColumn=e.X<151||Zoomed?-1:(e.X-151)/130;
                if(e.Y>=24&&i<Channels.Count){
                    string key=Channels[i].Hardware;
                    if(e.Button==MouseButtons.Left&&LeftEdit!=null&&LeftEdit(key))return;
                    SelectLane(key);
                }
                return;
            }
            int index=(e.Y-30)/61;
            if(keys!=null && e.Y>=30 && index<keys.Count) SelectLane(keys[index]);
        }
        protected override void OnMouseMove(MouseEventArgs e) {base.OnMouseMove(e);cursor=e.X;Invalidate();}
        protected override void OnMouseLeave(EventArgs e) {base.OnMouseLeave(e);cursor=-1;Invalidate();}
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            var g=e.Graphics;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            if(Channels!=null&&Channels.Count>0){DrawChannels(g);return;}
            if(keys==null || keys.Count==0) {
                g.DrawString("No output channels selected.\nUse Add Channels in ARTIQ Hardware Configuration.",Font,Brushes.DimGray,14,15);
                return;
            }
            long length=Math.Max(1,Math.Max(Duration,group.Length));
            float w=Width-LeftEdge-38;
            double scale=w/length;
            for(int i=0;i<keys.Count;i++) {
                float y=30+i*61;
                if(keys[i]==selected) g.FillRectangle(Brushes.AliceBlue,0,y,Width,60);
                g.DrawLine(Pens.Gainsboro,0,y+60,Width,y+60);
                g.DrawString(keys[i]=="RF0 / ASF"?"RF0 / RF Amplitude":keys[i],Font,Brushes.Black,new RectangleF(4,y+9,LeftEdge-8,42));
            }
            double unit=length>=1000000000?1e9:length>=1000000?1e6:length>=10000?1e3:1;
            string axis=unit==1e9?"s":unit==1e6?"ms":unit==1e3?"us":"ns";
            int divisions=Math.Max(1,Math.Min(8,(int)w/87));
            for(int i=0;i<=divisions;i++) {
                float x=LeftEdge+i*w/divisions;
                g.DrawLine(Pens.Gainsboro,x,27,x,Height);
                string label=(length*i/(double)divisions/unit).ToString("0.######");
                g.DrawString(label,Font,Brushes.DimGray,Math.Min(Width-g.MeasureString(label,Font).Width-3,x-10),6);
            }
            g.DrawString("Time ("+axis+")",Font,Brushes.DimGray,6,6);
            for(int i=0;i<keys.Count;i++) {
                string key=keys[i];
                float y=30+i*61,baseline=y+51;
                Burst ov;
                bool forced=overrides.TryGetValue(key,out ov);
                using(var pen=new Pen(forced?Color.SlateGray:Color.Teal,forced?1:2)) {
                    bool dac=key.Contains(" / DAC ");bool sampled=dac||key=="RF0 / ASF"||key=="RF0 / phase";
                    if(dac)g.DrawLine(Pens.LightGray,LeftEdge,baseline-14,LeftEdge+w,baseline-14);
                    float last=LeftEdge,previous=baseline;
                    if(key=="RF0 / phase")pen.Color=Color.DarkOrchid;
                    foreach(var b in group.Pulses.Where(x=>x.Device==key).OrderBy(x=>x.StartNs)) {
                        float x=LeftEdge+(float)(b.StartNs*scale), end=LeftEdge+(float)(b.End*scale);
                        float level=baseline-HeightOf(b);
                        if(!sampled||last<x){
                            if(sampled&&!dac)g.DrawLine(pen,last,previous,last,baseline);
                            g.DrawLine(pen,last,baseline,x,baseline);
                            previous=baseline;
                        }
                        g.DrawLine(pen,x,previous,x,level);
                        previous=level;
                        g.DrawLine(pen,x,level,end,level);
                        if(!sampled)g.DrawLine(pen,end,level,end,baseline);
                        if(!forced && b.DDS && end-x>=g.MeasureString(Reading(b),Font).Width)
                            g.DrawString(Reading(b),Font,Brushes.Navy,x,y+2);
                        last=end;
                    }
                    if(sampled&&!dac)g.DrawLine(pen,last,previous,last,baseline);
                    g.DrawLine(pen,last,baseline,LeftEdge+w,baseline);
                }
                if(!forced && cursor>=LeftEdge && cursor<=LeftEdge+w) {
                    double t=(cursor-LeftEdge)/scale;
                    var hit=group.Pulses.FirstOrDefault(b=>b.Device==key && t>=b.StartNs && t<b.End);
                    if(hit!=null) {
                        g.FillRectangle(Brushes.White,LeftEdge,y+1,w,18);
                        g.DrawString(hit.Kind=="Zotino"?hit.Volts.ToString("G6")+" V":hit.DDS?hit.MHz+" MHz    RF Amplitude "+hit.Amplitude+"    "+hit.Degrees+"°":"High",
                            Font,Brushes.Navy,LeftEdge+4,y+2);
                    }
                }
                if(forced) {
                    float level=baseline-(ov.WidthNs==0?0:HeightOf(ov));
                    using(var pen=new Pen(Color.DarkOrange,3)) g.DrawLine(pen,LeftEdge,level,LeftEdge+w,level);
                    g.DrawString(ov.WidthNs==0?"Forced off":ov.DDS?"Forced "+ov.MHz+" MHz  "+ov.Amplitude+"  "+ov.Degrees+"°":"Forced high",
                        Font,Brushes.DarkRed,LeftEdge+3,y+4);
                }
            }
            if(cursor>=LeftEdge && cursor<=LeftEdge+w) {
                g.DrawLine(Pens.DarkSlateGray,cursor,25,cursor,Height);
                g.FillRectangle(Brushes.White,0,0,LeftEdge,24);
                g.DrawString(Math.Round((cursor-LeftEdge)/scale)+" ns",Font,Brushes.Black,6,6);
            }
        }
    }
}
