using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using System.Drawing;
using DataStructures;
using WordGenerator.Artiq;

namespace WordGenerator.Controls {
    public partial class TimestepEditor {
        ComboBox aq;
        internal void LinkArtiq(){
            if(aq==null){
                aq=new ComboBox{Name="artiqGroup",DropDownStyle=ComboBoxStyle.DropDownList,DropDownWidth=200,FlatStyle=FlatStyle.Popup};
                Controls.Add(aq);
                aq.SetBounds(0,rs232Selector.Bottom+2,Width-2,23);
                aq.DropDown+=delegate{FillArtiq();};
                aq.SelectionChangeCommitted+=delegate{
                    if(aq.Text=="Invalid link")return;
                    var g=aq.SelectedItem as FastGroup;
                    SequenceBook.Assign(stepData,g==null?(aq.SelectedIndex==1&&stepData==Storage.sequenceData.dwellWord()?"@dwell":""):g.Id);
                    NiWorker.Allowed=null;
                    MainClientForm.instance.sequencePage.digitalGrid.forceRepaint();
                    if(SequenceBook.Id(stepData)=="@dwell")BeginInvoke(new Action(()=>MainClientForm.instance.EditFast("@dwell")));
                    aq.BackColor=aq.SelectedIndex>0?Color.FromArgb(221,235,232):SystemColors.Window;
                };
                aq.MouseDown+=delegate(object o,MouseEventArgs e){if(e.Button==MouseButtons.Right)MainClientForm.instance.EditFast(stepData==Storage.sequenceData.dwellWord()?"@dwell":SequenceBook.Id(stepData));};
                toolTip1.SetToolTip(aq,"ARTIQ Group / right-click to edit");
            }
            FillArtiq();
        }
        void FillArtiq(){
            var seq=Storage.sequenceData;
            var id=SequenceBook.Id(stepData);
            aq.Items.Clear();aq.Items.Add("None");
            if(stepData==seq.dwellWord())aq.Items.Add("Dwell");
            else aq.Items.AddRange(SequenceBook.For(seq).Groups.ToArray());
            int index=0;
            if(id!=""){
                index=id=="@dwell"?aq.Items.IndexOf("Dwell"):aq.Items.IndexOf(SequenceBook.For(seq).Groups.FirstOrDefault(x=>x.Id==id)??new FastGroup());
                if(index<0)index=aq.Items.Add("Invalid link");
            }
            aq.SelectedIndex=index;
            aq.BackColor=index==0?SystemColors.Window:aq.Text=="Invalid link"?Color.MistyRose:Color.FromArgb(221,235,232);
        }
        internal Control DragHandle {get{return timeStepNumber;}}
        internal Control RepeatLabel {get{return timestepGroupLoopIndicatorLabel;}}
        internal void ShowRepeat(FastStep step){
            var link=step.Bindings.FirstOrDefault(x=>x.Target=="Repeat");
            double count=step.Repeat;
            if(link!=null){
                try{count=FastStep.Resolve(Storage.sequenceData,link.Variable);}
                catch(Exception){count=Double.NaN;}
            }
            bool valid=count>=1&&count<=4096&&Math.Truncate(count)==count;
            var badge=timestepGroupLoopIndicatorLabel;
            badge.Text=valid?"L"+(int)count:"L?";
            badge.BackColor=valid?Color.FromArgb(228,235,241):Color.LightCoral;
            badge.Visible=count!=1;
            timeStepNumber.Width=count==1?120:52;
            badge.BringToFront();
            toolTip1.SetToolTip(badge,link==null?"Click to edit Repeat":("Repeat / "+link.Variable+" (edit in Variables)"));
        }
        // Use original name, index and enabled controls with a detached TimeStep.
        internal TimestepEditor(FastStep step,int index,Action refresh):this(){
            firstPaint=false;AllowDrop=false;ContextMenuStrip=null;
            Enter-=TimestepEditor_Enter;MouseDown-=TimestepEditor_MouseDown;
            timeStepNumber.MouseDown-=TimestepEditor_MouseDown;
            timestepGroupLoopIndicatorLabel.MouseDown-=TimestepEditor_MouseDown;
            timestepGroupLoopIndicatorLabel.Cursor=Cursors.Hand;
            timestepGroupLoopIndicatorLabel.Location=new Point(58,1);
            foreach(Control c in Controls)c.Visible=false;
            // The ARTIQ grid owns its pixel geometry. Do not rescale these three rows
            // when the detached Cicero header inherits the tab font.
            AutoScaleMode=AutoScaleMode.None;
            Width=130;Height=79;Margin=Padding.Empty;
            stepData.StepEnabled=step.Enabled;
            timestepName.ContextMenuStrip=null;timestepName.Text=step.Name;
            timeStepNumber.AutoSize=false;
            toolTip1.SetToolTip(timeStepNumber,"Click to select. Shift: range. Ctrl: toggle. Drag to move, Ctrl + drag to copy. Right-click for commands.");
            timeStepNumber.Text="# "+(index+1);
            timeStepNumber.SetBounds(4,4,52,23);
            timestepName.SetBounds(2,29,125,23);
            enabledButton.SetBounds(2,54,125,24);
            enabledButton.Padding=Padding.Empty;
            enabledButton.ForeColor=Color.White;
            enabledButton.FlatAppearance.BorderSize=0;
            enabledButton.Click-=enabledButton_Click;
            timeStepNumber.Visible=timestepName.Visible=enabledButton.Visible=true;
            layoutEnableButton();ShowRepeat(step);
            timestepName.TextChanged+=delegate{step.Name=timestepName.Text;refresh();};
            enabledButton.Click+=delegate{step.Enabled=stepData.StepEnabled=!stepData.StepEnabled;layoutEnableButton();refresh();};
        }
    }
}
namespace WordGenerator.Artiq {
    internal sealed class SequenceEditor:UserControl {
        // Status only. RunForm expands and removes loop copies on a worker thread.
        internal static string RunLabel(SequenceData current,bool runOpen){
            if(NiWorker.PendingStep!=null)return "Output Now / check held levels";
            if(current==null)return "No sequence";
            if(NiWorker.Allowed==current)return "NI Run enabled";
            if(runOpen||NiWorker.Active)return "Run window active";
            // A closing run may still be cleaning up. Retry on the next UI tick.
            // Never turn a failed read into an unlinked sequence in preflight.
            try{
                foreach(var step in current.TimeSteps){
                    // List.RemoveAt can clear the last slot before advancing its version.
                    if(step==null)return "Updating sequence...";
                    if(SequenceBook.Id(step)!="")return "Confirm on Run";
                }
                return "No linked steps";
            }
            catch(InvalidOperationException){return "Updating sequence...";}
        }
        readonly ChannelEditor time;

