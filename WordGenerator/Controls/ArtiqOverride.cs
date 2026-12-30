using System;
using System.Linq;
using System.IO;
using DataStructures;
using System.Drawing;
using System.Windows.Forms;

namespace WordGenerator {
    // Reuse the original designer, without NI hotkeys, channel bindings or reDwell.
    public partial class DigitalOverride {
        internal void BindPreview(string title,string tip,bool input,bool active,bool high,Action<bool,bool> change) {
            ContextMenuStrip=null;
            AutoScaleMode=AutoScaleMode.None;
            Width=340;
            label1.TextAlign=ContentAlignment.MiddleLeft;
            // ARTIQ rows have no NI hotkeys. Reserve the right edge for Value.
            Layout+=delegate {
                var right=valueBox.GetPreferredSize(Size.Empty);
                var left=overrideCheck.GetPreferredSize(Size.Empty);
                Height=Math.Max(28,Math.Max(Font.Height,Math.Max(left.Height,right.Height))+10);
                int h=ClientSize.Height;
                int x=ClientSize.Width-10-right.Width;
                int y=x-22-left.Width;
                valueBox.SetBounds(x,(h-right.Height)/2,right.Width,right.Height);
                overrideCheck.SetBounds(y,(h-left.Height)/2,left.Width,left.Height);
                if(!input)label1.SetBounds(5,0,Math.Max(1,y-12),h);
            };
            PerformLayout();
            label1.Text=title;
            toolTip1.SetToolTip(label1,tip);
            overrideCheck.Checked=active;
            valueBox.Checked=high;
            valueBox.Enabled=active;
            if(input) {
                overrideCheck.Visible=valueBox.Visible=false;
                var trigger=new Label{Text="Input  ·  Start trigger only",TextAlign=ContentAlignment.MiddleRight,ForeColor=label1.ForeColor};
                Layout+=delegate {
                    int w=trigger.GetPreferredSize(Size.Empty).Width;
                    trigger.SetBounds(ClientSize.Width-w-10,0,w,ClientSize.Height);
                    label1.SetBounds(5,0,Math.Max(1,trigger.Left-12),ClientSize.Height);
                };
                Controls.Add(trigger);
                return;
            }
            overrideCheck.CheckedChanged+=delegate{valueBox.Enabled=overrideCheck.Checked;change(overrideCheck.Checked,valueBox.Checked);};
            valueBox.CheckedChanged+=delegate{change(overrideCheck.Checked,valueBox.Checked);};
        }
    }
    public partial class AnalogOverride {
        internal void BindPreview(string title,string tip,bool active,decimal voltage,Action<bool,decimal> change) {
            checkBox1.CheckedChanged-=checkBox1_CheckedChanged;
            numericUpDown1.ValueChanged-=numericUpDown1_ValueChanged;
            label1.Text=title; label1.AutoEllipsis=true;
            toolTip1.SetToolTip(label1,tip);
            label2.Text="V:";
            numericUpDown1.Minimum=-10;numericUpDown1.Maximum=9.9997m;
            numericUpDown1.Value=voltage;
            checkBox1.Checked=active;numericUpDown1.Enabled=active;
            checkBox1.CheckedChanged+=delegate{numericUpDown1.Enabled=checkBox1.Checked;change(checkBox1.Checked,numericUpDown1.Value);};
            numericUpDown1.ValueChanged+=delegate{change(checkBox1.Checked,numericUpDown1.Value);};
        }
    }
}
namespace WordGenerator.Artiq {
    internal sealed class OverrideEditor : UserControl {
        readonly ChannelEditor timing;
        readonly Label info=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
        readonly FlowLayoutPanel digital=List(),analog=List(),dds=List();
        internal static FlowLayoutPanel List() {
            return new FlowLayoutPanel {Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
        }
        static GroupBox Section(string title,Control child) {
            var g=new GroupBox{Dock=DockStyle.Fill,Text=title,Padding=new Padding(7)};
            g.Controls.Add(child);return g;
        }
        internal static Panel ChannelLayout(Control digital,Control analog,Control dds,bool idle){
            var wrap=new Panel{Dock=DockStyle.Fill,AutoScroll=true};
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=2,MinimumSize=new Size(825,360)};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,50));layout.RowStyles.Add(new RowStyle(SizeType.Percent,50));
            layout.Controls.Add(Section(idle?"Digital Dwell  ·  TTL":"Digital Overrides  ·  TTL",digital),0,0);
            layout.Controls.Add(Section(idle?"Analog Dwell  ·  Zotino":"Analog Overrides  ·  Zotino",analog),1,0);
            var rf=Section(idle?"DDS Dwell":"DDS Overrides",dds);
            layout.Controls.Add(rf,0,1);layout.SetColumnSpan(rf,2);
            wrap.Controls.Add(layout);
            return wrap;
        }
        internal OverrideEditor(ChannelEditor time) {
            var help=new ToolTip();
            Disposed+=delegate{help.Dispose();};
            help.SetToolTip(release,"Live: clear configured outputs and disconnect. Offline: remove preview values only. Does not restore Dwell.");
            timing=time;Name="artiqOverride";Dock=DockStyle.Fill;
            var top=new Panel{Dock=DockStyle.Top,Height=37};
            top.Controls.Add(info);top.Controls.Add(release);
            var wrap=ChannelLayout(digital,analog,dds,false);
            body=wrap;Controls.Add(wrap);Controls.Add(Commands());Controls.Add(top);Controls.Add(result);Padding=new Padding(8);
            timing.ResetOverrides+=Reload;
            VisibleChanged+=delegate{if(Visible&&!Locked&&!timing.HasOverrides)Reload();};
            Reload();
        }
        readonly CheckBox previewOnly=new CheckBox{Text="Preview only",AutoSize=true,Margin=new Padding(6,7,5,0)};
        string firstKey;
        Burst firstValue;
        NiPlan.EndState baseline;
        Burst Restore(string key){
            Burst value;
            if(baseline!=null&&!baseline.Matches(Storage.sequenceData,timing.Hardware))baseline=null;
            return baseline!=null&&baseline.Levels.TryGetValue(key,out value)?value:null;
        }
        readonly Button off=new Button{Text="All Off",AutoSize=true,Name="allOff"};
        readonly Button release=new Button{Dock=DockStyle.Right,Text="Release All",Width=114};
        readonly Label result=new Label{Dock=DockStyle.Bottom,Height=27,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
        readonly string station=Stations.Active;
        readonly Timer heartbeat=new Timer{Interval=3000};
        readonly System.Collections.Generic.List<string> pending=new System.Collections.Generic.List<string>();
        FastSession session;
        OverridePlan recovery;
        bool busy,transition;
        Panel body;
        internal bool Locked {get{return recovery!=null;}}
        volatile bool disconnecting;
        System.Threading.Tasks.TaskCompletionSource<bool> closing;
        string state="Offline preview";
        Control Commands() {
            var bar=new FlowLayoutPanel{Dock=DockStyle.Top,Height=37,AutoScroll=true,WrapContents=false};
            bar.Controls.AddRange(new Control[]{previewOnly,off,new Label{Text="Uncheck to restore the last confirmed static level (otherwise Off). Release All turns all outputs off.",AutoSize=true,Margin=new Padding(12,7,0,0)}});
            release.Click+=delegate{if(Locked)StopOutputs(true);else timing.ReleaseAll();};
            previewOnly.CheckedChanged+=delegate{Reload();};
            CorePresence.Changed+=Status;
            off.Click+=delegate{StopOutputs(false);};
            heartbeat.Tick+=delegate{if(!busy && session!=null)QueueCommand(FastSession.Ping);};
            Disposed+=delegate{CorePresence.Changed-=Status;heartbeat.Dispose();};

            return bar;
        }
        void Status() {
            if(!Locked){
                bool available=CorePresence.Matches(timing.Hardware);
                state=previewOnly.Checked||timing.HasOverrides?"Offline preview":available?"Core online / ready":"Confirm to connect";
                result.Text=timing.HasOverrides?"Release preview values before live output.":previewOnly.Checked?"Edits stay offline.":"First override connects and resets Core after confirmation. Select Preview only for offline edits.";
            }
            info.ForeColor=Locked?Color.Firebrick:SystemColors.ControlText;
            info.Text=Stations.Caption(station,timing.Hardware)+"    |    "+state+"    |    "+timing.Forced.Count+" overrides";
            body.Enabled=!transition && (!Locked||session!=null);
            previewOnly.Enabled=!Locked&&!timing.HasOverrides;
            off.Enabled=Locked&&!transition;
            release.Enabled=!transition;
            var page=Parent as TabPage;
            var tabs=page==null?null:page.Parent as TabControl;
            if(tabs!=null) {
                foreach(TabPage tab in tabs.TabPages)
                    tab.Enabled=!Locked || tab==page || tab.Name=="Sequence" || tab.Name=="DDS Waveform";
                var host=tabs as StationTabs;
                if(host!=null)host.SetOverrideState(Locked,state);
                page.Text=Locked?"Override (!)":"Override";
            }
        }
        void StartLive(string key,Burst value) {
            if(NiWorker.Active){MessageBox.Show("Wait for the NI shot to finish.");return;}
            if(NiWorker.Overrides()){MessageBox.Show("Another Override is active.");return;}
            var db=timing.Hardware;
            try {
                if(station!=Stations.Active||!File.Exists(HardwareManager.Profile)||Database.Load(HardwareManager.Profile).Render()!=db.Render())
                    throw new InvalidOperationException("Station changed. Reopen Hardware Configuration and confirm the target.");
                var next=new FastSession(db);
                next.Encode(key,value);
                var end=NiWorker.LastOutput(Storage.sequenceData,db);
                string resume="none";
                if(end!=null&&end.Levels.Count!=0){
                    foreach(var entry in end.Levels)next.Encode(entry.Key,entry.Value);
                    resume=String.Join(", ",end.Levels.Select(e=>e.Key+" "+(e.Value.DDS?
                        e.Value.MHz+" MHz / "+e.Value.Amplitude+" / "+db.Dds(e.Value.Device).AttText+" dB":
                        e.Value.Kind=="Zotino"?e.Value.Volts+" V":"HIGH")));
                }
                using(var dialog=new Form{Text="Enable live override - "+station+" / "+next.Snapshot.Host,StartPosition=FormStartPosition.CenterParent,
                    ClientSize=new Size(560,192),MinimizeBox=false,MaximizeBox=false}){
                    var warning=new TextBox{ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Text=
                        "Confirm exclusive access and safe wiring before driving "+key+".\r\n\r\nCore reset interrupts outputs and restarts RF phase. TTL and RF turn off. Zotino DACs go to 0 V.\r\n\r\nRestore confirmed levels except "+key+": "+resume+". Other outputs stay off.\r\nRelease All or closing Cicero turns outputs off.",
                        Dock=DockStyle.Fill,Padding=new Padding(12),ForeColor=Color.Firebrick};
                    var row=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=40,FlowDirection=FlowDirection.RightToLeft};
                    var cancel=new Button{Text="Cancel",DialogResult=DialogResult.Cancel};
                    row.Controls.AddRange(new Control[]{cancel,new Button{Text="Enable live output",AutoSize=true,DialogResult=DialogResult.OK}});
                    dialog.Controls.Add(warning);dialog.Controls.Add(row);
                    dialog.AcceptButton=dialog.CancelButton=cancel;
                    if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                }
                if(station!=Stations.Active||NiWorker.Overrides()||Database.Load(HardwareManager.Profile).Render()!=db.Render())
                    throw new InvalidOperationException("Station or output ownership changed. Retry Override.");
                var clear=new OverridePlan(db,timing.Forced,1,true);
                NiWorker.TakeOver(end,Storage.sequenceData,db);
                recovery=clear;baseline=end;
                firstKey=key;firstValue=value;session=next;transition=true;
                state="Connecting";result.Text="Compiling and initializing Core...";
                timing.ReleaseAll();
                Pump();
            }catch(Exception ex){MessageBox.Show(this,ex.Message,"ARTIQ Override");}
        }
        internal System.Threading.Tasks.Task ReleaseOnExit(){
            if(!Locked)return System.Threading.Tasks.Task.CompletedTask;
            if(closing!=null)return closing.Task;
            // A lost connection must not silently reset a station that may have changed hands.
            if(session==null&&!busy)throw new InvalidOperationException(station+": connection lost. Check outputs and use All Off before closing.");
            closing=new System.Threading.Tasks.TaskCompletionSource<bool>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            var resultTask=closing.Task;
            if(!disconnecting&&session!=null)StopOutputs(true);
            return resultTask;
        }
        void StopOutputs(bool close){
            disconnecting=close;
            baseline=null;
            heartbeat.Stop();
            pending.Clear();
            transition=true;
            state=close?"Disconnecting":"Clearing outputs";
            result.Text="Waiting for Core acknowledgement...";
            QueueCommand(close?FastSession.Close:FastSession.Clear);
        }
        void QueueCommand(string command){
            // Collapse adjacent numeric edits only. Preserve on/off transitions.
            int last=pending.Count-1;
            if(last>=0 && command.StartsWith(pending[last].Split(' ')[0]+" "+pending[last].Split(' ')[1]+" ",StringComparison.Ordinal))
                pending[last]=command;
            else pending.Add(command);
            Status();Pump();
        }
        void Pump(){
            if(busy)return;
            bool start=pending.Count==0;
            string cmd=start?null:pending[0];
            if(!start)pending.RemoveAt(0);
            busy=true;
            var current=session;
            var fallback=recovery;
            var initial=baseline;
            var clock=System.Diagnostics.Stopwatch.StartNew();
            System.Threading.Tasks.Task.Run(()=>{
                try{
                    if(start){
                        current.Start();
                        NiWorker.PendingStep=null;
                        if(initial!=null)foreach(var entry in initial.Levels)
                            if(!disconnecting&&entry.Key!=firstKey)current.Send(current.Encode(entry.Key,entry.Value));
                        if(!disconnecting)current.Send(current.Encode(firstKey,firstValue));
                    }
                    else if(current==null){ArtiqRunner.Send(fallback);NiWorker.PendingStep=null;}
                    else current.Send(cmd);
                    clock.Stop();
                    if(cmd==FastSession.Close&&current!=null)current.Dispose();
                }catch{if(current!=null)current.Dispose();throw;}
            }).ContinueWith(done=>{
                if(IsDisposed||!IsHandleCreated)return;
                BeginInvoke((Action)delegate{
                    busy=false;
                    if(done.IsFaulted){
                        baseline=null;heartbeat.Stop();pending.Clear();session=null;transition=false;
                        disconnecting=false;
                        state="Output state unknown";
                        result.Text="Check hardware. Use All Off to retry a full Core reset.";
                        Status();
                        if(closing!=null){
                            var waiter=closing;closing=null;
                            waiter.TrySetException(done.Exception.GetBaseException());return;
                        }
                        MessageBox.Show(this,done.Exception.GetBaseException().Message,"ARTIQ Override",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                        return;
                    }
                    if(disconnecting&&cmd!=FastSession.Close&&current!=null){
                        Pump();return;
                    }
                    if(start||cmd==FastSession.Close||cmd==FastSession.Clear){
                        transition=false;
                        disconnecting=false;
                        if(cmd==FastSession.Close||current==null){session=null;recovery=null;}
                        state=Locked?"LIVE":"Offline preview";
                        if(start){timing.Override(firstKey,firstValue);Reload();}
                        else timing.ReleaseAll();
                        firstKey=null;firstValue=null;
                        if(Locked)heartbeat.Start();
                    }
                    if(!transition && cmd!=FastSession.Ping)
                        result.Text=(start?"Connected. Edits go live immediately":cmd==FastSession.Clear||cmd==FastSession.Close?"Outputs cleared":"Core acknowledged edit")
                            +"    |    "+clock.Elapsed.TotalMilliseconds.ToString("F2")+" ms";
                    Status();
                    if(!Locked&&closing!=null){
                        var waiter=closing;closing=null;
                        waiter.TrySetResult(true);
                    }
                    if(pending.Count>0)Pump();
                });
            });
        }
        internal static void Hint(Control p,string s) {
            p.Controls.Add(new Label{Text=s,AutoSize=true,Margin=new Padding(7),ForeColor=SystemColors.GrayText});
        }
        static NumericUpDown Num(string label,decimal min,decimal max,double v,int digits,int x) {
            return new NumericUpDown{Name=label,Minimum=min,Maximum=max,DecimalPlaces=digits,Value=(decimal)v,
                Increment=digits==5?.01m:digits==6?.1m:1,Width=120,Left=x,Top=4};
        }
        static Label TextAt(string text,int x,int width) {
            return new Label{Text=text,Left=x,Top=6,Width=width,AutoEllipsis=true,Height=20};
        }
        internal static void Dds(FlowLayoutPanel dds,Binding b,bool active,Burst v,bool idle,Action<Binding,bool,Burst> apply) {
            if(dds.Controls.Count==0) {
                var columns=new Panel{Width=1010,Height=26};
                columns.Controls.AddRange(new Control[]{TextAt("Logical channel",0,145),TextAt("Device",150,112),TextAt(idle?"Dwell?":"Override?",268,78),
                    TextAt("RF on",352,50),TextAt("Frequency (MHz)",405,125),TextAt("Amplitude (0–1)",533,125),TextAt("Phase (deg)",661,120),TextAt("Attenuation (dB)",790,110),TextAt("Max amplitude",905,105)});
                dds.Controls.Add(columns);
            }
            var row=new Panel{Name=b.Device,Width=1010,Height=30,Margin=new Padding(3,0,0,0)};
            var enabled=new CheckBox{Name=idle?"dwell":"override",Left=283,Top=6,Width=24,Checked=active};
            var rf=new CheckBox{Name="rf",Left=360,Top=6,Width=24,Checked=v.WidthNs>0};
            var f=Num("MHz",.000001m,499.999999m,v.MHz,6,405);
            var a=Num("Amplitude",0,(decimal)b.MaxAmplitude,Math.Min(v.Amplitude,b.MaxAmplitude),5,533);
            var p=Num("Phase",-360,360,v.Degrees,3,661);
            var att=new ComboBox{Name="Attenuation",DropDownStyle=ComboBoxStyle.DropDownList,Left=790,Top=4,Width=100,MaxDropDownItems=12};
            for(int i=0;i<=63;i++)att.Items.Add((i*.5).ToString("F1"));
            int initial=(int)(b.AttDb*2);
            att.SelectedIndex=active?(int)(v.Attenuation(b)*2):initial;
            row.Controls.AddRange(new Control[]{TextAt(b.Id+" "+b.Name,0,145),TextAt(b.Device,150,112),enabled,rf,f,a,p,att,TextAt(b.MaxAmplitude.ToString(),905,105)});
            Action state=()=>{
                rf.Enabled=f.Enabled=a.Enabled=p.Enabled=enabled.Checked;att.Enabled=!idle&&enabled.Checked;
                row.BackColor=enabled.Checked?Color.PeachPuff:SystemColors.Control;
            };
            EventHandler edit=delegate {
                if(!enabled.Checked)att.SelectedIndex=initial;
                state(); apply(b,enabled.Checked,new Burst{OverrideAtt=att.SelectedIndex*.5,Kind="AD9910",Device=b.Device,WidthNs=rf.Checked?1:0,
                    MHz=(double)f.Value,Amplitude=(double)a.Value,Degrees=(double)p.Value});
            };
            att.SelectionChangeCommitted+=edit;
            enabled.CheckedChanged+=edit;rf.CheckedChanged+=edit;
            f.ValueChanged+=edit;a.ValueChanged+=edit;p.ValueChanged+=edit;
            state();dds.Controls.Add(row);
        }
        void Set(Binding b,bool enabled,Burst value) {
            if(enabled&&!Locked&&!timing.HasOverrides&&!previewOnly.Checked){
                StartLive(b.Hardware,value);
                if(!Locked)Reload();
                return;
            }
            timing.Override(b.Hardware,enabled?value:null);
            if(session!=null && !transition) {
                try{
                    QueueCommand(session.Encode(b.Hardware,enabled?value:Restore(b.Hardware)));
                    if(!enabled&&IsHandleCreated)BeginInvoke((Action)Reload);
                }
                catch(Exception ex){StopOutputs(false);MessageBox.Show(this,ex.Message,"ARTIQ Override");}
            }
            Status();
        }
        internal void Reload() {
            var db=timing.Hardware;
            foreach(var p in new[]{digital,analog,dds}) {
                p.SuspendLayout();
                while(p.Controls.Count!=0)p.Controls[0].Dispose();
            }
            var ready=!Locked&&db!=null&&!previewOnly.Checked?NiWorker.LastOutput(Storage.sequenceData,db):null;
            if(db!=null)foreach(var b in db.Channels.OrderBy(c=>c.Id)){
                string title=b.Id+" "+b.Name,tip=b.Hardware+"  "+b.Description;
                Burst old;
                bool active=timing.Forced.TryGetValue(b.Hardware,out old);
                if(!active&&(ready==null||!ready.Levels.TryGetValue(b.Hardware,out old)))old=Restore(b.Hardware)??new Burst();
                if(!active&&old.DDS&&(old.MHz<.000001||old.MHz>499.999999))old=new Burst();
                var kind=db.Devices[b.Device].Kind;
                if(kind=="TTLOut"||kind=="TTLInOut") {
                    var colors=Storage.settingsData.DigitalGridColors;
                    var row=new DigitalOverride{Name=b.Device,BackColor=colors==null || colors.Count==0?Color.RoyalBlue:colors[digital.Controls.Count%colors.Count]};
                    row.BindPreview(title,tip,kind=="TTLInOut",active,old.WidthNs>0,
                        (on,high)=>Set(b,on,new Burst{Device=b.Device,Kind=kind,WidthNs=high?1:0}));
                    digital.Controls.Add(row);
                }else if(kind=="Zotino"){
                    var row=new AnalogOverride{Name=b.Hardware};
                    row.BindPreview(title,tip,active,old.Volts,
                        (on,level)=>Set(b,on,new Burst{Device=b.Device,Kind=kind,Volts=level}));
                    analog.Controls.Add(row);
                }else if(kind=="AD9910")Dds(dds,b,active,old,false,Set);
            }
            if(digital.Controls.Count==0)Hint(digital,"Add TTL channels in Hardware Configuration.");
            if(analog.Controls.Count==0)Hint(analog,"Add Zotino DAC channels in Hardware Configuration.");
            if(dds.Controls.Count==0)Hint(dds,"Add DDS channels in Hardware Configuration.");
            foreach(var p in new[]{digital,analog,dds})p.ResumeLayout();
            Status();
        }
    }
}