        readonly ComboBox groups=Box(150),line=Box(155),input=Box(100);
        readonly TextBox title=new TextBox{Width=130};
        readonly NumericUpDown offset=Num(0,1000000000,100000),width=Num(1,1000000000,10000);
        readonly Label status=new Label{Dock=DockStyle.Bottom,Height=40,Padding=new Padding(4),AutoEllipsis=true};
        sealed class BufferedPanel:Panel { public BufferedPanel(){DoubleBuffered=true;} }
        readonly Panel grid=new BufferedPanel{Dock=DockStyle.Fill,AutoScroll=true},plot=new BufferedPanel{Dock=DockStyle.Fill,AutoScroll=true};
        readonly Panel digital=new BufferedPanel{Dock=DockStyle.Fill,AutoScroll=true,BorderStyle=BorderStyle.FixedSingle,BackColor=SystemColors.Window};
        internal Action<int> AnalogPage;
        internal Action LibraryPage;
        internal Action<FastStep,string> OpenTrain;
        readonly LaneView wave=new LaneView{SelectLane=x=>{}};
        readonly ToolStripMenuItem enable=new ToolStripMenuItem("Enable NI Run...");
        readonly ToolStripMenuItem preload=new ToolStripMenuItem("Preload edits"){CheckOnClick=true};
        readonly Label dwell=new Label{AutoSize=true,Margin=new Padding(6,7,2,0)};
        readonly CheckBox triggerOnly=new CheckBox{Text="Short NI (isolated)",AutoSize=true,Margin=new Padding(5,7,2,0)};
        internal readonly Label Notice=new Label{AutoSize=true,ForeColor=Color.Firebrick,Margin=new Padding(6,7,0,0)};
        internal bool Live;
        FastStep focus;
        FastGroup group;
        bool loading;
        SequenceData seq {get{return Storage.sequenceData;}}
        SequenceBook book {get{return SequenceBook.For(seq);}}
        Database db {get{return time.Hardware;}}
        static ComboBox Box(int w){return new ComboBox{Width=w,DropDownStyle=ComboBoxStyle.DropDownList,DropDownWidth=Math.Max(w,180)};}
        static NumericUpDown Num(long lo,long hi,long value){return new NumericUpDown{Width=112,Minimum=lo,Maximum=hi,Value=value};}
        sealed class CommandBar:FlowLayoutPanel {
            internal CommandBar(){
                Dock=DockStyle.Top;WrapContents=false;AutoScroll=true;Height=36;
            }
            protected override void OnLayout(LayoutEventArgs e){
                base.OnLayout(e);
                if(!Visible||Disposing||IsDisposed)return;
                int width=Padding.Horizontal,height=36;
                foreach(Control item in Controls)if(item.Visible){
                    width+=item.Width+item.Margin.Horizontal;
                    height=Math.Max(height,item.Height+item.Margin.Vertical);
                }
                // Leave the complete button row above the scroll bar on narrow screens.
                int needed=height+(width>Width?SystemInformation.HorizontalScrollBarHeight:0);
                if(Height!=needed)Height=needed;
            }
        }
        static FlowLayoutPanel Bar(){return new CommandBar();}
        static Label L(string text){return new Label{Text=text,AutoSize=true,Margin=new Padding(5,7,2,0)};}
        void Bind(Button b,Action a){b.Click+=delegate{try{a();}catch(Exception e){MessageBox.Show(this,e.Message,"ARTIQ Sequence");}};}
        void Btn(Control bar,string text,Action a){var b=new Button{Text=text,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,MinimumSize=new Size(56,25)};Bind(b,a);bar.Controls.Add(b);}
        void AddStep(){
            if(group==null)NewGroup(false);
            else{Remember();var step=new FastStep();group.Steps.Add(step);SelectOnly(step);RedrawEdit();}
        }
        Button FileMenu(Control bar,string title){
            var button=new Button{Text=title,AutoSize=true};
            var menu=new ContextMenuStrip();
            button.ContextMenuStrip=menu;
            button.Click+=delegate{menu.Show(button,0,button.Height);};
            button.Disposed+=delegate{menu.Dispose();};
            bar.Controls.Add(button);
            return button;
        }
        void FileItem(Button owner,string label,Action run){
            owner.ContextMenuStrip.Items.Add(label,null,delegate{
                try{run();}catch(Exception e){MessageBox.Show(this,e.Message,"ARTIQ");}
            });
        }
        CheckState LevelState(string key){
            var mode=book.PowerModes.SingleOrDefault(x=>x.Device==key);
            if(mode!=null)return mode.Curve==null?CheckState.Unchecked:CheckState.Checked;
            bool legacy=book.Groups.SelectMany(g=>g.Steps).Any(s=>
                s.Cells.Any(c=>c.Device==key&&c.Wave!=null&&c.Wave.OpticalCurve!=null)||
                s.Time!=null&&s.Time.Pulses.Any(b=>b.Device==key&&b.OpticalCurve!=null)||
                s.Rb!=null&&s.Rb.OpticalCurve!=null&&(s.Rb.Paired?s.Rb.AmChannel:SingleQubitRb.Dds)==key||
                s.Raman!=null&&s.Raman.Aom==key&&s.Raman.OpticalCurve!=null);
            return legacy?CheckState.Indeterminate:CheckState.Unchecked;
        }
        void SetPower(string key,bool use){
            if(Live||NiWorker.Active||NiWorker.PendingStep!=null||Application.OpenForms.OfType<RunForm>().Any())
                throw new Exception("Finish the run and release held outputs before changing units.");
            if(!SameStation()&&!String.IsNullOrEmpty(book.Host))throw new Exception("Check the ARTIQ station first.");
            string curve=use?PowerCurve.Load(key):null;
            if(use){
                var cal=new PowerCurve(curve,key,double.NaN,0);
                if(cal.Att!=db.Dds(key).AttDb)throw new Exception("Calibration attenuation does not match "+key+".");
            }
            book.PowerModes.RemoveAll(m=>m.Device==key);
            book.PowerModes.Add(new DdsPowerMode{Device=key,Curve=curve});
            Changed();
            if(status.ForeColor!=Color.Firebrick)status.Text=key+" / All ARTIQ groups now use "+(use?"normalized optical power (0–1)":"RF amplitude")+". Values unchanged. Dwell and Override use RF amplitude.";
        }
        internal SequenceEditor(ChannelEditor t){
            Name="fastSequence";Dock=DockStyle.Fill;time=t;
            wave.PowerState=LevelState;wave.SetPower=SetPower;
            time.ChannelCurve=(key,legacy)=>seq==null?legacy:book.CurveFor(key,legacy);
            Padding=new Padding(3,2,3,2);
            var a=Bar();var b=Bar();var c=Bar();
            triggerBar=b;
            a.Controls.AddRange(new Control[]{L("ARTIQ Group"),groups,title});
            var files=FileMenu(a,"Group files...");
            FileItem(files,"Restore ARTIQ sequence from .set...",()=>{
                if(Live||NiWorker.Active||NiWorker.HasSession||NiWorker.PendingStep!=null||NiWorker.Overrides())throw new Exception("Release ARTIQ outputs first.");
                if(MessageBox.Show(this,"Replace all ARTIQ groups, waveforms, functions, Dwell, trigger mappings and step links with the loaded .set snapshot? Save your .seq first. Check all variables before Run.","Restore ARTIQ",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                ArtiqSettings.Restore(seq);Sync();RefreshLinks();
            });
            FileItem(files,"Import group (.py)...",()=>{
                if(Live||NiWorker.Active)throw new Exception("Finish the current run or override first.");
                var incoming=(FastGroup)ReadPython(true);
                if(incoming==null)return;
                incoming.Append(seq,db,new ShotPlan(),0);
                string basis=incoming.Name;
                for(int i=2;book.Groups.Any(g=>String.Equals(g.Name,incoming.Name,StringComparison.OrdinalIgnoreCase))||new[]{"Dwell","None","Invalid link"}.Contains(incoming.Name);i++)
                    incoming.Name=basis+" ("+i+")";
                if(MessageBox.Show(this,"Add "+incoming.Name+" ("+incoming.Steps.Count+" steps)?\nVariables and Common Waveforms use local names. Review channels, Dwell and trigger timing before Run.","Import Sequence",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
                book.Groups.Add(incoming);group=incoming;focus=null;Changed();Sync(incoming.Id);RefreshLinks();
            });
            FileItem(files,"Export group (.py)...",()=>{
                if(group==null)throw new Exception("Select a group.");
                SavePython(group);
            });
            Btn(a,"New",()=>NewGroup(false));Btn(a,"Duplicate",()=>NewGroup(true));
            Btn(a,"Rename",()=>{
                if(group==null)return;
                string name=title.Text.Trim();
                if(name==""||name=="Dwell"||name=="None"||name=="Invalid link"||book.Groups.Any(g=>g!=group&&String.Equals(g.Name,name,StringComparison.OrdinalIgnoreCase)))throw new Exception("Choose a unique name.");
                group.Name=name;Changed();Sync();RefreshLinks();
            });
            Btn(a,"Delete",()=>{
                if(group==null)return;
                if(seq.TimeSteps.Any(step=>SequenceBook.Id(step)==group.Id))throw new Exception("Remove references from NI Sequence first.");
                if(MessageBox.Show(this,"Delete "+group.Name+"?","ARTIQ",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                book.Groups.Remove(group);Changed();Sync();
            });
            Btn(a,"Add Timestep",AddStep);
            a.Controls.AddRange(new Control[]{undoSteps,redoSteps,selectionLabel});
            Bind(undoSteps,()=>Travel(false));Bind(redoSteps,()=>Travel(true));

            b.Controls.AddRange(new Control[]{L("Rise + delay (ns)"),offset,triggerOnly});
            triggerOnly.CheckedChanged+=delegate{if(!loading&&group!=null){group.TriggerOnly=triggerOnly.Checked;Changed();}};
            b.Controls.AddRange(new Control[]{L("NI output"),line,L("High (ns)"),width,L("Rising input"),input});
            Btn(b,"Map",()=>{
                if(db==null||line.SelectedIndex<1||input.SelectedIndex<1)throw new Exception("Select the dedicated NI line and TTL input.");
                if(book.Dwell.Count>0&&!SameStation())throw new Exception("Dwell belongs to another station. Review the Dwell group first.");
                int id=(int)((Choice)line.SelectedItem).Item;
                book.Output=id;book.Line=NiPlan.LineName(Storage.settingsData.logicalChannelManager.Digitals[id]);
                book.Input=input.Text;SetStation();Changed();Sync();RefreshLinks();
            });
            Btn(b,"Check shot",()=>{var plan=Plan();MessageBox.Show(this,Summary(plan),"NI / ARTIQ preview");});
            Btn(b,"Check list",CheckListDialog);
            var session=Bar();
            var advanced=FileMenu(session,"Advanced...");
            advanced.Name="advancedRun";
            var options=advanced.ContextMenuStrip.Items;
            options.Add(enable);
            enable.Click+=delegate{
                try{
                    if(NiWorker.Allowed==seq){ReleaseResident();return;}
                    Authorize(FindForm(),seq,null,false);
                }catch(Exception ex){MessageBox.Show(this,ex.Message,"ARTIQ");}
            };
            FileItem(advanced,"Prepare...",()=>{
                if(NiWorker.Allowed!=seq)throw new InvalidOperationException("Choose Advanced > Enable NI Run first.");
                PrepareResident();
            });
            options.Add(preload);
            FileItem(advanced,"Release kernel",ReleaseResident);
            options.Add(new ToolStripSeparator());
            FileItem(advanced,"Export shot...",()=>{var p=Plan(true);PythonExport.Save(FindForm(),p.Code);});
            advanced.ContextMenuStrip.Opening+=delegate{
                enable.Text=NiWorker.Allowed==seq?"Disable NI Run":"Enable NI Run...";
                options[1].Enabled=NiWorker.Allowed==seq&&!NiWorker.Active;
                options[3].Enabled=NiWorker.HasSession&&!NiWorker.Active;
            };
            var label=L("");label.Name="runState";
            Action showState=()=>{
                var state=RunLabel(seq,Application.OpenForms.OfType<RunForm>().Any());
                label.Text=NiWorker.PendingStep!=null?state:state+"   |   "+NiWorker.State+(preload.Checked?"   |   Preload on":"");
            };
            var poll=new Timer{Interval=500};
            poll.Tick+=delegate{showState();};
            VisibleChanged+=delegate{poll.Enabled=Visible;if(Visible)showState();};
            Disposed+=delegate{poll.Dispose();};
            var auto=preload;
            var edits=new Timer{Interval=50};
            int seen=0,quiet=0;
            bool uploading=false;
            SequenceData target=null;
            auto.CheckedChanged+=delegate{
                edits.Stop();quiet=0;target=null;
                if(!auto.Checked)return;
                try{
                    if(NiWorker.Allowed!=seq||!NiWorker.HasSession||NiWorker.Active||book.Dwell.Count!=0)
                        throw new InvalidOperationException("Enable NI Run, then Prepare a sequence without Dwell. Edits update disarmed devices only.");
                    target=seq;seen=NiWorker.EditVersion;edits.Start();
                    status.Text="Preload edits on. Variable and compatible DDS edits update the prepared kernel after 150 ms. Run checks again.";
                }catch(Exception e){auto.Checked=false;MessageBox.Show(this,e.Message,"Preload edits");}
            };
            edits.Tick+=async delegate{
                if(uploading)return;
                if(target==null||target!=seq||NiWorker.Allowed!=seq||!NiWorker.HasSession){auto.Checked=false;return;}
                if(NiWorker.Active||Application.OpenForms.OfType<RunForm>().Any()){quiet=0;seen=NiWorker.EditVersion;return;}
                if(seen!=NiWorker.EditVersion){seen=NiWorker.EditVersion;quiet=3;return;}
                if(quiet==0||--quiet!=0)return;
                uploading=true;
                try{
                    var info=await NiWorker.PreloadEdited(target);
                    if(!IsDisposed && auto.Checked&&target==seq&&seen==NiWorker.EditVersion&&NiWorker.Allowed==seq)status.Text="Preloaded / "+info+" / not armed";
                }catch(Exception ex){
                    if(!IsDisposed){auto.Checked=false;NiWorker.Allowed=null;status.Text="Preload stopped. Verify before Run. "+ex.Message;}
                }finally{uploading=false;}
            };
            Disposed+=delegate{edits.Dispose();};

            var releaseNow=new Button{Text="Release Output Now",AutoSize=true,Visible=false,ForeColor=Color.Firebrick};
            Bind(releaseNow,()=>PlayStep(null));session.Controls.Add(releaseNow);
            poll.Tick+=delegate{releaseNow.Visible=NiWorker.PendingStep!=null;};
            session.Controls.Add(Notice);session.Controls.Add(label);

            Controls.Add(session);
            var idleMenu=new ContextMenuStrip();
            idlePanel.ContextMenuStrip=idleMenu;
            idlePanel.Padding=new Padding(6);
            idlePanel.Controls.Add(OverrideEditor.ChannelLayout(idleDigital,idleAnalog,idleDds,true));
            idlePanel.Disposed+=delegate{idleMenu.Dispose();};
            idleMenu.Items.Add("Output Now...",null,delegate{
                try{
                if(!IsIdle||Live)throw new Exception("Release Override and select Dwell first.");
                if(NiWorker.PendingStep!=null)throw new Exception("Release Output Now first.");
                if(NiWorker.Overrides()||time.HasOverrides||NiWorker.Active||book.Dwell.Count==0)throw new Exception("Release overrides and check saved Dwell.");
                var p=NiPlan.Create(seq,Storage.settingsData,db,book,true);
                if(!Confirm("Reset Core and hold these outputs on "+book.Host+"? Confirm exclusive access and safe levels.",book.Dwell))return;
                NiWorker.Allowed=null;Preview();using(var w=new NiWorker(p))w.Start();
                status.Text=NiWorker.PendingStep!=null?"Dwell held. Release Output Now before Run. Closing Cicero also releases these outputs.":"Dwell sent. Check physical levels.";
                }catch(Exception ex){MessageBox.Show(this,ex.Message,"ARTIQ Dwell");}
            });
            Btn(c,"All Off",()=>{
                if(db==null||NiWorker.Active||NiWorker.Overrides())throw new Exception("Release Override and finish the current shot first.");
                var clear=new OverridePlan(db,new Dictionary<string,Burst>(),1,true);
                if(MessageBox.Show(this,"Reset "+clear.Host+" and clear all configured TTL, RF and Zotino outputs? Confirm exclusive access.","All Off",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                NiWorker.Allowed=null;
                try{NiWorker.Release();}catch(Exception e){System.Diagnostics.Trace.WriteLine(e);}
                ArtiqRunner.Send(clear);NiWorker.PendingStep=null;Preview();status.Text="All Off acknowledged. Verify physical levels.";
            });
            c.Controls.Add(dwell);
            var showSetup=new CheckBox{Appearance=Appearance.Button,Text="Trigger",AutoSize=true};
            setupToggle=showSetup;
            showSetup.CheckedChanged+=delegate{b.Visible=!IsIdle&&showSetup.Checked;c.Visible=IsIdle||showSetup.Checked;};
            tools=a.Controls.Cast<Control>().Where(x=>x==title||x is Button&&x.Text!="New"&&x!=files).ToArray();
            idleInfo=L("Initial state   /   No NI trigger   /   Right-click for Output Now");
            a.Controls.Add(idleInfo);
            b.Visible=c.Visible=false;
            session.Controls.Add(showSetup);session.Controls.SetChildIndex(showSetup,0);

            foreach(Control item in b.Controls.Cast<Control>().Where(x=>x.Text=="Check shot"||x.Text=="Check list").ToList()){
                session.Controls.Add(item);session.Controls.SetChildIndex(item,1);
            }
            session.Controls.SetChildIndex(releaseNow,0);


            var help=new ToolTip();
            Disposed+=delegate{help.Dispose();};
            help.SetToolTip(digital,"TTL: Inherit / High / Low");
            help.SetToolTip(offset,"Playback delay from the NI rising edge. Below 10000 ns is experimental. Minimum 5000 ns plus DDS staging.");
            help.SetToolTip(width,"NI high time only. The falling edge does not start playback.");
            help.SetToolTip(line,"Map a dedicated output. Active ARTIQ groups lock its digital row. Unlink the groups to edit conflicts.");
            help.SetToolTip(undoSteps,"Undo timestep insertion, deletion or move (Ctrl+Z).");
            help.SetToolTip(redoSteps,"Redo timestep insertion, deletion or move (Ctrl+Y).");
            enable.ToolTipText="Optional authorization before Run. Disabling releases the kernel.";
            options[1].ToolTipText="Initialize devices and apply Dwell now. Run prepares automatically.";
            options[3].ToolTipText="Stop the resident kernel and disable NI Run. Standalone Dwell may persist.";
            help.SetToolTip(advanced,"Preload, release, manual authorization and export");
            var menu=new ContextMenuStrip();
            menu.Items.Add("Add New Timestep",null,delegate{AddStep();});
            grid.ContextMenuStrip=menu;grid.Disposed+=delegate{menu.Dispose();};
            grid.BackColor=SystemColors.Window;
            grid.BorderStyle=BorderStyle.FixedSingle;
            plot.BorderStyle=BorderStyle.FixedSingle;
            split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Size=new Size(800,540),SplitterDistance=340};
            split.SplitterDistance=200;
            var lower=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Size=new Size(800,320),SplitterDistance=150};
            split.Panel1.Controls.Add(grid);split.Panel2.Controls.Add(lower);lower.Panel1.Controls.Add(plot);lower.Panel2.Controls.Add(digital);plot.Controls.Add(wave);
            bool moving=false;
            Action<Panel,Panel> follow=(from,to)=>{
                if(moving)return;moving=true;
                try{to.AutoScrollPosition=new Point(-from.AutoScrollPosition.X,-to.AutoScrollPosition.Y);}finally{moving=false;}
            };
            grid.Scroll+=delegate{follow(grid,digital);if(!wave.Zoomed)follow(grid,plot);};
            digital.Scroll+=delegate{follow(digital,grid);if(!wave.Zoomed)follow(digital,plot);};
            plot.Scroll+=delegate{if(!wave.Zoomed){follow(plot,grid);follow(plot,digital);}};
            plot.Resize+=delegate{wave.FitChannels(plot.ClientSize);};
            Controls.Add(split);Controls.SetChildIndex(split,0);Controls.Add(idlePanel);Controls.SetChildIndex(idlePanel,0);Controls.Add(c);Controls.Add(b);Controls.Add(a);Controls.Add(status);
            line.SelectionChangeCommitted+=delegate{Changed();status.Text="Click Map to confirm the NI output and TTL input.";};
            input.SelectionChangeCommitted+=delegate{Changed();status.Text="Click Map to confirm the NI output and TTL input.";};
            groups.SelectionChangeCommitted+=delegate{group=groups.SelectedItem as FastGroup;idleBook=group==null?book:null;Draw();};
            offset.ValueChanged+=delegate{offset.BackColor=offset.Value<5000?Color.MistyRose:offset.Value<10000?Color.LemonChiffon:SystemColors.Window;if(!loading&&group!=null){group.OffsetNs=(long)offset.Value;Changed();}};
            width.ValueChanged+=delegate{if(!loading){book.WidthNs=(long)width.Value;Changed();}};
        }
        readonly Panel idlePanel=new Panel{Dock=DockStyle.Fill,BackColor=SystemColors.ControlLightLight,AutoScroll=true};
        readonly FlowLayoutPanel idleDigital=OverrideEditor.List(),idleAnalog=OverrideEditor.List(),idleDds=OverrideEditor.List();
        SplitContainer split;
        FlowLayoutPanel triggerBar;
        CheckBox setupToggle;
        Control[] tools;
        Label idleInfo;
        SequenceBook idleBook;
        bool IsIdle {get{return group==null&&idleBook==book;}}
        bool SameStation(){return db!=null&&book.Station==Stations.Active&&book.Host==OverridePlan.Address(db);}
        void SaveIdle(string key,IdleValue next){
            if(!IsIdle||NiWorker.Active)throw new Exception("Select Dwell after the run finishes.");
            var old=book.Dwell.SingleOrDefault(v=>v.Key==key);
            if(next!=null){
                if(db==null||((book.Output>=0||book.Dwell.Count>0)&&!SameStation()))throw new Exception("Check station and trigger mapping before editing Dwell.");
                var pin=db.Channels.Single(b=>b.Hardware==key);
                if(next.Key!=key||next.Device!=pin.Device||next.Kind!=db.Devices[pin.Device].Kind)throw new Exception("Channel changed. Reopen Dwell.");
                if(next.Kind=="AD9910"){
                    pin.CheckLevel(next.Amplitude);
                    if(!(next.MHz>0&&next.MHz<500&&Math.Abs(next.Degrees)<=360))throw new Exception("Check frequency and phase.");
                }else if(next.Kind=="Zotino"){
                    if(next.Volts< -10||next.Volts>9.9997m)throw new Exception("Check DAC voltage.");
                }else if(next.Kind!="TTLOut")throw new Exception("Output channel required.");
                SetStation();
            }else if(old==null)return;
            else if(book.Dwell.Count==1&&SequenceBook.Id(seq.dwellWord())=="@dwell"){
                if(MessageBox.Show(this,"Remove the last value and unlink Cicero Dwell? Hardware is unchanged.","Dwell",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                SequenceBook.Assign(seq.dwellWord(),"");RefreshLinks();
            }
            if(old!=null)book.Dwell.Remove(old);
            if(next!=null){
                book.Dwell.Add(next);
                var first=seq.dwellWord();
                if(first!=null&&SequenceBook.Id(first)==""){SequenceBook.Assign(first,"@dwell");RefreshLinks();}
            }
            Changed();
        }
        void DrawIdle(){
            var lists=new[]{idleDigital,idleAnalog,idleDds};
            foreach(var list in lists){
                list.SuspendLayout();
                while(list.Controls.Count>0)list.Controls[0].Dispose();
            }
            try{
                var remaining=book.Dwell.ToList();
                var source=book;
                Action<Binding,bool,Burst> store=(pin,use,value)=>{
                    try{
                        if(source!=book)throw new Exception("Reopen Dwell after changing the sequence.");
                        SaveIdle(pin.Hardware,use?new IdleValue{Key=pin.Hardware,Device=pin.Device,Kind=value.Kind,
                            On=value.WidthNs>0,MHz=value.MHz,Amplitude=value.Amplitude,Degrees=value.Degrees,Volts=value.Volts}:null);
                        if(!use&&book.Dwell.Any(v=>v.Key==pin.Hardware))DrawIdle();
                    }catch(Exception ex){DrawIdle();MessageBox.Show(this,ex.Message,"Dwell");}
                };
                bool mapped=db!=null&&((book.Output<0&&book.Dwell.Count==0)||SameStation());
                if(mapped)foreach(var pin in db.Channels.OrderBy(x=>x.Id)){
                    var kind=db.Devices[pin.Device].Kind;
                    var old=remaining.FirstOrDefault(z=>z.Key==pin.Hardware);
                    if(old!=null&&(old.Kind!=kind||old.Device!=pin.Device||kind=="TTLInOut"||
                        kind=="AD9910"&&(!(old.Amplitude>=0&&old.Amplitude<=pin.MaxAmplitude&&Math.Abs(old.Degrees)<=360)||
                        !(old.MHz>=.000001&&old.MHz<=499.999999)&&!(old.MHz==0&&!old.On))||
                        kind=="Zotino"&&(old.Volts< -10||old.Volts>9.9997m)))continue;
                    bool active=old!=null;
                    var title=pin.Id+" "+pin.Name;
                    var tip=pin.Hardware+"   "+pin.Description;
                    if(kind=="TTLOut"||kind=="TTLInOut"){
                        var colors=Storage.settingsData.DigitalGridColors;
                        var row=new DigitalOverride{Name=pin.Device,BackColor=colors==null||colors.Count==0?Color.RoyalBlue:colors[idleDigital.Controls.Count%colors.Count]};
                        row.BindPreview(title,tip,kind=="TTLInOut",active,active&&old.On,
                            (use,high)=>store(pin,use,new Burst{Kind=kind,WidthNs=high?1:0}));
                        foreach(var check in row.Controls.OfType<CheckBox>())check.Text=check.Name=="overrideCheck"?"Dwell?":"High:";
                        idleDigital.Controls.Add(row);
                    }else if(kind=="Zotino"){
                        var row=new AnalogOverride{Name=pin.Hardware};
                        row.BindPreview(title,tip,active,active?old.Volts:0,
                            (use,v)=>store(pin,use,new Burst{Kind=kind,Volts=v,WidthNs=1}));
                        foreach(var check in row.Controls.OfType<CheckBox>())check.Text="Dwell?";
                        idleAnalog.Controls.Add(row);
                    }else if(kind=="AD9910"){
                        var value=active?old.Burst():new Burst{Amplitude=0,MHz=80,WidthNs=0};
                        if(value.MHz==0)value.MHz=80;
                        OverrideEditor.Dds(idleDds,pin,active,value,true,store);
                    }else continue;
                    remaining.Remove(old);
                }
                if(!mapped)OverrideEditor.Hint(idleDigital,"Check station and trigger mapping.");
                if(remaining.Count>0)OverrideEditor.Hint(idleDds,"Check station, channel mapping and limits before use.");
                foreach(var v in remaining){
                    var remove=new Button{Width=580,Height=26,Text="Remove saved value for "+v.Key+" from "+book.Station+"..."};
                    Bind(remove,()=>{if(MessageBox.Show(this,"Remove "+v.Key+"? Hardware is unchanged.","Dwell",MessageBoxButtons.YesNo)==DialogResult.Yes){SaveIdle(v.Key,null);DrawIdle();}});
                    idleDds.Controls.Add(remove);
                }
                if(idleDigital.Controls.Count==0)OverrideEditor.Hint(idleDigital,"Add TTL channels in Hardware Configuration.");
                if(idleAnalog.Controls.Count==0)OverrideEditor.Hint(idleAnalog,"Add Zotino DAC channels in Hardware Configuration.");
                if(idleDds.Controls.Count==0)OverrideEditor.Hint(idleDds,"Add DDS channels in Hardware Configuration.");
            }finally{foreach(var list in lists)list.ResumeLayout();}
        }
        void SetStation(){book.Station=Stations.Active;book.Host=OverridePlan.Address(db);}
        string Describe(List<IdleValue> vals){return vals.Count==0?"No saved values":String.Join("\n",vals.Select(v=>v.Key+"   "+(v.Kind=="Zotino"?v.Volts+" V":!v.On?"Off":v.Kind=="TTLOut"?"High":v.MHz+" MHz   RF Amplitude "+v.Amplitude+"   "+v.Degrees+" deg   "+db.Dds(v.Device).AttText+" dB")));}
        bool Confirm(string message,List<IdleValue> v){return MessageBox.Show(this,message+"\n"+Describe(v),"ARTIQ Dwell",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;}
        void ReleaseResident(){
            preload.Checked=false;NiWorker.Allowed=null;
            NiWorker.Release();Preview();
            status.Text="Kernel released. Verify outputs. Standalone Dwell may persist.";
        }
        internal bool Authorize(IWin32Window window,SequenceData target,RunForm.RunType? mode,bool repeat){
            if(target!=seq||db==null||NiWorker.Active)throw new Exception("Check the active sequence, station and current run.");
            ValidateMapping();
            var rendered=db.Render();
            if(Database.Load(HardwareManager.Profile).Render()!=rendered)throw new Exception("The station file changed. Reopen ARTIQ Hardware Configuration and verify the mapping.");
            var sample=seq;
            string scope="Manual authorization. No output until Prepare or Run.";
            if(mode.HasValue){
                bool list=mode==RunForm.RunType.Run_Full_List||mode==RunForm.RunType.Run_Continue_List||mode==RunForm.RunType.Run_Random_Order_List;
                int first=mode==RunForm.RunType.Run_Current_Iteration||mode==RunForm.RunType.Run_Continue_List?seq.ListIterationNumber:0;
                int count=seq.Lists.iterationsCount();
                if(first<0||list&&first>=count)throw new Exception("Check list range and current iteration.");
                scope=list?(mode==RunForm.RunType.Run_Random_Order_List?"Random list":"List")+"   #"+first+" to #"+(count-1)+"   ("+(count-first)+" iterations)":
                    "Iteration #"+first+(repeat?"   /   Repeat until stopped":"   /   Single shot");
                if(list)scope+="\r\nPreview of #"+first+" only. All selected points will be checked before loading.";
                sample=NiPlan.ListCopy(seq);NiPlan.ResolveIteration(sample,Storage.settingsData,first);
            }
            var plan=NiPlan.Create(sample,Storage.settingsData,db,SequenceBook.For(sample),residentOnly:true);
            if(plan.Spec==null&&plan.Code==null)throw new Exception("No enabled ARTIQ steps. Review links and disabled steps.");
            var outputs=new SortedSet<string>();
            foreach(var frame in plan.Frames){
                foreach(var pin in frame.Lows)outputs.Add(pin+" / Low");
                foreach(var lane in frame.Group.Pulses.GroupBy(x=>x.Device)){
                    var pulse=lane.First();
                    outputs.Add(lane.Key+(pulse.DDS?" / "+db.Dds(lane.Key).AttText+" dB / peak "+lane.Max(b=>b.Amplitude).ToString("G5"):""));
                }
                if(frame.Ram!=null){outputs.Add(frame.Ram.Aom+" / AOM / "+frame.Ram.AttDb+" dB");outputs.Add(frame.Ram.Eom+" / EOM / 3 dB");}
                if(frame.Rb!=null||frame.Inline.Count>0){outputs.Add(SingleQubitRb.Dds+" / RF0 / "+db.Dds(SingleQubitRb.Dds).AttText+" dB");outputs.Add("ttl4 / marker");}
            }
            using(var dlg=new Form{Name="artiqAuthorization",Text="Confirm NI and ARTIQ control",StartPosition=FormStartPosition.CenterParent,
                   ClientSize=new Size(625,375),FormBorderStyle=FormBorderStyle.FixedDialog,ShowInTaskbar=false,MinimizeBox=false,MaximizeBox=false}){
                var body=new TextBox{Name="scope",Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=SystemColors.Window,
                    Left=12,Top=12,Width=601,Height=215,Text=(scope+"\n\n"+Summary(plan,sample)+"\n\n"+String.Join("\n",outputs)).Replace("\r","").Replace("\n","\r\n")};
                var warn=new Label{Left=14,Top=236,Width=596,Height=80,ForeColor=Color.Firebrick,
                    Text="Confirm exclusive access, channel mapping and safe output levels. Prepare or Run may reset Core and apply Dwell before Atticus. Standalone outputs may persist. Authorization covers this sequence, including future list runs, until disabled or invalidated."};
                var yes=new Button{Name="authorize",Left=294,Top=329,Width=212,Height=32,Text=mode.HasValue?"Enable NI Run and start":"Enable NI Run",DialogResult=DialogResult.Yes};
                var no=new Button{Name="cancel",Left=515,Top=329,Width=96,Height=32,Text="Cancel",DialogResult=DialogResult.Cancel};
                dlg.Controls.AddRange(new Control[]{body,warn,yes,no});dlg.AcceptButton=no;dlg.CancelButton=no;dlg.ActiveControl=no;
                if(dlg.ShowDialog(window)!=DialogResult.Yes)return false;
            }
            ValidateMapping();
            if(target!=seq||NiWorker.Active||db.Render()!=rendered||Database.Load(HardwareManager.Profile).Render()!=rendered)
                throw new Exception("Station or run state changed. Review the sequence again.");
            NiWorker.AuthorizedDb=rendered;NiWorker.Allowed=target;return true;
        }
        void CheckListDialog(){
            ValidateMapping();
            var source=seq;var hardware=db;var settings=Storage.settingsData;
            if(!source.Lists.ListLocked)throw new InvalidOperationException("Lock the lists in Variables first.");
            var timer=System.Diagnostics.Stopwatch.StartNew();
            using(var cancel=new System.Threading.CancellationTokenSource())
            using(var dialog=new Form{Name="checkListProgress",Text="Check ARTIQ list",StartPosition=FormStartPosition.CenterParent,
                    FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ClientSize=new Size(440,118),ShowInTaskbar=false}){
                var message=new Label{Left=12,Top=12,Width=412,Height=25,Text="Checking the list offline. No outputs will be sent."};
                var progress=new ProgressBar{Left=12,Top=40,Width=414,Height=20,Maximum=Math.Max(1,source.Lists.iterationsCount())};
                var stop=new Button{Text="Cancel",Left=331,Top=74,Width=95,Height=30};
                dialog.Controls.AddRange(new Control[]{message,progress,stop});
                bool finished=false;
                Action interrupt=()=>{stop.Enabled=false;message.Text="Cancelling list check...";cancel.Cancel();};
                stop.Click+=delegate{interrupt();};
                dialog.FormClosing+=(o,e)=>{if(!finished){e.Cancel=true;interrupt();}};
                Exception error=null;int n=0,plans=0;
                dialog.Shown+=async delegate{
                    var updates=new Progress<int>(value=>{
                        if(finished||dialog.IsDisposed||cancel.IsCancellationRequested)return;
                        progress.Value=Math.Min(progress.Maximum,value);
                        message.Text="Checked "+value+" / "+progress.Maximum+" iterations. No outputs sent.";
                    });
                    try{
                        n=await System.Threading.Tasks.Task.Run(()=>NiPlan.CheckList(source,settings,hardware,0,cancel.Token,
                            (done,total)=>((IProgress<int>)updates).Report(done),k=>plans=k));
                    }catch(OperationCanceledException){}catch(Exception ex){error=ex;}
                    finally{finished=true;dialog.Close();}
                };
                dialog.ShowDialog(FindForm());
                if(error!=null){status.ForeColor=Color.Firebrick;status.Text="List check failed. "+error.Message;throw error;}
                status.ForeColor=Color.DarkSlateGray;
                status.Text=cancel.IsCancellationRequested?"List check cancelled. No outputs sent.":
                    "ARTIQ: "+plans+" plans for "+n+" iterations checked in "+timer.ElapsedMilliseconds+" ms. No outputs sent.";
            }
        }
        void PrepareResident(){
            ValidateMapping();
            using(var cancel=new System.Threading.CancellationTokenSource())
            using(var dialog=new Form{Text="Prepare ARTIQ",StartPosition=FormStartPosition.CenterParent,
                    FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,
                    ClientSize=new Size(440,105),ShowInTaskbar=false}){
                var message=new Label{Left=14,Top=12,Width=416,Height=39,Text="Preparing devices and applying Dwell. NI is not armed."};
                var button=new Button{Text="Cancel",Left=330,Top=62,Width=95,Height=29};
                dialog.Controls.AddRange(new Control[]{message,button});
                bool finished=false;
                Action stop=()=>{
                    button.Enabled=false;
                    message.Text="Cancelling. Wait for cleanup and verify physical outputs.";
                    cancel.Cancel();
                };
                button.Click+=delegate{stop();};
                dialog.FormClosing+=(sender,e)=>{if(!finished){e.Cancel=true;stop();}};
                Exception error=null;
                string info=null;
                dialog.Shown+=async delegate{
                    try{
                        await System.Threading.Tasks.Task.Run(()=>NiWorker.PrepareOnly(seq,t=>info=t,cancel.Token));
                    }catch(Exception ex){error=ex;}
                    finally{finished=true;dialog.Close();}
                };
                dialog.ShowDialog(FindForm());
                if(error!=null){
                    status.Text="Prepare interrupted. Verify outputs before continuing.";
                    throw new InvalidOperationException(status.Text+" "+error.Message,error);
                }
                status.Text="Prepared / "+info;
            }
        }
        void ValidateMapping(){
            if(NiWorker.PendingStep!=null)throw new Exception("Release Output Now first.");
            if(Live||time.HasOverrides||NiWorker.Overrides())throw new Exception("Use Release All in Override and release offline overrides first.");
            if(seq.TimeSteps.Any(t=>t.StepEnabled&&SequenceBook.Id(t)!=""&&SequenceBook.Id(t)!="@dwell")&&((line.SelectedIndex>0&&(int)((Choice)line.SelectedItem).Item!=book.Output)||(input.SelectedIndex>0&&input.Text!=book.Input)))
                throw new Exception("Click Map to save your NI and TTL selection first.");
        }
        NiPlan Plan(bool export=false){
            ValidateMapping();
            var p=NiPlan.Create(seq,Storage.settingsData,db,book,residentOnly:!export);
            if(p.Spec==null&&p.Code==null)throw new Exception("Assign ARTIQ groups in the main Sequence first.");
            return p;
        }
        string Summary(NiPlan p,SequenceData sampled=null){
            return (p.Frames.Any(f=>f.Offset-f.PreRoll<10000)?"Experimental DMA delay below 10 us. Verify timing before use.\n":"")+
                "NI rising edges: "+p.Frames.Count+"\n"+book.Station+" / "+book.Host+"\n"+(p.Frames.Count==0?"Initial state only / no NI trigger\n":book.Line+" → "+book.Input+"   rising edge / high "+book.WidthNs+" ns\n")+
                ((sampled??seq).TimeSteps.Any(t=>t.StepEnabled&&SequenceBook.Id(t)=="@dwell")?Describe(book.Dwell):"Dwell not selected")+"\n"+
                String.Join("",p.Frames.SelectMany(f=>f.Dac).GroupBy(d=>d.Key).Select(g=>g.Key+" / "+g.Min(d=>d.Value)+" to "+g.Max(d=>d.Value)+" V / last sample held until updated or released\n"))+
                String.Join("\n",p.Frames.Select(f=>f.NiStart+" ns   "+f.Name+(f.Inline.Count>0?" / "+f.Inline.Count+" RF0 pulses / "+f.InlineInfo+(f.ShortTrigger?" / short NI":""):"")+(f.Rb==null?"":" / "+f.Rb.Summary+" / IO4 marker")+"   rising + "+f.Offset+" ns   length "+f.Length+" ns"));
        }
        sealed class Choice {internal object Item;internal string Text;public override string ToString(){return Text;}}
        void NewGroup(bool clone){
            int n=1;while(book.Groups.Any(g=>g.Name=="Group "+n))n++;
            var next=new FastGroup{Name="Group "+n};
            if(clone&&group!=null){next.Steps=group.Steps.Select(s=>s.Copy()).ToList();next.OffsetNs=group.OffsetNs;next.TriggerOnly=group.TriggerOnly;}
            else next.Steps.Add(new FastStep());
            group=next;book.Groups.Add(next);Changed();Sync();RefreshLinks();
        }
        internal void Sync(string id=null){
            loading=true;
            groups.Items.Clear();groups.Items.AddRange(book.Groups.ToArray());groups.Items.Add("Dwell");
            bool chooseIdle=id=="@dwell"||id==null&&IsIdle||book.Groups.Count==0;
            group=book.Groups.FirstOrDefault(g=>g.Id==(id??(group==null?"":group.Id)))??book.Groups.FirstOrDefault();
            if(chooseIdle)group=null;
            idleBook=chooseIdle?book:null;
            groups.SelectedItem=chooseIdle?(object)"Dwell":group;
            line.Items.Clear();input.Items.Clear();line.Items.Add("Select NI line");input.Items.Add("Select TTL");line.SelectedIndex=input.SelectedIndex=0;
            foreach(var kv in Storage.settingsData.logicalChannelManager.Digitals){
                string label=NiPlan.LineName(kv.Value);
                int i=line.Items.Add(new Choice{Item=kv.Key,Text=kv.Key+" "+label});
                if(kv.Key==book.Output&&book.Line==label)line.SelectedIndex=i;
            }
            if(db!=null)foreach(var x in db.Channels.Where(x=>db.Devices[x.Device].Kind=="TTLInOut")){
                int i=input.Items.Add(x.Device);if(x.Device==book.Input)input.SelectedIndex=i;
            }

            width.Value=book.WidthNs;loading=false;Draw();
        }
        void InvalidatePlan(){System.Threading.Interlocked.Increment(ref NiWorker.EditVersion);NiWorker.Allowed=null;}
        void Changed(){InvalidatePlan();Preview();}
        void RedrawEdit(){InvalidatePlan();Draw();}
        void RefreshLinks(){
            MainClientForm.instance?.sequencePage?.digitalGrid?.forceRepaint();
            if(MainClientForm.instance!=null&&MainClientForm.instance.sequencePage!=null)
                foreach(var te in MainClientForm.instance.sequencePage.timeStepsFlowPanel.Controls.OfType<Controls.TimestepEditor>())te.LinkArtiq();
        }
        void DdsChanged(bool compatible){
            var auto=preload;
            if(compatible&&auto!=null&&auto.Checked&&NiWorker.Allowed==seq&&NiWorker.HasSession&&!Application.OpenForms.OfType<RunForm>().Any()&&book.Dwell.Count==0&&!Live){
                System.Threading.Interlocked.Increment(ref NiWorker.EditVersion);
            }else{System.Threading.Interlocked.Increment(ref NiWorker.EditVersion);NiWorker.Allowed=null;}
            Draw();
        }
        void VariablesFor(FastStep step,string prefix=null){
            if(db==null)throw new Exception("Select an ARTIQ station first.");
            using(var dialog=new Form{Text="Cicero Variables / "+step.Name,ClientSize=new Size(760,425),StartPosition=FormStartPosition.CenterParent}){
                var table=new DataGridView{Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,
                    AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,EditMode=DataGridViewEditMode.EditOnEnter};
                table.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Target",ReadOnly=true,SortMode=DataGridViewColumnSortMode.NotSortable});
                var choices=new DataGridViewComboBoxColumn{HeaderText="Cicero variable",FlatStyle=FlatStyle.Popup};
                choices.Items.Add("(manual)");
                // Expand legacy group MHz on a working copy, including lanes outside the current filter.
                var bindings=step.Bindings.ToList();
                var legacy=step.FrequencyVariable;
                var targets=step.Time==null?new string[0]:step.Time.Pulses.Where(p=>p.DDS).Select(p=>p.Device+" / MHz").Distinct().ToArray();
                bool expand=!String.IsNullOrEmpty(legacy)&&targets.Length>0&&(prefix==null||targets.Any(t=>t.StartsWith(prefix,StringComparison.Ordinal)));
                if(expand)foreach(var target in targets)
                    if(!bindings.Any(b=>b.Target==target))bindings.Add(new StepVariable{Target=target,Variable=legacy});
                bool orphan=prefix==null&&!String.IsNullOrEmpty(legacy)&&targets.Length==0;
                foreach(var name in seq.Variables.Select(x=>x.VariableName).Concat(bindings.Select(x=>x.Variable)).Concat(new[]{legacy}).Where(x=>!String.IsNullOrEmpty(x)).Distinct())choices.Items.Add(name);
                table.Columns.Add(choices);
                table.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Current value",ReadOnly=true,SortMode=DataGridViewColumnSortMode.NotSortable});
                table.Columns[0].FillWeight=185;
                Func<string,bool> matches=t=>prefix==null||t.StartsWith(prefix,StringComparison.Ordinal);
                foreach(string key in step.Targets(db).Concat(bindings.Select(x=>x.Target)).Where(matches).Distinct()){
                    var link=bindings.FirstOrDefault(x=>x.Target==key);
                    var v=link==null?null:seq.Variables.FirstOrDefault(x=>x.VariableName==link.Variable);
                    string device=key.Split(new[]{" / "},StringSplitOptions.None)[0];
                    bool power=book.CurveFor(device,key.EndsWith(" / Peak power")||key.EndsWith(" / Power")?"legacy":null)!=null;
                    string label=key.Replace(" / Peak power"," / Peak ASF").Replace(" / Peak ASF",power?" / Peak Optical Power":" / Peak Amplitude")
                        .Replace(" / Power"," / ASF").Replace(" / ASF",power?" / Optical Power":" / RF Amplitude");
                    table.Rows[table.Rows.Add(label,link==null?"(manual)":link.Variable,link==null?"":v==null?"Missing":v.VariableValue.ToString())].Tag=key;
                }
                if(orphan){
                    var rowIndex=table.Rows.Add("Legacy DDS frequency (no DDS group)",legacy,"Select (manual) to remove");
                    var cell=new DataGridViewComboBoxCell();
                    cell.Items.AddRange("(manual)",legacy);cell.Value=legacy;
                    table.Rows[rowIndex].Cells[1]=cell;
                }
                table.CurrentCellDirtyStateChanged+=delegate{if(table.IsCurrentCellDirty)table.CommitEdit(DataGridViewDataErrorContexts.Commit);};
                table.CellValueChanged+=(o,e)=>{
                    if(e.RowIndex<0||e.ColumnIndex!=1)return;
                    var cells=table.Rows[e.RowIndex].Cells;
                    var v=seq.Variables.FirstOrDefault(x=>x.VariableName==(string)cells[1].Value);
                    cells[2].Value=v==null?"":v.VariableValue.ToString();
                };
                var row=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=39,FlowDirection=FlowDirection.RightToLeft};
                var ok=new Button{Text="OK",DialogResult=DialogResult.OK};var cancel=new Button{Text="Cancel",DialogResult=DialogResult.Cancel};
                row.Controls.AddRange(new Control[]{ok,cancel,L("RAM peak amplitude 0-1   Power 0-1   Samples and gap in ticks")});
                dialog.Controls.Add(table);dialog.Controls.Add(row);dialog.CancelButton=cancel;
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                table.EndEdit();
                var next=table.Rows.Cast<DataGridViewRow>().Where(x=>x.Tag!=null&&x.Cells[1].Value!=null&&(string)x.Cells[1].Value!="(manual)")
                    .Select(x=>new StepVariable{Target=(string)x.Tag,Variable=(string)x.Cells[1].Value}).ToList();
                next.AddRange(bindings.Where(b=>!matches(b.Target)));
                bool clearLegacy=expand||orphan&&(string)table.Rows.Cast<DataGridViewRow>().Single(x=>x.Tag==null).Cells[1].Value=="(manual)";
                var changed=step.Bindings.Concat(next).Where(b=>!step.Bindings.Any(t=>t.Variable==b.Variable&&t.Target==b.Target)||!next.Any(t=>t.Variable==b.Variable&&t.Target==b.Target)).ToList();
                if(changed.Count==0&&!clearLegacy)return;
                if(clearLegacy)step.FrequencyVariable="";
                step.Bindings=next;
                DdsChanged(!clearLegacy&&changed.All(b=>b.Target.Contains(" / DDS / ")));
            }
        }
        void SetCell(FastStep step,string key,DdsCell next){
            if(group==null||!group.Steps.Contains(step))throw new Exception("Reopen this step.");
            var previous=step.Cells.FirstOrDefault(c=>c.Device==key);
            var attached=step.Bindings.Where(b=>b.Target.StartsWith(key+" / DDS / ",StringComparison.Ordinal)).ToList();
            if(attached.Count>0&&(next==null||previous==null||previous.Mode!=next.Mode||attached.Any(b=>!next.Parameters().Any(x=>x.Key==b.Target))))
                throw new Exception("Unbind this channel in Variables before replacing or removing it.");
            long oldNs=step.Ns;
            if(next!=null){
                if(step.Rb!=null||step.Raman!=null||step.Time!=null&&step.Time.Pulses.Any(p=>p.Device==key))
                    throw new Exception("This output is already assigned by a group. Clear the conflicting assignment first.");
                var actual=book.ForOutput(next);
                if(next.Mode=="Constant")actual.Pulse(1,db.Dds(key));
                if(next.Mode=="RAM"){
                    if(String.IsNullOrWhiteSpace(next.Name))next.Name="AM + PM";
                    next.Wave.SampleCommon(seq);
                    actual.Wave.SampleCommon(seq);
                    var trace=actual.Wave.ForChannel(key,next.MHz,db.Dds(key));
                    long min=next.Wave.RequiredNs(trace);
                    actual.Pulse(min,db.Dds(key));
                    if(step.Length(seq)<min){
                        long tick=next.Wave.SampleNs,ramNs=trace.Words.Count*tick;
                        string details=key+"\nWaveform including gaps: "+(ramNs-tick)+" ns\nInitial zero sample: "+tick+
                            " ns\nDDS scheduling margin: "+(min-ramNs)+" ns\nMinimum step: "+min+" ns ("+
                            (min/1000m).ToString("0.###")+" µs)\n\nThe waveform duration will not change.\n";
                        if(!String.IsNullOrEmpty(step.DurationVariable))throw new Exception(details+"Increase "+step.DurationVariable+" to at least "+min+" ns.");
                        if(MessageBox.Show(this,details+"Extend this step to "+min+" ns?","DDS Waveform",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                        step.Ns=min;
                    }
                }
            }
            if(previous!=null&&next!=null)step.Cells[step.Cells.IndexOf(previous)]=next;
            else if(previous!=null)step.Cells.Remove(previous);
            else if(next!=null)step.Cells.Add(next);
            DdsChanged(previous!=null&&next!=null&&previous.Mode==next.Mode&&oldNs==step.Ns);
        }
        internal Action<FastStep,DdsCell> OpenCell;
        internal WaveformEditor CellEditor(FastGroup owner,FastStep step,DdsCell draft,Action back){
                var source=seq;
                var value=draft.Copy();
                var prior=step==null?null:step.Cells.SingleOrDefault(c=>c.Device==value.Device);
                bool template=step==null&&book.WaveLibrary.Contains(draft);
                var local=new FastStep{Rb=value.Wave};
                if(step!=null){
                    foreach(var b in step.Bindings.Where(b=>b.Target.StartsWith(value.Prefix+"Segment "))){
                        var target=b.Target.Substring(value.Prefix.Length).Replace("Peak ASF","Peak").Replace("Peak power","Peak").Replace("Scale (deg)","Phase").Replace("Offset (deg)","Offset");
                        local.Bindings.Add(new StepVariable{Target=target,Variable=b.Variable});
                    }
                }
                var resolved=step==null||!step.Bindings.Any(b=>b.Target.StartsWith(value.Prefix))?value:step.ResolveBindings(seq,db).Cells.Single(c=>c.Device==value.Device);
                var editor=new WaveformEditor(local,resolved.Wave,value,db.Dds(value.Device));
                if(step!=null&&step.Bindings.Any(b=>b.Target==value.Prefix+"MHz")){
                    var field=editor.Controls.OfType<NumericUpDown>().First(x=>x.DecimalPlaces==6);
                    field.Enabled=false;field.BackColor=Color.LemonChiffon;
                }
                editor.Back=back;
                editor.Accept=()=>{
                    try{
                        if(source!=seq)throw new Exception("Sequence changed. Reopen the waveform.");
                        value.Wave=editor.Result;
                        if(String.IsNullOrWhiteSpace(value.Name))value.Name="AM + PM";
                        if(step==null){
                            ValidateShape(value);
                            if(template&&!book.WaveLibrary.Contains(draft))throw new Exception("Library entry changed. Reopen the waveform.");
                            if(book.WaveLibrary.Any(c=>c!=draft&&String.Equals(c.Name,value.Name,StringComparison.OrdinalIgnoreCase)))
                                throw new Exception("Name already in use. Choose another name.");
                            if(template)ReplaceShape(draft,value);
                            else book.WaveLibrary.Add(value);
                            draft.Name=value.Name;RefreshShapes();
                        }else{
                            if(!book.Groups.Contains(owner)||!owner.Steps.Contains(step)||step.Cells.SingleOrDefault(c=>c.Device==value.Device)!=prior)
                                throw new Exception("Target changed. Reopen the waveform.");
                            group=owner;
                            SetCell(step,value.Device,value);
                            if(!step.Cells.Contains(value))return;
                        }
                        back();
                    }catch(OperationCanceledException){}catch(Exception ex){MessageBox.Show(editor,ex.Message,"DDS Waveform");}
                };
                return editor;
        }
        void ConstantCell(FastStep step,DdsCell c){
            using(var dialog=new Form{Text=c.Device+"   /   Constant   /   "+db.Dds(c.Device).AttText+" dB   /   Max "+db.Dds(c.Device).MaxAmplitude+"",StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(340,160),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}){
                var inputs=new List<NumericUpDown>();
                foreach(var name in new[]{"Frequency (MHz)",book.CurveFor(c.Device)==null?"RF Amplitude":"Optical Power (0–1)","Phase (deg)"}){
                    int i=inputs.Count;
                    var number=new NumericUpDown{DecimalPlaces=6,Minimum=i==2?-360:i==0?.000001m:0,Maximum=i==2?360:i==0?499.999999m:1,
                        Value=(decimal)(i==0?c.MHz:i==1?c.Amplitude:c.Degrees),Increment=i==1?.01m:1};
                    if(step.Bindings.Any(b=>b.Target==c.Prefix+new[]{"MHz","ASF","deg"}[i])){
                        number.Enabled=false;number.BackColor=Color.LemonChiffon;
                    }
                    number.SetBounds(165,12+i*34,153,26);inputs.Add(number);
                    dialog.Controls.Add(new Label{Text=name,Left=12,Top=15+i*34,Width=150});dialog.Controls.Add(number);
                }
                var ok=new Button{Text="OK",DialogResult=DialogResult.OK,Left=157,Top=120};
                var cancel=new Button{Text="Cancel",DialogResult=DialogResult.Cancel,Left=242,Top=120};
                dialog.Controls.AddRange(new Control[]{ok,cancel});dialog.AcceptButton=ok;dialog.CancelButton=cancel;
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                c.MHz=(double)inputs[0].Value;c.Amplitude=(double)inputs[1].Value;c.Degrees=(double)inputs[2].Value;SetCell(step,c.Device,c);
            }
        }
        void SplitModulation(FastStep step,DdsCell old){
            var owner=group;
            if(owner==null||!owner.Steps.Contains(step)||NiWorker.Active||Live||Application.OpenForms.OfType<RunForm>().Any())
                throw new Exception("Finish the run and release Override before splitting a waveform.");
            if(step.Bindings.Any(b=>b.Target.StartsWith(old.Prefix,StringComparison.Ordinal)))
                throw new Exception("Unbind the source DDS variables before splitting. Bind each output separately afterwards.");
            var target=Box(196);
            var board=db.Devices[old.Device].Get("arguments").Get("cpld_device").Text;
            foreach(var pin in db.Channels.Select(x=>x.Device).Distinct().Where(x=>db.Devices[x].Kind=="AD9910"&&
                db.Devices[x].Get("arguments").Get("cpld_device").Text==board&&
                !step.Cells.Any(c=>c.Device==x)&&!step.Bindings.Any(b=>b.Target.StartsWith(x+" / DDS / ",StringComparison.Ordinal))&&
                (step.Time==null||!step.Time.Pulses.Any(p=>p.Device==x))))target.Items.Add(pin);
            if(target.Items.Count==0)throw new Exception("Choose an unused DDS on the same Urukul. Clear its assignment first.");
            target.SelectedIndex=0;
            using(var dlg=new Form{Text="Split AM / PM",ClientSize=new Size(444,260),StartPosition=FormStartPosition.CenterParent,
                    FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}){
                var carrier=new NumericUpDown{DecimalPlaces=6,Maximum=499.999999m,Minimum=.000001m,Value=(decimal)old.MHz};
                var amplitude=new NumericUpDown{DecimalPlaces=5,Maximum=1,Minimum=0,Increment=.01m};
                var fields=new Control[]{target,carrier,amplitude};
                dlg.Controls.Add(new Label{Left=14,Top=12,Width=410,Text="AO amplitude only   /   "+old.Device+"   /   "+old.MHz+" MHz"});
                for(int i=0;i<3;i++){
                    dlg.Controls.Add(new Label{Left=14,Top=45+34*i,Width=192,Text=new[]{"EO phase only","EO frequency (MHz)","EO RF amplitude"}[i]});
                    fields[i].SetBounds(210,42+34*i,210,26);dlg.Controls.Add(fields[i]);
                }
                var levelLabel=dlg.Controls.OfType<Label>().Single(x=>x.Text=="EO RF amplitude");
                Action updateLevel=()=>levelLabel.Text=book.CurveFor(target.Text)==null?"EO RF amplitude":"EO optical power";
                target.SelectedIndexChanged+=delegate{updateLevel();};updateLevel();
                var ok=new Button{Left=242,Top=218,Width=85,Text="Split"};
                var cancel=new Button{Left=335,Top=218,Width=85,Text="Cancel",DialogResult=DialogResult.Cancel};
                ok.Click+=delegate{
                    if(amplitude.Value<=0){MessageBox.Show(dlg,"Enter a positive EO level.");amplitude.Focus();return;}
                    dlg.DialogResult=DialogResult.OK;
                };
                dlg.Controls.AddRange(new Control[]{ok,cancel,new Label{Left=14,Top=150,Width=414,Height=64,
                    Text="Creates independent copies with matching samples and gaps. EO amplitude is constant during each segment and zero in gaps. Library links are detached. Recheck timing after edits."}});
                dlg.CancelButton=cancel;
                if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                int idx=owner.Steps.IndexOf(step);
                if(owner!=group||idx<0||!step.Cells.Contains(old)||NiWorker.Active||Live)throw new Exception("Reopen the step.");
                var source=old.Copy();
                if(source.FromLibrary)source.Follow(book.WaveLibrary.SingleOrDefault(x=>x.Name==source.LibraryName));
                var pair=source.SplitModulation((string)target.SelectedItem,(double)carrier.Value,(double)amplitude.Value);
                foreach(var c in pair){ValidateShape(c);book.ForOutput(c).Pulse(step.Length(seq),db.Dds(c.Device));}
                var next=step.Copy();next.Cells.RemoveAll(c=>c.Device==old.Device);next.Cells.AddRange(pair);
                var test=new FastGroup{Name=owner.Name,OffsetNs=owner.OffsetNs,Steps=owner.Steps.ToList()};
                test.Steps[idx]=next;
                var frame=new ShotPlan{Offset=test.OffsetNs,Analog=book.Analog,Dwell=book.Dwell};
                frame.Length=test.Append(seq,db,frame,0);BoardBank.Usage(frame,db);
                Remember();owner.Steps[idx]=next;focus=next;DdsChanged(false);
            }
        }
        ContextMenuStrip CellMenu(FastStep step,string key){
            var menu=new ContextMenuStrip();
            var old=step.Cells.FirstOrDefault(x=>x.Device==key);
            menu.Items.Add(key+"   /   "+step.Name).Enabled=false;
            Action<ToolStripItemCollection,string,Action> item=(items,name,run)=>{
                items.Add(name,null,delegate{try{run();}catch(Exception ex){MessageBox.Show(this,ex.Message,"DDS");}});
            };
            if(step.Rb!=null||step.Raman!=null||step.Time!=null&&step.Time.Pulses.Any(b=>b.Device==key)){
                menu.Items.Add("Assigned by group").Enabled=false;
                if(step.Rb!=null)item(menu.Items,"Edit RF0...",()=>EditWave(step));
                else if(step.Raman!=null)menu.Items.Add("Legacy Raman / "+step.Raman.Name+" (read-only)").Enabled=false;
                else {
                    item(menu.Items,"Variables...",()=>VariablesFor(step,key+" / "));
                    item(menu.Items,"Pulse Library...",()=>{LibraryPage();time.SelectDevice(key);});
                }
                return menu;
            }
            item(menu.Items,"Inherit",()=>SetCell(step,key,new DdsCell{Device=key,Mode="Inherit"}));
            item(menu.Items,"Off",()=>SetCell(step,key,new DdsCell{Device=key}));
            item(menu.Items,"Constant...",()=>ConstantCell(step,old!=null&&old.Mode=="Constant"?old.Copy():new DdsCell{Device=key,Mode="Constant"}));
            if(old!=null&&(old.Mode=="RAM"||old.Mode=="Constant"))
                item(menu.Items,"Variables...",()=>VariablesFor(step,old.Prefix));
            if(old!=null&&old.FromLibrary){
                item(menu.Items,"Edit linked waveform...",()=>OpenCell(null,book.WaveLibrary.Single(t=>t.Name==old.LibraryName)));
                item(menu.Items,"Detach as copy",()=>{var copy=old.Copy();copy.LibraryName=null;SetCell(step,key,copy);});
            }else if(old!=null&&old.Mode=="RAM")item(menu.Items,"Save to Library...",()=>SaveShape(old));
            var library=new ToolStripMenuItem("DDS Waveform");
            Action<string,DdsCell> option=(title,source)=>{
                var entry=new ToolStripMenuItem(title);
                library.DropDownItems.Add(entry);
                foreach(bool link in book.WaveLibrary.Contains(source)?new[]{false,true}:new[]{false})
                {
                    bool shared=link;
                    item(entry.DropDownItems,shared?"Link":"Copy",()=>{
                        if(old!=null&&step.Bindings.Any(b=>b.Target.StartsWith(old.Prefix)))throw new Exception("Unbind this channel before replacing the waveform.");
                        var next=source.Copy();next.Device=key;next.LibraryName=shared?source.Name:null;
                        next.Wave.OpticalCurve=null;
                        SetCell(step,key,next);
                    });
                }
            };
            foreach(var entry in book.WaveLibrary)option("Library / "+entry.Name,entry);
            foreach(var owner in book.Groups)foreach(var source in owner.Steps)foreach(var cell in source.Cells.Where(c=>c.Mode=="RAM"))
                option(cell.Name+"   /   "+owner.Name+" / "+source.Name+" / "+cell.Device,cell);
            library.Enabled=library.DropDownItems.Count>0;menu.Items.Add(library);
            if(old==null||!step.Bindings.Any(b=>b.Target.StartsWith(old.Prefix)))
                item(menu.Items,"New Waveform...",()=>OpenCell(step,new DdsCell{Device=key,Name="Gate",Mode="RAM",Wave=InlineDemo.AutoGate()}));
            if(old!=null&&!old.FromLibrary&&old.Mode=="RAM")item(menu.Items,"Edit Waveform...",()=>OpenCell(step,old.Copy()));
            if(old!=null&&old.Mode=="RAM")item(menu.Items,"Split AM / PM...",()=>SplitModulation(step,old));
            if(old!=null)item(menu.Items,"Clear assignment",()=>SetCell(step,key,null));
            return menu;
        }
        readonly DataGridView shapes=new DataGridView{Dock=DockStyle.Fill,ReadOnly=true,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
            MultiSelect=false,RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,BackgroundColor=Color.White};
        readonly ComboBox shapeDevice=Box(145);
        void ValidateShape(DdsCell c){
            if(c==null||c.Mode!="RAM"||c.Wave==null||String.IsNullOrWhiteSpace(c.Name)||c.Name.Length>64||String.IsNullOrWhiteSpace(c.Device))
                throw new Exception("Invalid library entry.");
            c.Wave.SampleCommon(seq);
            if(book.ForOutput(c).Pulse(1000000000,db.Dds(c.Device)).Samples.Length>1022)throw new Exception("Waveform exceeds DDS RAM.");
        }
        IEnumerable<DdsCell> LinkedCells(string name){
            return book.Groups.SelectMany(g=>g.Steps).SelectMany(s=>s.Cells).Where(c=>c.FromLibrary&&c.LibraryName==name);
        }
        void ReplaceShape(DdsCell original,DdsCell next){
            if(NiWorker.Active)throw new Exception("Finish the current run before changing waveforms.");
            var linked=LinkedCells(original.Name).ToList();
            if(linked.Count>0){
                if(original.Name!=next.Name)throw new Exception("Detach linked cells before renaming this waveform.");
                // Verify all target calibrations, bindings and lengths before changing any cell.
                foreach(var owner in book.Groups)foreach(var step in owner.Steps.Where(s=>s.Cells.Any(linked.Contains))){
                    try{
                        var test=step.Copy();
                        foreach(var c in test.Cells.Where(c=>c.LibraryName==original.Name)){
                            c.Follow(next);c.LibraryName=null;
                        }
                        var checkedStep=test.ResolveBindings(seq,db);
                        foreach(var c in checkedStep.Cells.Where(c=>c.Mode=="RAM"&&step.Cells.Any(p=>p.Device==c.Device&&linked.Contains(p))))
                            book.ForOutput(c).Pulse(checkedStep.Length(seq),db.Dds(c.Device));
                    }catch(Exception e){throw new Exception(owner.Name+" / "+step.Name+": "+e.Message);}
                }
                if(MessageBox.Show(this,"Update "+linked.Count+" linked DDS cells? Copies will stay unchanged.","DDS Library",MessageBoxButtons.YesNo)!=DialogResult.Yes)
                    throw new OperationCanceledException("No linked cells were changed.");
            }
            book.WaveLibrary[book.WaveLibrary.IndexOf(original)]=next;
            foreach(var c in linked)c.Follow(next);
            if(linked.Count>0)NiWorker.Allowed=null;
        }
        void SaveShape(DdsCell cell){
            ValidateShape(cell);
            var existing=book.WaveLibrary.FirstOrDefault(c=>String.Equals(c.Name,cell.Name,StringComparison.OrdinalIgnoreCase));
            if(existing!=null){
                if(MessageBox.Show(this,"Replace "+cell.Name+" in the library? Assigned steps keep their copies.","DDS Library",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                ReplaceShape(existing,cell.Copy());
            }else book.WaveLibrary.Add(cell.Copy());
            RefreshShapes();status.Text="Saved "+cell.Name+" in this sequence. Save the main .seq to keep it.";
        }
        internal void RefreshShapes(){
            if(seq==null||shapes.Columns.Count==0)return;
            var selected=shapeDevice.Text;
            shapeDevice.Items.Clear();
            if(db!=null)foreach(var ch in db.Channels.Where(b=>db.Devices[b.Device].Kind=="AD9910"))shapeDevice.Items.Add(ch.Device);
            if(shapeDevice.Items.Count>0)shapeDevice.SelectedIndex=Math.Max(0,shapeDevice.Items.IndexOf(selected));
            var selectedWave=shapes.CurrentRow==null?null:shapes.CurrentRow.Tag as DdsCell;
            shapes.Rows.Clear();
            foreach(var c in book.WaveLibrary){
                var parts=c.Wave.Segments;
                var i=shapes.Rows.Add(c.Name,c.Device,c.MHz,c.Wave.SampleNs,parts.Length,parts.Sum(p=>p.Samples+p.Gap)*c.Wave.SampleNs,book.CurveFor(c.Device,c.Wave.OpticalCurve)==null?"RF Amplitude":"Optical Power");
                shapes.Rows[i].Tag=c;shapes.Rows[i].Cells[0].ToolTipText=c.Device+" / "+c.MHz+" MHz / "+parts.Length+" segments / "+LinkedCells(c.Name).Count()+" links";
            }
            HighlightWave(selectedWave);
        }
        internal void HighlightWave(DdsCell entry){
            if(entry==null)return;
            var row=shapes.Rows.Cast<DataGridViewRow>().FirstOrDefault(x=>((DdsCell)x.Tag).Name==entry.Name);
            if(row!=null)shapes.CurrentCell=row.Cells[0];
        }
        object ReadPython(bool sequence){
            using(var f=new OpenFileDialog{Filter="Python definition|*.py"}){
                if(f.ShowDialog(this)!=DialogResult.OK)return null;
                if(new System.IO.FileInfo(f.FileName).Length>4194304)throw new Exception("Maximum size is 4 MB.");
                return PythonModel.Read(System.IO.File.ReadAllText(f.FileName,new System.Text.UTF8Encoding(false,true)),sequence);
            }
        }
        void EmbedFunctions(SingleQubitRb wave){
            if(wave==null||wave.Segments==null)return;
            foreach(var part in wave.Segments){
                string am=part.Envelope,pm=part.PhaseShape;
                if(am!="Function"&&pm!="Function")continue;
                if(am=="Function"){part.AmFormula=DdsFunction.Resolve(seq,part.AmFormula);am="Formula";}
                if(pm=="Function"){part.PmFormula=DdsFunction.Resolve(seq,part.PmFormula);pm="Formula";}
                part.Shape=WaveSegment.Encode(am,pm);
            }
        }
        DdsCell ExportCell(DdsCell cell){
            var copy=cell.Copy();EmbedFunctions(copy.Wave);return copy;
        }
        void SavePython(object model){
            if(model is FastGroup){
                var g=(FastGroup)model;
                var copy=new FastGroup{Name=g.Name,TriggerOnly=g.TriggerOnly,OffsetNs=g.OffsetNs,Steps=g.Steps.Select(s=>s.Copy()).ToList()};
                foreach(var step in copy.Steps){
                    EmbedFunctions(step.Rb);
                    foreach(var c in step.Cells)EmbedFunctions(c.Wave);
                }
                model=copy;
            }else model=ExportCell((DdsCell)model);
            string source=PythonModel.Write(model);
            if(System.Text.Encoding.UTF8.GetByteCount(source)>4194304)throw new Exception("Maximum size is 4 MB.");
            using(var f=new SaveFileDialog{Filter="Editable Python definition|*.py",FileName=model is FastGroup?"sequence.py":"waveform.py"}){
                if(f.ShowDialog(this)==DialogResult.OK)System.IO.File.WriteAllText(f.FileName,source,new System.Text.UTF8Encoding(false));
            }
        }
        internal static WaveSegment[] ExampleParts(string kind){
            // Illustrative pulse areas for a nominal pi in 48 samples at equal peak.
            double phi=Math.Acos(-.25)*180/Math.PI;
            Func<int,double,WaveSegment> pulse=(n,angle)=>new WaveSegment{Samples=n,Gap=4,Peak=.2,Shape="Constant",Offset=angle};
            var pi=pulse(48,0);var half=pulse(24,0);
            switch(kind){
                case "Gaussian":pi.Shape="Gaussian/Constant";return new[]{pi};
                case "Blackman":pi.Shape="Formula/Constant";pi.AmFormula="0.42-0.5*cos(2*pi*u)+0.08*cos(4*pi*u)";return new[]{pi};
                case "Square":pi.Shape="Square/Constant";return new[]{pi};
                case "X":return new[]{pi};
                case "Y":return new[]{pulse(48,90)};
                case "X/2":return new[]{half};
                case "Y/2":return new[]{pulse(24,90)};
                case "BB1":return new[]{half,pulse(48,phi),pulse(96,3*phi),pulse(48,phi),pulse(24,0)};
                case "SK1":return new[]{pi,pulse(96,phi),pulse(96,-phi)};
                case "CORPSE":return new[]{pulse(112,0),pulse(80,180),pulse(16,0)};
                case "Ramsey":half.Gap=240;return new[]{half,pulse(24,0)};
                case "Spin echo":half.Gap=120;pi.Gap=120;return new[]{half,pi,pulse(24,0)};
                case "CPMG (short RAM)":return Enumerable.Range(0,8).Select(i=>pulse(48,90)).ToArray();
                case "XY16 (short RAM)":case "XY16":return new[]{0,90,0,90,90,0,90,0,180,-90,180,-90,-90,180,-90,180}.Select(deg=>pulse(48,deg)).ToArray();
                case "XY8":return new[]{0,90,0,90,90,0,90,0}.Select(deg=>pulse(48,deg)).ToArray();
                case "Smooth AM + PM":pi.Shape="Formula/Formula";pi.AmFormula="sin(pi*u)^2";pi.PmFormula="sin(2*pi*u)";pi.Phase=90;return new[]{pi};
                default:throw new Exception("Choose a pulse template.");
            }
        }
        internal Action<DdsCell> AppendWave;
        internal Control LibraryControl(){
            var body=new Panel{Name="waveLibrary",Dock=DockStyle.Left,Width=240,Padding=new Padding(3)};
            foreach(var column in new[]{"Name","Source DDS","MHz","Tick (ns)","Segments","Length incl. gaps (ns)","Level"})shapes.Columns.Add(column,column);
            for(int k=1;k<shapes.Columns.Count;k++)shapes.Columns[k].Visible=k==2;
            shapes.Columns[0].HeaderText="Library";shapes.Columns[0].FillWeight=180;
            var bar=Bar();
            bar.WrapContents=true;bar.Height=150;bar.Padding=new Padding(1);
            bar.Controls.Add(L("New on"));bar.Controls.Add(shapeDevice);
            Func<DdsCell> current=()=>{
                if(shapes.CurrentRow==null)throw new Exception("Select a library waveform.");
                return (DdsCell)shapes.CurrentRow.Tag;
            };
            var starter=Box(214);
            starter.Items.AddRange(new[]{"Single pulse","AM + PM (3 segments)","Copy selected","Gaussian","Blackman","Square","X","Y","X/2","Y/2","BB1","SK1","CORPSE","Ramsey","Spin echo","XY8","CPMG (short RAM)","XY16 (short RAM)","Smooth AM + PM"});starter.SelectedIndex=0;
            bar.Controls.Add(starter);
            Btn(bar,"New...",()=>{
                if(shapeDevice.SelectedIndex<0)throw new Exception("Add a DDS channel first.");
                var c=new DdsCell{Device=shapeDevice.Text,Mode="RAM",Name="Gate",Wave=InlineDemo.Gate(0)};
                if(starter.SelectedIndex==1){
                    c.Name="AM + PM";c.Wave.Echo="Gate 16ns";c.Wave.Segments=WaveSegment.Example();
                }else if(starter.SelectedIndex==2){
                    c=current().Copy();c.Name=c.Name+" copy";
                    if(c.Device!=shapeDevice.Text&&c.Wave.OpticalCurve!=null)c.Wave.OpticalCurve=PowerCurve.Load(shapeDevice.Text);
                    c.Device=shapeDevice.Text;
                }
                if(starter.SelectedIndex>=3){
                    c.Name=starter.Text;c.Wave.Segments=ExampleParts(c.Name);
                }
                var basis=c.Name;
                for(int n=2;book.WaveLibrary.Any(t=>String.Equals(t.Name,c.Name,StringComparison.OrdinalIgnoreCase));n++)c.Name=basis+" "+n;
                OpenCell(null,c);
            });
            shapes.KeyDown+=(sender,args)=>{
                if(args.KeyCode!=Keys.Enter||shapes.CurrentRow==null)return;
                args.SuppressKeyPress=true;
                OpenCell(null,current());
            };
            var append=new Button{Text="Append...",AutoSize=true};
            bar.Controls.Add(append);
            append.Click+=delegate{
                var menu=new ContextMenuStrip();
                foreach(var wave in book.WaveLibrary){
                    var source=wave;
                    menu.Items.Add(wave.Name,null,delegate{
                        try{AppendWave(source);}catch(Exception ex){MessageBox.Show(this,ex.Message,"Append segments");}
                    });
                }
                if(menu.Items.Count==0)menu.Items.Add("No saved waveforms").Enabled=false;
                menu.Closed+=delegate{BeginInvoke(new Action(menu.Dispose));};
                menu.Show(append,0,append.Height);
            };
            shapes.CellClick+=(o,e)=>{if(e.RowIndex>=0)try{OpenCell(null,(DdsCell)shapes.Rows[e.RowIndex].Tag);}catch(Exception ex){MessageBox.Show(this,ex.Message);}};
            Btn(bar,"Delete",()=>{
                var c=current();
                if(LinkedCells(c.Name).Any())throw new Exception("Detach the linked DDS cells before deleting "+c.Name+".");
                if(MessageBox.Show(this,"Delete "+c.Name+" from the library? Assigned steps keep their copies.","DDS Library",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes){
                    book.WaveLibrary.Remove(c);RefreshShapes();
                }
            });
            var serializer=new System.Xml.Serialization.XmlSerializer(typeof(List<DdsCell>));
            var files=FileMenu(bar,"Files...");
            FileItem(files,"Import waveform (.py)...",()=>{
                var entry=(DdsCell)ReadPython(false);
                if(entry!=null)SaveShape(entry);
            });
            FileItem(files,"Export waveform (.py)...",()=>{var entry=current();ValidateShape(entry);SavePython(entry);});
            FileItem(files,"Import library (.xml)...",()=>{
                using(var f=new OpenFileDialog{Filter="DDS library|*.xml"}){
                    if(f.ShowDialog(this)!=DialogResult.OK)return;
                    List<DdsCell> entries;
                    using(var xml=System.Xml.XmlReader.Create(f.FileName,new System.Xml.XmlReaderSettings{DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4194304}))
                        entries=(List<DdsCell>)serializer.Deserialize(xml);
                    var names=new HashSet<string>(book.WaveLibrary.Select(x=>x.Name),StringComparer.OrdinalIgnoreCase);
                    foreach(var c in entries){
                        c.LibraryName=null;ValidateShape(c);
                        if(!names.Add(c.Name))throw new Exception("Duplicate name: "+c.Name+". No entries imported.");
                    }
                    book.WaveLibrary.AddRange(entries);RefreshShapes();
                }
            });
            FileItem(files,"Export library (.xml)...",()=>{
                using(var f=new SaveFileDialog{Filter="DDS library|*.xml",FileName="DDS_Library.xml"}){
                    var entries=book.WaveLibrary.Select(ExportCell).ToList();
                    if(f.ShowDialog(this)==DialogResult.OK)using(var stream=System.IO.File.Create(f.FileName))serializer.Serialize(stream,entries);
                }
            });
            body.Controls.Add(shapes);
            body.Controls.Add(new Label{Dock=DockStyle.Top,Height=46,Padding=new Padding(3),Text="Click or press Enter to edit. New on only sets the library preview channel."});
            body.Controls.Add(bar);
            body.VisibleChanged+=delegate{if(body.Visible)RefreshShapes();};
            return body;
        }
        internal void NewExperiment(){
            NewGroup(false);
            group.Steps=InlineDemo.Steps();
            RedrawEdit();
        }
        internal Action<FastGroup,FastStep> OpenWave;
        internal FastGroup Current {get{return group;}}
        void EditWave(FastStep selected){
            OpenWave(group,selected);
        }
        internal WaveformEditor CreateEditor(FastGroup owner,FastStep selected,Action back,string train=null){
            var source=seq;
            var s=selected??new FastStep();
            if(s.Cells.Count>0||s.Time!=null||s.Raman!=null||!String.IsNullOrEmpty(s.FrequencyVariable))
                throw new Exception("Choose a separate step for RF0. This step already uses a group or frequency variable.");
            if(s.Bindings.Any(b=>b.Target!="Repeat"&&(s.Rb==null||!s.Targets(db).Contains(b.Target))))
                throw new Exception("Remove incompatible variable bindings first.");
            var initial=s.ResolveBindings(seq,db).Rb;
            if(train!=null)initial=new SingleQubitRb{Profiles=true,Echo=train+" pi",PiCount=16,SpacingNs=1000000};
            if(initial==null&&owner!=null&&owner.Steps.Count>1)initial=InlineDemo.Gate(0);
            var primary=db.Channels.FirstOrDefault(x=>x.Device==SingleQubitRb.Dds)??db.Channels.FirstOrDefault(x=>db.Devices[x.Device].Kind=="AD9910");
            if(primary==null)throw new Exception("Add DDS channels in Hardware Configuration first.");
            var editor=new WaveformEditor(s,initial,null,primary);
            editor.ConfigureDD(db);
            editor.Back=back;
            editor.Accept=()=>{
                try{
                    if(source!=seq||owner!=null&&(!book.Groups.Contains(owner)||!owner.Steps.Contains(s)))
                        throw new Exception("The target changed. Reopen DDS Waveform.");
                    if(!editor.Result.Inline&&(s.High.Count+s.Low.Count!=0||s.Repeat!=1||owner!=null&&owner.Steps.Any(x=>x!=s&&x.Enabled)))
                        throw new Exception("Select an inline gate or pi train for a multi-step group. Standalone tests need one empty step.");
                    var updated=s.Copy();
                    updated.Rb=editor.Result;
                    var check=book.OutputStep(updated.ResolveBindings(seq,db),db).Rb;
                    check.ValidatePair(db);
                    string output=check.Paired?check.AmChannel:SingleQubitRb.Dds;
                    long minimum=check.RequiredNs(check.ForChannel(output,check.Paired?check.AmMHz:80,db.Dds(output)));
                    if(!String.IsNullOrEmpty(s.DurationVariable)&&s.Length(seq)<minimum)
                        throw new Exception("Increase "+s.DurationVariable+" to at least "+minimum+" ns first.");
                    bool fit=editor.Result.PiOnly&&(s.Rb==null||s.Rb.PiOnly&&s.Ns==initial.RequiredNs(initial.ForChannel(initial.Paired?initial.AmChannel:SingleQubitRb.Dds,initial.Paired?initial.AmMHz:80,db.Dds(initial.Paired?initial.AmChannel:SingleQubitRb.Dds))));
                    if(owner==null){NewGroup(false);s=group.Steps[0];}
                    else group=owner;
                    s.Rb=editor.Result;s.Ns=fit?minimum:Math.Max(s.Ns,minimum);
                    Changed();back();
                }catch(Exception ex){MessageBox.Show(editor,ex.Message,"DDS Waveform");}
            };
            return editor;
        }
        readonly Button undoSteps=new Button{Text="Undo",AutoSize=true},redoSteps=new Button{Text="Redo",AutoSize=true};
        readonly Label selectionLabel=L("");
        readonly HashSet<FastStep> selection=new HashSet<FastStep>();
        readonly List<List<FastStep>> past=new List<List<FastStep>>(),future=new List<List<FastStep>>();
        FastGroup historyGroup;
        SequenceBook historyBook;
        AnalogGroup[] analogHistory=new AnalogGroup[0];
        DdsCell[] waveHistory=new DdsCell[0];
        FastStep anchor;
        List<FastStep> copied=new List<FastStep>();
        List<AnalogGroup> analogCopies=new List<AnalogGroup>();
        SequenceBook clipboardBook;
        void Remember(){
            past.Add(group.Steps.ToList());if(past.Count>40)past.RemoveAt(0);
            future.Clear();
        }
        void Travel(bool redo){
            var from=redo?future:past;
            if(group==null||group!=historyGroup||book!=historyBook||from.Count==0||NiWorker.Active)return;
            if(!analogHistory.SequenceEqual(book.Analog.Groups)||!waveHistory.SequenceEqual(book.WaveLibrary)){Draw();return;}
            (redo?past:future).Add(group.Steps.ToList());
            group.Steps=from.Last();from.RemoveAt(from.Count-1);
            selection.Clear();anchor=null;RedrawEdit();grid.Focus();
        }
        void SelectOnly(FastStep step){selection.Clear();selection.Add(step);anchor=step;}
        void SelectColumn(FastStep step,Keys modifiers){
            if((modifiers&Keys.Shift)!=0&&anchor!=null&&group.Steps.Contains(anchor)){
                int i=group.Steps.IndexOf(anchor),j=group.Steps.IndexOf(step);
                if((modifiers&Keys.Control)==0)selection.Clear();
                selection.UnionWith(group.Steps.GetRange(Math.Min(i,j),Math.Abs(j-i)+1));
            }else if((modifiers&Keys.Control)!=0){
                if(!selection.Add(step))selection.Remove(step);anchor=step;
            }else SelectOnly(step);
            MarkSelection();grid.Focus();
        }
        void MarkSelection(){
            undoSteps.Enabled=past.Count>0;redoSteps.Enabled=future.Count>0;
            selectionLabel.Text=selection.Count>0?selection.Count+" selected":"Shift / Ctrl + click #";
            foreach(var column in grid.Controls.OfType<Panel>()){
                var header=column.Controls.OfType<Controls.TimestepEditor>().FirstOrDefault();
                if(header==null)continue;
                bool picked=selection.Contains(column.Tag as FastStep);
                header.DragHandle.BackColor=picked?SystemColors.Highlight:SystemColors.Control;
                header.DragHandle.ForeColor=picked?SystemColors.HighlightText:SystemColors.ControlText;
            }
        }
        List<FastStep> Block(FastStep s){return selection.Contains(s)?group.Steps.Where(selection.Contains).ToList():new List<FastStep>{s};}
        void CopyStep(FastStep s){
            copied=Block(s).Select(x=>x.Copy()).ToList();clipboardBook=book;
            analogCopies=copied.Select(x=>x.AnalogIndex<0?null:book.Analog.Groups.ElementAtOrDefault(x.AnalogIndex)).ToList();
        }
        void DeleteBlock(FastStep s){
            var block=Block(s);Remember();group.Steps.RemoveAll(block.Contains);
            selection.Clear();anchor=null;RedrawEdit();grid.Focus();
        }
        void PasteBlock(FastStep s,bool after){
            if(clipboardBook!=book||copied.Count==0)return;
            var items=copied.Select(x=>x.Copy()).ToList();
            for(int i=0;i<items.Count;i++){
                if(items[i].AnalogIndex>=0&&(analogCopies[i]==null||(items[i].AnalogIndex=book.Analog.Groups.IndexOf(analogCopies[i]))<0))
                    throw new Exception("Copied analog group is missing.");
                foreach(var cell in items[i].Cells.Where(c=>c.FromLibrary)){
                    var shape=book.WaveLibrary.SingleOrDefault(c=>c.Name==cell.LibraryName);
                    if(shape==null)throw new Exception("Missing linked waveform: "+cell.LibraryName);
                    cell.Follow(shape);
                }
            }
            InsertBlock(items,after?Block(s).Last():Block(s).First(),after,false);
        }
        void Place(FastStep source,FastStep dest,bool after,bool copy){
            var block=Block(source);
            if(copy&&source==dest)dest=after?block.Last():block.First();
            InsertBlock(copy?block.Select(x=>x.Copy()).ToList():block,dest,after,!copy);
        }
        void InsertBlock(List<FastStep> items,FastStep dest,bool after,bool move){
            var list=group.Steps;
            if(!list.Contains(dest)||move&&(items.Contains(dest)||items.Any(x=>!list.Contains(x))))return;
            Remember();
            if(move)list.RemoveAll(items.Contains);
            list.InsertRange(list.IndexOf(dest)+(after?1:0),items);
            selection.Clear();selection.UnionWith(items);anchor=items.First();
            RedrawEdit();grid.Focus();
            var column=grid.Controls.OfType<Panel>().FirstOrDefault(x=>x.Tag==items[0]);
            if(column!=null){grid.ScrollControlIntoView(column);digital.AutoScrollPosition=new Point(-grid.AutoScrollPosition.X,-digital.AutoScrollPosition.Y);if(!wave.Zoomed)plot.AutoScrollPosition=new Point(-grid.AutoScrollPosition.X,-plot.AutoScrollPosition.Y);}
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys key){
            if(group==null||!grid.Focused||NiWorker.Active)return base.ProcessCmdKey(ref msg,key);
            var first=group.Steps.FirstOrDefault(selection.Contains);
            try{
                if(key==(Keys.Control|Keys.Z))Travel(false);
                else if(key==(Keys.Control|Keys.Y))Travel(true);
                else if(key==(Keys.Control|Keys.A)){selection.UnionWith(group.Steps);MarkSelection();}
                else if(first==null)return base.ProcessCmdKey(ref msg,key);
                else if(key==(Keys.Control|Keys.C))CopyStep(first);
                else if(key==(Keys.Control|Keys.V))PasteBlock(first,true);
                else if(key==(Keys.Control|Keys.D))Place(first,first,true,true);
                else if(key==Keys.Delete)DeleteBlock(first);
                else return base.ProcessCmdKey(ref msg,key);
            }catch(Exception ex){MessageBox.Show(this,ex.Message,"ARTIQ Sequence");}
            return true;
        }
        void EditRepeat(FastStep step,Controls.TimestepEditor header){
            if(step.Bindings.Any(x=>x.Target=="Repeat")){VariablesFor(step);return;}
            using(var dialog=new Form{Text="Repeat / "+step.Name,ClientSize=new Size(295,92),FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,MaximizeBox=false,MinimizeBox=false}){
                var count=Num(1,4096,step.Repeat);count.Location=new Point(159,12);
                var ok=new Button{Text="OK",Left=117,Top=53,DialogResult=DialogResult.OK};
                var cancel=new Button{Text="Cancel",Left=201,Top=53,DialogResult=DialogResult.Cancel};
                dialog.Controls.AddRange(new Control[]{new Label{Text="Repeat (1 - 4096)",Left=12,Top=15,AutoSize=true},count,ok,cancel});
                dialog.AcceptButton=ok;dialog.CancelButton=cancel;
                if(dialog.ShowDialog(this)==DialogResult.OK){
                    step.Repeat=(int)count.Value;header.ShowRepeat(step);Changed();
                }
            }
        }
        void StepMenu(Panel panel,Controls.TimestepEditor header,FastStep step){
            var menu=new ContextMenuStrip();
            panel.Disposed+=delegate{menu.Dispose();};
            Action<string,Action> add=(label,fn)=>menu.Items.Add(label,null,delegate{try{fn();}catch(Exception ex){MessageBox.Show(this,ex.Message,"ARTIQ Sequence");}});
            add("Output Now",()=>PlayStep(step));
            menu.Items.Add(new ToolStripSeparator());
            add("Copy step",()=>CopyStep(step));
            add("Paste before",()=>PasteBlock(step,false));
            add("Paste after",()=>PasteBlock(step,true));
            add("Duplicate Timestep",()=>Place(step,step,true,true));
            add("Insert Timestep Before",()=>Place(new FastStep(),step,false,true));
            add("Insert Timestep After",()=>Place(new FastStep(),step,true,true));
            add("Move Left",()=>{int i=group.Steps.IndexOf(Block(step).First());if(i>0)Place(step,group.Steps[i-1],false,false);});
            add("Move Right",()=>{int i=group.Steps.IndexOf(Block(step).Last());if(i+1<group.Steps.Count)Place(step,group.Steps[i+1],true,false);});
            add("Delete",()=>DeleteBlock(step));
            add("Repeat...",()=>EditRepeat(step,header));
            header.RepeatLabel.Click+=delegate{EditRepeat(step,header);};
            header.RepeatLabel.ContextMenuStrip=menu;
            menu.Opening+=delegate{if(!selection.Contains(step)){SelectOnly(step);MarkSelection();}
                bool multi=selection.Count>1;
                menu.Items[0].Enabled=step.Enabled&&!multi;
                menu.Items[2].Text=multi?"Copy "+selection.Count+" timesteps":"Copy step";
                menu.Items[5].Text=multi?"Duplicate selection":"Duplicate Timestep";
                menu.Items[10].Text=multi?"Delete "+selection.Count+" timesteps":"Delete";
                menu.Items[11].Enabled=!multi;
                foreach(ToolStripItem item in menu.Items)if(item.Text=="Pulse source")item.Enabled=!multi;
                menu.Items[3].Enabled=menu.Items[4].Enabled=copied.Count>0&&clipboardBook==book;};
            panel.ContextMenuStrip=header.ContextMenuStrip=header.DragHandle.ContextMenuStrip=menu;
            var handle=header.DragHandle;
            handle.Cursor=Cursors.SizeWE;
            Point start=Point.Empty;
            bool dragged=false;
            handle.MouseDown+=(o,e)=>{start=e.Location;dragged=false;};
            handle.MouseUp+=(o,e)=>{if(!dragged&&e.Button==MouseButtons.Left)SelectColumn(step,ModifierKeys);};
            handle.MouseMove+=(o,e)=>{
                if(e.Button!=MouseButtons.Left||!handle.Capture||Math.Abs(e.X-start.X)<SystemInformation.DragSize.Width/2)return;
                dragged=true;handle.Capture=false;
                handle.DoDragDrop(step,DragDropEffects.Copy|DragDropEffects.Move);
            };
            panel.AllowDrop=true;
            Func<DragEventArgs,bool> right=e=>panel.PointToClient(new Point(e.X,e.Y)).X>=panel.Width/2;
            DragEventHandler over=(o,e)=>{
                var item=e.Data.GetData(typeof(FastStep)) as FastStep;
                bool copy=(e.KeyState&8)!=0;
                if(item==null||!group.Steps.Contains(item)||item==step&&!copy){e.Effect=DragDropEffects.None;return;}
                e.Effect=copy?DragDropEffects.Copy:DragDropEffects.Move;
                handle.Text=(right(e)?"":"< ")+(copy?"Copy":"Move")+(right(e)?" >":"");
                handle.BackColor=Color.FromArgb(221,235,232);
            };
            string labelText=handle.Text;var color=handle.BackColor;
            Action reset=()=>{handle.Text=labelText;handle.BackColor=color;MarkSelection();};
            panel.DragEnter+=over;panel.DragOver+=over;panel.DragLeave+=delegate{reset();};
            panel.DragDrop+=(o,e)=>{
                reset();var item=e.Data.GetData(typeof(FastStep)) as FastStep;
                if(item!=null&&group.Steps.Contains(item))Place(item,step,right(e),(e.KeyState&8)!=0);
            };
        }
        Control Duration(FastStep s){
            var box=new Panel{Name="duration"};
            var unit=Box(47);unit.Left=78;unit.DropDownWidth=60;
            unit.Items.AddRange(new object[]{"ns","µs","ms","s"});unit.SelectedIndex=s.DurationUnit;
            var menu=new ContextMenuStrip();box.Disposed+=delegate{menu.Dispose();};
            box.ContextMenuStrip=unit.ContextMenuStrip=menu;
            var vars=new ToolStripMenuItem("Variable");
            menu.Items.Add("Manual",null,delegate{s.DurationVariable="";RedrawEdit();});
            menu.Items.Add(vars);
            menu.Opening+=delegate{
            vars.DropDownItems.Clear();
            foreach(var v in seq.Variables){
                string name=v.VariableName;
                vars.DropDownItems.Add(new ToolStripMenuItem(name,null,delegate{s.DurationVariable=name;RedrawEdit();}){Checked=name==s.DurationVariable});
            }
            vars.Enabled=vars.DropDownItems.Count!=0;
            };
            box.Controls.Add(unit);
            if(String.IsNullOrEmpty(s.DurationVariable)){
                var n=Num(1,1000000000000,s.Ns);n.Width=78;n.ContextMenuStrip=menu;n.TextAlign=HorizontalAlignment.Right;
                foreach(Control child in n.Controls)child.ContextMenuStrip=menu;
                n.DecimalPlaces=s.DurationUnit*3;n.Minimum=1m/s.UnitScale;n.Value=s.Ns/(decimal)s.UnitScale;n.Maximum=1000000000000m/s.UnitScale;
                n.ValueChanged+=delegate{s.Ns=decimal.ToInt64(n.Value*s.UnitScale);Changed();};
                box.Controls.Add(n);
            }else{
                var label=new Label{Width=78,Height=22,Text=s.DurationVariable,AutoEllipsis=true,BackColor=Color.Khaki,ContextMenuStrip=menu,TextAlign=ContentAlignment.MiddleLeft};
                label.Click+=delegate{menu.Show(label,0,label.Height);};box.Controls.Add(label);
            }
            unit.SelectionChangeCommitted+=delegate{s.DurationUnit=unit.SelectedIndex;RedrawEdit();};
            return box;
        }
        void PlayStep(FastStep step){
            bool release=step==null;
            if(NiWorker.Active||NiWorker.HasSession||Live||!release&&(NiWorker.Overrides()||Application.OpenForms.OfType<RunForm>().Any()))
                throw new Exception("Finish Run, release the resident kernel and use Release All in Override first.");
            if(!release&&NiWorker.PendingStep!=null)throw new Exception("Release Output Now first.");
            if(!release&&(db==null||Database.Load(HardwareManager.Profile).Render()!=db.Render()||
               !String.IsNullOrEmpty(book.Host)&&(book.Host!=OverridePlan.Address(db)||book.Station!=Stations.Active)))
                throw new Exception("Check the selected station and reopen Hardware Configuration.");
            if(!release&&!seq.Lists.ListLocked&&(step.Bindings.Count!=0||!String.IsNullOrEmpty(step.DurationVariable)||!String.IsNullOrEmpty(step.FrequencyVariable))){
                if(MainClientForm.instance!=null)MainClientForm.instance.variablesEditor.tryLockLists();
                if(!seq.Lists.ListLocked)throw new Exception("Lock the variable lists before Output Now.");
            }
            var plan=release?NiWorker.PendingStep:NiPlan.OutputNow(seq,db,step);
            if(plan==null)return;
            string prompt=(release?"Turn OFF the listed outputs?":"Reset Core and play this step once without NI or Dwell? Shared RF boards may be reinitialized.")+
                "\n"+Stations.Active+" / "+OverridePlan.Address(db)+"\n"+plan.Description+"\nConfirm exclusive use and safe loads.";
            if(MessageBox.Show(this,prompt,"ARTIQ Output Now",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            NiWorker.Allowed=null;Preview();
            using(var dialog=new Form{Text="ARTIQ Output Now",StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(480,98),MinimizeBox=false,MaximizeBox=false,ControlBox=false}){
                dialog.Controls.Add(new Label{Dock=DockStyle.Fill,Padding=new Padding(10),Text=(release?"Releasing outputs...":"Compiling and playing one step...")+"\n"+plan.Description});
                Exception failure=null;
                dialog.Shown+=async delegate{
                    try{await System.Threading.Tasks.Task.Run(()=>{using(var worker=new NiWorker(plan))worker.Start();});}
                    catch(Exception ex){failure=ex;}finally{dialog.Close();}
                };
                dialog.ShowDialog(FindForm());
                if(failure!=null){status.Text="Output unknown. Check hardware and release outputs.";throw new Exception(status.Text+" "+failure.Message);}
                status.Text=release?"Output Now released.":plan.Description.Replace("\n","   ");
            }
        }
        static Color DigitalColor(int index){
            var colors=Storage.settingsData.DigitalGridColors;
            return colors==null||colors.Count==0?Color.RoyalBlue:colors[index%colors.Count];
        }
        void Draw(){
            if(historyGroup!=group||historyBook!=book||!analogHistory.SequenceEqual(book.Analog.Groups)||!waveHistory.SequenceEqual(book.WaveLibrary)){
                past.Clear();future.Clear();selection.Clear();anchor=null;historyGroup=group;historyBook=book;
                analogHistory=book.Analog.Groups.ToArray();waveHistory=book.WaveLibrary.ToArray();
            }
            foreach(var x in tools)x.Visible=!IsIdle;
            selectionLabel.Visible=!IsIdle;
            idleInfo.Visible=IsIdle;setupToggle.Visible=!IsIdle;
            triggerBar.Visible=!IsIdle&&setupToggle.Checked;
            dwell.Parent.Visible=IsIdle||setupToggle.Checked;
            split.Visible=!IsIdle;idlePanel.Visible=IsIdle;
            if(IsIdle){focus=null;DrawIdle();Preview();return;}
            focus=null;loading=true;grid.SuspendLayout();digital.SuspendLayout();
            try{BuildColumns();}
            finally{loading=false;grid.ResumeLayout();digital.ResumeLayout();}
            Preview();MarkSelection();
        }
        void BuildColumns(){
            while(digital.Controls.Count!=0)digital.Controls[0].Dispose();
            while(grid.Controls.Count!=0)grid.Controls[0].Dispose();
            triggerOnly.Enabled=group!=null;triggerOnly.Checked=group!=null&&group.TriggerOnly;
            title.Text=group==null?"":group.Name;offset.Enabled=group!=null;
            offset.Value=group==null?0:group.OffsetNs;
            var pins=db==null?new List<Binding>():db.Channels.OrderBy(x=>x.Id).ToList();
            var ttl=pins.Where(x=>db.Devices[x.Device].Kind=="TTLOut").Concat(pins.Where(x=>db.Devices[x.Device].Kind=="TTLInOut")).ToList();

            // Keep saved assignments editable even after a channel is removed or changed to input.
            var outputs=new HashSet<string>(ttl.Where(b=>db.Devices[b.Device].Kind=="TTLOut").Select(b=>b.Device));
            var missing=group==null?new string[0]:group.Steps.SelectMany(s=>s.TtlReferences())
                .Where(key=>!outputs.Contains(key)).Distinct().OrderBy(x=>x).ToArray();
            for(int j=0;j<missing.Length;j++){
                digital.Controls.Add(new Label{Name="missing_"+missing[j],Text=missing[j]+" / Unmapped",Left=2,Top=2+j*23,
                    Width=148,Height=22,BackColor=Color.MistyRose,ForeColor=Color.Firebrick,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true});
            }
            for(int j=0;j<ttl.Count;j++){
                var b=ttl[j];var color=DigitalColor(j);
                digital.Controls.Add(new Label{Name="pin_"+b.Hardware,Text=b.Name+(b.Name==b.Device?"":" / "+b.Device),Left=2,Top=2+(j+missing.Length)*23,Width=148,Height=22,BackColor=color,ForeColor=color.GetBrightness()<.5?Color.White:Color.Black,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(5,0,0,0),AutoEllipsis=true});
            }
            if(group==null)grid.Controls.Add(L("Right-click to add a timestep."));
            else{
                var labels=new List<string>{"Timestep","Name","Enabled","Duration","Analog Group","Channel variables","Preview"};
                if(group.Steps.Any(x=>x.Time!=null||x.Raman!=null||x.Rb!=null))labels.Add("Pulse source");
                for(int j=0;j<labels.Count;j++)grid.Controls.Add(new Label{Text=labels[j],Left=2,Top=4+25*j,Width=148,Height=24,Padding=new Padding(5,0,0,0),AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,BackColor=SystemColors.Control});
                int i=0;
                foreach(var s in group.Steps){
                    int idx=i++;var panel=new Panel{Tag=s,Left=152+idx*130,Width=130,Height=labels.Count*25+6,BackColor=SystemColors.Control};
                    var header=new Controls.TimestepEditor(s,idx,Changed);panel.Controls.Add(header);StepMenu(panel,header,s);
                    Action<Control,int> put=(control,row)=>{control.SetBounds(2,4+25*row,125,24);panel.Controls.Add(control);};
                    put(Duration(s),3);

                    var dac=Box(125);put(dac,4);dac.Items.Add("Continue");dac.Items.AddRange(book.Analog.Groups.ToArray());
                    dac.SelectedIndex=s.AnalogIndex>=dac.Items.Count-1?dac.Items.Add("Invalid group"):s.AnalogIndex+1;
                    dac.SelectionChangeCommitted+=delegate{if(dac.SelectedIndex>book.Analog.Groups.Count)return;s.AnalogIndex=dac.SelectedIndex-1;Changed();};
                    dac.MouseDown+=(o,e)=>{if(e.Button==MouseButtons.Right)AnalogPage(s.AnalogIndex);};
                    bool assigned=s.Time!=null||s.Raman!=null||s.Rb!=null;
                    var sources=new List<Choice>();

                    foreach(var g in time.Library.Where(x=>x.Pulses.Count>0))sources.Add(new Choice{Text=g.Name,Item=g});

                    Action<object> assign=value=>{
                        if(value is ChannelGroup&&((ChannelGroup)value).Pulses.Any(p=>s.High.Contains(p.Device)||s.Low.Contains(p.Device)||s.Bindings.Any(b=>b.Target==p.Device+" / TTL"))){
                            MessageBox.Show(this,"Set conflicting TTL channels to Inherit and remove their variable bindings first.");return;
                        }
                        if(value is ChannelGroup&&((ChannelGroup)value).Pulses.Any(p=>s.Cells.Any(c=>c.Device==p.Device))){
                            MessageBox.Show(this,"Clear conflicting DDS cells first.");Draw();return;
                        }
                        if(s.Rb!=null&&s.Rb.Segments!=null&&MessageBox.Show(this,"Replace this custom waveform?","ARTIQ",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){return;}
                        if((s.Rb!=null||s.Raman!=null)&&s.Bindings.Count>0){
                            MessageBox.Show(this,"Unbind channel variables before replacing the waveform.");return;
                        }
                        if(!String.IsNullOrEmpty(s.FrequencyVariable)||s.Time!=null&&s.Bindings.Any(b=>s.Time.Pulses.Any(p=>p.DDS&&b.Target.StartsWith(p.Device+" / ",StringComparison.Ordinal)))){
                            MessageBox.Show(this,"Open Variables and set the pulse group's DDS bindings to (manual) before replacing this group.");return;
                        }
                        s.Rb=null;
                        s.Time=value is ChannelGroup?((ChannelGroup)value).Copy():null;
                        s.Raman=null;
                        RedrawEdit();
                    };
                    var advanced=new ToolStripMenuItem("Pulse source");
                    foreach(string technique in new[]{"XY16","CPMG"}){
                        var entry=advanced.DropDownItems.Add(technique+"...",null,delegate{OpenTrain(s,technique);});
                        entry.Enabled=!assigned&&s.Cells.Count==0&&String.IsNullOrEmpty(s.FrequencyVariable)&&s.Bindings.All(x=>x.Target=="Repeat");
                        entry.ToolTipText=entry.Enabled?"Pi train with IO4 marker. Choose AM / PM channels in the editor.":"Choose an empty timestep for decoupling.";
                    }
                    advanced.DropDownItems.Add(new ToolStripSeparator());


                    if(sources.Count>0){
                        var saved=new ToolStripMenuItem("From Pulse Library");
                        foreach(var source in sources){
                            var choice=source;
                            saved.DropDownItems.Add(choice.Text,null,delegate{assign(choice.Item);});
                        }
                        advanced.DropDownItems.Add(saved);
                    }
                    else advanced.DropDownItems.Add("Open Pulse Library...",null,delegate{LibraryPage();});
                    if(assigned)advanced.DropDownItems.Add("Clear source",null,delegate{assign(null);});
                    panel.ContextMenuStrip.Items.Add(advanced);
                    var vars=new Button{Text="Variables ("+(s.Bindings.Count+(String.IsNullOrEmpty(s.FrequencyVariable)?0:1))+")"};put(vars,5);
                    Bind(vars,()=>VariablesFor(s));
                    if(assigned){
                        var edit=new Button{Text=s.Time!=null?s.Time.Name:s.Raman!=null?"Legacy: "+s.Raman.Name:s.Rb.PiOnly?s.Rb.Echo:s.Rb.Complex?"AM + PM":s.Rb.IsEcho?s.Rb.Echo:"RB / RF0",AutoEllipsis=true};
                        put(edit,7);
                        Bind(edit,()=>{if(s.Time!=null)LibraryPage();else if(s.Raman!=null)MessageBox.Show(this,"Legacy Raman snapshot: "+s.Raman.Name+"\nAOM: "+s.Raman.Aom+"    EOM: "+s.Raman.Eom+"\nThis step still runs when enabled. Use Pulse source > Clear source to remove it.","Read-only");else EditWave(s);});
                    }
                    var detail=new Button{Text="Zoom"};put(detail,6);
                    Bind(detail,()=>{focus=focus==s?null:s;Preview();});
                    var digitalColumn=new Panel{Width=130,Left=panel.Left,Height=(ttl.Count+missing.Length)*23+4,BackColor=SystemColors.Window};
                    digital.Controls.Add(digitalColumn);
                    int rowId=0;
                    foreach(var key in missing){
                        int y=2+23*rowId++;
                        if(!s.TtlReferences().Contains(key))continue;
                        string value=s.Bindings.Any(x=>x.Target==key+" / TTL")?"Variable":s.High.Contains(key)?"High":s.Low.Contains(key)?"Low":"Pulse";
                        var clear=new Button{Name="clear_"+key,Text=value+" / Clear",Left=2,Top=y,Height=22,Width=125,
                            FlatStyle=FlatStyle.Flat,ForeColor=Color.Firebrick,BackColor=Color.MistyRose};
                        digitalColumn.Controls.Add(clear);
                        Bind(clear,()=>{
                            if(Live||NiWorker.Active||group==null||!group.Steps.Contains(s))throw new Exception("Finish Run and reopen the group.");
                            var next=s.WithoutTtl(key);
                            Remember();group.Steps[group.Steps.IndexOf(s)]=next;SelectOnly(next);RedrawEdit();
                        });
                    }
                    foreach(var b in ttl){
                        if(db.Devices[b.Device].Kind=="TTLInOut"){
                            digitalColumn.Controls.Add(new Label{Name=b.Hardware,Text=book.Input==b.Device?"Trigger input":"Input",
                                Left=2,Top=2+23*rowId++,Height=22,Width=125,AutoSize=false,TextAlign=ContentAlignment.MiddleCenter,
                                BackColor=SystemColors.Control,ForeColor=Color.DarkSlateGray,BorderStyle=BorderStyle.FixedSingle});
                            continue;
                        }
                        var high=DigitalColor(rowId);
                        var btn=new Button{Name=b.Hardware,Left=2,Top=2+23*rowId++,Height=22,Width=125,FlatStyle=FlatStyle.Flat};
                        digitalColumn.Controls.Add(btn);btn.FlatAppearance.BorderColor=SystemColors.ControlDark;
                        Action show=()=>{btn.Text=s.High.Contains(b.Device)?"High":s.Low.Contains(b.Device)?"Low":"Inherit";
                            btn.BackColor=btn.Text=="High"?high:btn.Text=="Low"?Color.Tan:SystemColors.Window;
                            btn.ForeColor=btn.BackColor.GetBrightness()<.5?Color.White:Color.Black;};
                        show();
                        if(s.Time!=null&&s.Time.Pulses.Any(p=>p.Device==b.Device)&&!s.High.Contains(b.Device)&&!s.Low.Contains(b.Device)){
                            btn.Text="Pulse Library";btn.BackColor=Color.FromArgb(230,239,237);btn.Enabled=false;
                        }
                        if(s.Rb!=null&&!s.Rb.Inline&&!s.High.Contains(b.Device)&&!s.Low.Contains(b.Device)){
                            btn.Text="Test only";btn.Enabled=false;
                        }
                        if(b.Device=="ttl4"&&group.Steps.Any(x=>x.Enabled&&x.Rb!=null)&&
                            !s.High.Contains("ttl4")&&!s.Low.Contains("ttl4")){
                            btn.Text="RF0 marker";btn.Enabled=false;btn.BackColor=Color.FromArgb(230,239,237);
                        }
                        var link=s.Bindings.FirstOrDefault(v=>v.Target==b.Device+" / TTL");
                        if(link!=null){btn.Text=link.Variable;btn.BackColor=Color.LemonChiffon;btn.Enabled=false;}
                        Bind(btn,()=>{
                            if(s.High.Remove(b.Device))s.Low.Add(b.Device);
                            else if(!s.Low.Remove(b.Device))s.High.Add(b.Device);
                            show();Changed();
                        });
                    }
                    grid.Controls.Add(panel);
                }
            }
            var update=new Button{Name="analogPreviewUpdate",Text="Update",Left=3,Width=76,Height=27,UseVisualStyleBackColor=true};
            update.Top=group==null?32:grid.Controls.OfType<Label>().Max(l=>l.Bottom)+3;
            Bind(update,Preview);
            grid.Controls.Add(update);
        }
        void Preview(){
            if(group!=null)foreach(var column in grid.Controls.OfType<Panel>()){
                column.BackColor=SystemColors.Control;
                var header=column.Controls.OfType<Controls.TimestepEditor>().FirstOrDefault();
                if(header!=null&&column.Tag is FastStep)header.ShowRepeat((FastStep)column.Tag);
            }

            dwell.Text=book.Dwell.Count+" saved   |   "+book.Station+" "+book.Host+(IsIdle?"":"   |   "+book.Line+" → "+book.Input);
            if(IsIdle){
                bool linked=SequenceBook.Id(seq.dwellWord())=="@dwell";
                status.ForeColor=linked&&book.Dwell.Count>0?Color.Teal:Color.Firebrick;
                status.Text=(linked?(book.Dwell.Count==0?"Select at least one output.":"Linked to Cicero Dwell."):"Select an output to link the first Cicero step automatically.")+"   Save the main .seq to keep changes. Editing does not send outputs.";
                return;
            }
            status.ForeColor=Color.DarkSlateGray;status.Text="Offline. Save the main .seq to keep groups and Dwell.";
            if(db==null){wave.Visible=false;return;}
            var lanes=db.Channels.Where(b=>db.Devices[b.Device].Kind=="AD9910"||db.Devices[b.Device].Kind=="Zotino").OrderBy(b=>b.Id).ToList();
            var overlay=time.Forced.Where(x=>x.Value.DDS||x.Value.Kind=="Zotino").ToDictionary(x=>x.Key,x=>x.Value);
            var keys=lanes.Select(b=>b.Hardware).ToList();
            wave.Channels=lanes;
            wave.CellLabel=(key,col)=>{
                if(group==null||col>=group.Steps.Count)return null;
                var x=group.Steps[col].Cells.FirstOrDefault(c=>c.Device==key);
                if(x==null){
                    var step=group.Steps[col];
                    if(step.Time!=null&&step.Time.Pulses.Any(p=>p.Device==key))return "Pulse Library";
                    if(step.Rb!=null&&step.Rb.Paired)return key==step.Rb.AmChannel?"AM / "+step.Rb.Echo:key==step.Rb.PmChannel?"PM / "+step.Rb.Echo:null;
                    if(step.Rb!=null&&key==SingleQubitRb.Dds)return "RF0 / "+(step.Rb.IsEcho?step.Rb.Echo:"Test");
                    return null;
                }
                bool bound=group.Steps[col].Bindings.Any(b=>b.Target.StartsWith(x.Prefix));
                return (bound?"ƒ ":"")+(x.Mode=="RAM"?(x.FromLibrary?"↗ ":"")+x.Name:x.Mode=="Constant"?(bound?"Constant":x.MHz+" MHz"):x.Mode);
            };
            wave.LeftEdit=key=>{
                var target=focus??(group!=null&&wave.ClickColumn>=0&&wave.ClickColumn<group.Steps.Count?group.Steps[wave.ClickColumn]:null);
                if(target==null)return false;
                try{
                    var cell=target.Cells.FirstOrDefault(c=>c.Device==key);
                    if(cell!=null&&cell.Mode=="RAM"){
                        if(cell.FromLibrary)OpenCell(null,book.WaveLibrary.Single(t=>t.Name==cell.LibraryName));
                        else OpenCell(target,cell.Copy());
                    }else if(cell!=null&&cell.Mode=="Constant")ConstantCell(target,cell.Copy());
                    else if(target.Rb!=null&&(target.Rb.Paired?key==target.Rb.AmChannel||key==target.Rb.PmChannel:key==SingleQubitRb.Dds))EditWave(target);
                    else return false;
                }catch(Exception ex){MessageBox.Show(this,ex.Message,"DDS");}
                return true;
            };
            wave.SelectLane=key=>{
                var target=focus??(group!=null&&wave.ClickColumn>=0&&wave.ClickColumn<group.Steps.Count?group.Steps[wave.ClickColumn]:null);
                if(key.Contains(" / DAC "))AnalogPage(target==null?-1:target.AnalogIndex);
                else if(target!=null){
                    var menu=CellMenu(target,key);
                    menu.Closed+=delegate{BeginInvoke(new Action(menu.Dispose));};
                    menu.Show(Cursor.Position);
                }

                else {LibraryPage();time.SelectDevice(key);}
            };
            try{
                var frame=new ShotPlan{Offset=group==null?0:group.OffsetNs};
                if(SequenceBook.Id(seq.dwellWord())=="@dwell")frame.Dwell=book.Dwell;
                var spans=new Dictionary<FastStep,long>();
                long start=0,span=0;
                if(focus!=null&&!focus.Enabled)focus=null;
                long ns=group==null?0:group.AppendWithTiming(seq,db,frame,0,(col,step,n)=>{
                    spans[col]=checked(n*step.Repeat);
                    if(col==focus)span=n;
                    else if(focus!=null&&span==0)start=checked(start+spans[col]);
                });
                if(frame.Inline.Count>0&&frame.Group.Pulses.Any(p=>p.Samples!=null))
                    throw new Exception("RF0 sequences and DDS cell RAM cannot share a shot. Choose a single RF0 timeline in DDS Waveform > Templates.");
                BoardBank.Reference(frame,db);
                var data=frame.Preview();
                if(focus!=null&&frame.Inline.Count>128){
                    var pulses=frame.Inline.Where(p=>p.Time>=start&&p.Time<start+span).ToList();
                    if(pulses.Count<=128){
                        data.Pulses.RemoveAll(p=>p.Device=="ttl4"||p.Device=="RF0 / phase"||p.Device=="RF0 / ASF");
                        foreach(var pulse in pulses)pulse.Preview(data,false);
                    }
                }
                if(focus!=null){
                    data.Pulses.RemoveAll(p=>p.StartNs>=start+span||p.End<=start);
                    foreach(var p in data.Pulses){
                        long end=Math.Min(start+span,p.End);
                        p.StartNs=Math.Max(p.StartNs,start)-start;p.WidthNs=end-start-p.StartNs;
                    }
                }
                data.Pulses.RemoveAll(p=>p.Kind=="TTLOut"&&!p.Device.EndsWith(" (RAM)"));
                foreach(var item in data.Pulses){
                    if(item.Device=="RF0 / ASF")item.Device=SingleQubitRb.Dds;
                    else if(item.Device.EndsWith(" (RAM)"))item.Device=item.Device.Replace(" (RAM)","");
                }
                wave.Duration=focus!=null?span:frame.Rb!=null&&frame.Rb.IsEcho?frame.Rb.Evolution+1000000:ns;
                wave.Zoomed=focus!=null;
                wave.Durations=group==null?new long[0]:group.Steps.Select(x=>{
                    if(!x.Enabled)return 0L;
                    return x.Rb!=null&&x.Rb.IsEcho&&!x.Rb.Inline?wave.Duration:spans[x];
                }).ToArray();
                wave.FitChannels(plot.ClientSize);
                wave.Visible=keys.Count>0;
                wave.Set(keys,data,overlay,null);if(!wave.Zoomed)plot.AutoScrollPosition=new Point(-grid.AutoScrollPosition.X,-plot.AutoScrollPosition.Y);
                if(group==null)return;
                status.Text=frame.Inline.Count>0?group.Name+" / "+ns+" ns / "+frame.Inline.Count+" RF0 pulses / "+frame.InlineInfo+" / IO4 reserved / "+(group.TriggerOnly?"isolated short NI":"fit inside NI step")+(frame.Inline.Count>128?" / peak overview":" / nominal timing"):frame.Rb!=null?frame.Rb.Summary:group.Name+"   |   "+ns/1000m+" µs   |   Offset "+group.OffsetNs/1000m+" µs";
                var usage=BoardBank.Usage(frame,db);
                if(focus!=null)status.Text="Zoom: "+focus.Name+" / group start +"+start+" ns / first repetition / click Zoom step again for full group.";
                if(usage!="")status.Text=(focus==null?group.Name+" | "+ns+" ns":status.Text)+"     "+usage;
            }catch(Exception e){
                wave.Durations=new long[0];wave.Zoomed=false;wave.Duration=0;
                wave.FitChannels(plot.ClientSize);wave.Set(keys,new ChannelGroup(),overlay,null);wave.Visible=keys.Count>0;
                status.ForeColor=Color.Firebrick;status.Text=e.Message;
                foreach(var col in grid.Controls.OfType<Panel>())if(col.Tag is FastStep&&e.Message.StartsWith("Step "+(group.Steps.IndexOf((FastStep)col.Tag)+1)+" / "))col.BackColor=Color.LightCoral;
            }
        }
    }
}

namespace WordGenerator.Artiq {
    internal sealed class StationTabs : TabControl {
        internal readonly ChannelEditor Time=new ChannelEditor{Dock=DockStyle.Fill};

        internal readonly OverrideEditor Manual;
        readonly SequenceEditor fast;
        readonly OperationEditor operations;
        readonly Controls.AnalogGroupEditor analogEditor=new Controls.AnalogGroupEditor{ArtiqMode=true,Dock=DockStyle.Fill};
        readonly TabPage analogTab;
        readonly Panel library=new Panel{Dock=DockStyle.Fill};
        readonly FunctionPage functions=new FunctionPage();
        readonly TabControl waves=new TabControl{Dock=DockStyle.Fill};
        readonly ComboBox target=new ComboBox{Width=435,DropDownStyle=ComboBoxStyle.DropDownList,DropDownWidth=600};
        readonly Panel surface=new Panel{Dock=DockStyle.Fill,AutoScroll=true};
        readonly TabPage sequence,dds,rf,pulseLibrary;
        WaveformEditor editor;
        FastStep requested,last;
        DdsCell pending;
        string pendingTrain;
        string lastDevice;
        readonly Label scope=new Label{AutoSize=true,Margin=new Padding(8,8,0,0),ForeColor=Color.Teal};
        DataStructures.SequenceData draftSource;
        int previous;
        bool returning;
        sealed class Destination {
            internal FastGroup Owner;
            internal FastStep Step;
            internal DdsCell Cell;
            internal string Train;
            internal string Title;
            public override string ToString(){return Title;}
        }
        static TabPage AddPage(TabControl tabs,string name,Control content){
            var page=new TabPage(name){Name=name,UseVisualStyleBackColor=true,Padding=new Padding(3,2,3,2)};
            page.Controls.Add(content);StyleEditor(content);tabs.TabPages.Add(page);return page;
        }
        internal static void StyleEditor(Control control){
            if(control is Controls.TimestepEditor||control is DigitalOverride||control is AnalogOverride)return;
            var field=control as NumericUpDown;
            if(field!=null){field.TextAlign=HorizontalAlignment.Right;return;}
            var table=control as DataGridView;
            if(table!=null){
                table.BackgroundColor=SystemColors.Window;
                table.BorderStyle=BorderStyle.FixedSingle;
                table.GridColor=SystemColors.ControlDark;
                table.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;
                return;
            }
            var bar=control as FlowLayoutPanel;
            if(bar!=null&&bar.FlowDirection==FlowDirection.LeftToRight&&!bar.WrapContents){
                bar.BackColor=SystemColors.Control;
                bar.AutoScroll=true;
                foreach(var button in bar.Controls.OfType<Button>()){
                    button.AutoSizeMode=AutoSizeMode.GrowAndShrink;
                    button.MinimumSize=new Size(56,25);
                }
            }
            foreach(Control child in control.Controls)StyleEditor(child);
        }
        static readonly Font uiFont=new Font("Segoe UI",12F,FontStyle.Regular,GraphicsUnit.Pixel);
        internal StationTabs(){
            Font=uiFont;
            Dock=DockStyle.Fill;Name="artiqEditors";
            Manual=new OverrideEditor(Time);

            fast=new SequenceEditor(Time);
            operations=new OperationEditor(Time);
            sequence=AddPage(this,"Sequence",fast);
            AddPage(this,"Override",Manual);
            analogTab=AddPage(this,"Analog",analogEditor);

            var legacy=new Button{Text="Back to Pulse Library",Dock=DockStyle.Top,Height=28,Visible=false};

            operations.Visible=false;
            StyleEditor(operations);
            library.Controls.Add(Time);library.Controls.Add(operations);library.Controls.Add(legacy);
            Action<bool> showOperations=open=>{
                if(open)operations.Sync();
                legacy.Visible=open;
                Time.Visible=!open;operations.Visible=open;

            };
            legacy.Click+=delegate{showOperations(!operations.Visible);};

            Time.OpenOperations=()=>showOperations(true);
            fast.LibraryPage=()=>{if(Manual.Locked){MessageBox.Show("Release Override first.");return;}showOperations(false);SelectedTab=pulseLibrary;};
            fast.AnalogPage=index=>{SelectedTab=analogTab;if(SelectedTab==analogTab)analogEditor.OpenArtiq(Time.Hardware,index);};
            dds=AddPage(this,"DDS Waveform",waves);
            pulseLibrary=AddPage(this,"Pulse Library",library);

            rf=AddPage(waves,"Waveform Editor",surface);

            var calibration=new CalibrationPage(Time);
            calibration.OnCurveSaved=(device,text)=>{
                if(Storage.sequenceData==null)return;
                var active=SequenceBook.For(Storage.sequenceData).PowerModes.SingleOrDefault(m=>m.Device==device);
                if(active==null||active.Curve==null)return;
                active.Curve=text;NiWorker.Allowed=null;
                System.Threading.Interlocked.Increment(ref NiWorker.EditVersion);
                if(editor!=null)editor.RefreshFunctions();
            };
            AddPage(waves,"AO Calibration",calibration);
            rf.Controls.Add(fast.LibraryControl());
            fast.AppendWave=source=>{
                if(editor==null)throw new Exception("Open a DDS waveform first.");
                editor.AppendWave(source);
            };
            
            AddPage(waves,"Common Function",functions);
            functions.InDraft=name=>editor!=null&&editor.UsesFunction(name);
            functions.Changed=()=>{NiWorker.Allowed=null;if(editor!=null)editor.RefreshFunctions();};
            waves.Deselecting+=(sender,args)=>{if(args.TabPage.Text=="Common Function"&&!functions.LeavePage())args.Cancel=true;};
            functions.VisibleChanged+=delegate{if(functions.Visible)functions.Sync();};
            var bar=new FlowLayoutPanel{Dock=DockStyle.Top,Height=43,WrapContents=false,AutoScroll=true};
            var create=new Button{Text="Templates...",Name="ddTemplates",AutoSize=true};
            var presets=new ContextMenuStrip();
            create.ContextMenuStrip=presets;
            foreach(bool profiles in new[]{true,false}){
                bool useProfiles=profiles;
                presets.Items.Add(profiles?"Randomized benchmarking / Profiles":"Short RB / RAM",null,delegate{
                    if(!Discard())return;
                    target.SelectedIndex=0;LoadTarget();
                    if(editor!=null)editor.RbMode(useProfiles);
                });
            }
            presets.Items.Add("AM + PM / RF0 test",null,delegate{if(Discard()){target.SelectedIndex=0;LoadTarget();}});
            presets.Items.Add(new ToolStripSeparator());
            foreach(string pattern in new[]{"CPMG","XY16"}){
                var name=pattern;
                presets.Items.Add(name+" / complete test (new group)",null,delegate{
                    if(!Discard())return;target.SelectedIndex=0;LoadTarget();
                    if(editor!=null)editor.TrainMode(name,false);
                });
                var part=presets.Items.Add(name+" / pi train (empty step)",null,delegate{
                    if(!Discard())return;LoadTarget();if(editor!=null)editor.TrainMode(name,true);
                });
                presets.Opening+=delegate{
                    var dest=target.SelectedItem as Destination;
                    part.Enabled=dest!=null&&dest.Cell==null&&dest.Step!=null&&dest.Step.Rb==null&&dest.Step.Bindings.All(b=>b.Target=="Repeat");
                    part.ToolTipText="Select an empty step in Edit target first.";
                };
            }
            presets.Items.Add(new ToolStripSeparator());
            presets.Items.Add("Science + XY16 + Science (new group)",null,delegate{
                if(!Discard())return;
                returning=true;
                try{SelectedTab=sequence;if(SelectedTab==sequence)fast.NewExperiment();}finally{returning=false;}
            });
            bar.Controls.AddRange(new Control[]{new Label{Text="Edit target",AutoSize=true,Margin=new Padding(12,8,4,0)},target,create,
                scope});
            rf.Controls.Add(bar);StyleEditor(bar);
            target.SelectionChangeCommitted+=delegate{if(Discard())LoadTarget();else target.SelectedIndex=previous;};
            create.Click+=delegate{presets.Show(create,0,create.Height);};
            surface.Resize+=delegate{if(editor!=null)editor.Width=Math.Max(878,surface.ClientSize.Width);};
            fast.OpenTrain=(s,technique)=>{
                requested=s;pendingTrain=technique;waves.SelectedTab=rf;SelectedTab=dds;
            };
            fast.OpenCell=(s,c)=>{
                if(!Discard()){if(target.SelectedItem is Destination)fast.HighlightWave(((Destination)target.SelectedItem).Cell);return;}
                requested=s;pending=c;waves.SelectedTab=rf;
                if(SelectedTab==dds){if(editor!=null){editor.Dispose();editor=null;}RefreshPage();}
                else SelectedTab=dds;
            };
            fast.OpenWave=(g,s)=>{
                requested=s;waves.SelectedTab=rf;SelectedTab=dds;
            };
            Deselecting+=(o,e)=>{if(e.TabPage==dds&&!returning&&(!Discard()||!functions.LeavePage()))e.Cancel=true;};
            SelectedIndexChanged+=delegate{RefreshPage();};
            Deselected+=delegate(object sender,TabControlEventArgs e){
                if(e.TabPage==dds&&editor!=null){editor.Dispose();editor=null;}
            };
        }
        internal bool Discard(){
            return editor==null||!editor.Dirty||MessageBox.Show(this,"Discard changes to this waveform? Use waveform to keep them.","DDS Waveform",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        }
        internal bool ConfirmRun(RunForm owner,SequenceData target,RunForm.RunType mode,bool repeat){
            return fast.Authorize(owner,target,mode,repeat);
        }
        internal void OpenSequence(string id){
            SelectedTab=sequence;if(SelectedTab==sequence)fast.Sync(id);
        }
        internal void SetOverrideState(bool locked,string state){
            if(locked&&SelectedTab==pulseLibrary)SelectedTab=sequence;fast.Live=locked;
            fast.Notice.Text=locked?"Override / "+state+"   |   Editing only. Release All before Run.":Time.HasOverrides?"Offline Override   |   Check Override settings. Release before Run.":"";
        }
        internal void RefreshPage(){
            if(Storage.sequenceData==null||Storage.settingsData==null)return;
            if(SelectedTab==null||SelectedTab==sequence)fast.Sync();
            if(SelectedTab==analogTab){NiWorker.Allowed=null;analogEditor.OpenArtiq(Time.Hardware);}
            if(SelectedTab==pulseLibrary&&operations.Visible)operations.Sync();
            else if(SelectedTab==pulseLibrary)Time.SelectOutput();
            if(SelectedTab!=dds)return;
            fast.RefreshShapes();
            functions.Sync();
            if(editor!=null&&editor.Dirty&&draftSource==Storage.sequenceData)return;
            draftSource=Storage.sequenceData;
            target.Items.Clear();
            target.Items.Add(new Destination{Title="New group / RF0 test"});
            int choice=0;
            foreach(var g in SequenceBook.For(Storage.sequenceData).Groups){
                int n=0;
                foreach(var s in g.Steps){
                    n++;
                    string title=g.Name+"   /   "+n+"   "+s.Name+"   /   ";
                    var cells=s.Cells.Where(c=>c.Mode=="RAM"&&!c.FromLibrary).ToList();
                    if(requested==s&&pending!=null){
                        cells.RemoveAll(c=>c.Device==pending.Device);
                        cells.Add(pending);
                    }
                    foreach(var c in cells){
                        int slot=target.Items.Add(new Destination{Owner=g,Step=s,Cell=c,Title=title+c.Device+"   /   "+c.Name});
                        if(requested!=null?requested==s&&pending==c:g==fast.Current&&(choice==0||s==last&&c.Device==lastDevice))choice=slot;
                    }
                    if(s.Cells.Count>0||s.Time!=null||s.Raman!=null||pending!=null&&requested==s||!String.IsNullOrEmpty(s.FrequencyVariable))continue;
                    string train=requested==s?pendingTrain:null;
                    int i=target.Items.Add(new Destination{Owner=g,Step=s,Train=train,Title=title+(train??(s.Rb==null?"Empty RF0":s.Rb.IsEcho?s.Rb.Echo:s.Rb.Complex?"AM + PM":"RB"))});
                    if(requested!=null?s==requested:g==fast.Current&&(choice==0||s==last))choice=i;
                }
            }
            // The left library owns selection. Only the open draft needs a target label.
            if(pending!=null&&requested==null){
                choice=target.Items.Add(new Destination{Cell=pending,Title="Library   /   "+pending.Name+"   /   "+pending.Device});
            }
            pending=null;pendingTrain=null;
            bool missing=requested!=null&&choice==0;
            requested=null;
            target.SelectedIndex=choice;LoadTarget();
            if(missing)MessageBox.Show(this,"This step already uses a group or frequency variable. Choose another step or create a new group.","DDS Waveform");
        }
        void LoadTarget(){
            previous=target.SelectedIndex;
            var destination=(Destination)target.SelectedItem;
            while(surface.Controls.Count>0)surface.Controls[0].Dispose();
            editor=null;last=destination.Step;
            try{
                bool template=last==null&&destination.Cell!=null;
                lastDevice=destination.Cell==null?null:destination.Cell.Device;
                scope.Text=template?"Library / Save updates links. Copies stay unchanged.":destination.Cell!=null?"Only this channel and step will change.":"Urukul 1 RF0 / IO4 marker";
                Action back=()=>{
                    if(template){
                        editor.Dispose();editor=null;
                        waves.SelectedTab=rf;pending=SequenceBook.For(Storage.sequenceData).WaveLibrary.FirstOrDefault(t=>t.Name==destination.Cell.Name);RefreshPage();return;
                    }
                    returning=true;
                    try{SelectedTab=sequence;}finally{returning=false;}
                };
                editor=destination.Cell==null?fast.CreateEditor(destination.Owner,last,back,destination.Train):fast.CellEditor(destination.Owner,last,destination.Cell,back);
                if(template){editor.LibraryMode();fast.HighlightWave(destination.Cell);}
                editor.Width=Math.Max(878,surface.ClientSize.Width);StyleEditor(editor);surface.Controls.Add(editor);
            }catch(Exception e){surface.Controls.Add(new Label{Text=e.Message,AutoSize=true,ForeColor=Color.Firebrick,Location=new Point(12,12)});}
        }
    }
}

