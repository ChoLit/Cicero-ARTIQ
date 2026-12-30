using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;

namespace WordGenerator.Artiq {
    internal sealed class FunctionPage : UserControl {
        readonly ListBox list=new ListBox{Dock=DockStyle.Fill,IntegralHeight=false,DisplayMember="Title"};
        readonly TextBox name=new TextBox{MaxLength=64,Width=230};
        readonly TextBox expression=new TextBox{MaxLength=256,Dock=DockStyle.Fill};
        readonly NumericUpDown duration=new NumericUpDown{Minimum=8,Maximum=16384,Value=1600,Width=90};
        readonly Label status=new Label{Dock=DockStyle.Fill};
        readonly Panel plot=new Panel{Dock=DockStyle.Fill,BackColor=Color.White};
        readonly Button save=new Button{Text="Save",AutoSize=true};
        SequenceBook owner;
        internal Action Changed;
        internal Func<string,bool> InDraft;
        DdsFunction Selected {get{return list.SelectedItem as DdsFunction;}}
        double[] samples;
        double low,high;
        bool dirty,loading;
        internal FunctionPage(){
            Dock=DockStyle.Fill;
            var left=new Panel{Dock=DockStyle.Left,Width=215,Padding=new Padding(6)};
            var actions=new FlowLayoutPanel{Dock=DockStyle.Top,Height=38};
            left.Controls.Add(list);left.Controls.Add(actions);
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(10)};
            foreach(int h in new[]{38,28,50,36,0,30,46})body.RowStyles.Add(new RowStyle(h==0?SizeType.Percent:SizeType.Absolute,h==0?100:h));
            var header=new FlowLayoutPanel{Dock=DockStyle.Fill};
            var tools=new FlowLayoutPanel{Dock=DockStyle.Fill};
            Func<string,Label> label=t=>new Label{Text=t,AutoSize=true,Margin=new Padding(4,7,4,0)};
            header.Controls.AddRange(new Control[]{label("Name"),name,save});
            tools.Controls.AddRange(new Control[]{label("Preview duration (ns)"),duration,label("Preview only. Each segment supplies its own duration.")});
            body.Controls.Add(header);body.Controls.Add(expression);
            body.Controls.Add(new Label{Dock=DockStyle.Fill,Text="u = t / T,   t and T in ns.   AM = Peak × f(u)   |   PM = Offset + Scale × f(u)\\r\\nExamples:   sin(pi*u)^2      exp(-18*(u-0.5)^2)      sin(2*pi*u)".Replace("\\r\\n",Environment.NewLine)});
            body.Controls.Add(tools);body.Controls.Add(plot);body.Controls.Add(status);
            body.Controls.Add(new Label{Dock=DockStyle.Fill,Text="In Waveform Editor, choose Function: name in AM shape or PM shape. Saving updates every reference in this sequence. Save the main .seq to keep the library."});
            Controls.Add(body);Controls.Add(left);
            Action<Control,string,Action> button=(bar,text,run)=>{
                var b=new Button{Text=text,AutoSize=true};bar.Controls.Add(b);
                b.Click+=delegate{try{run();}catch(Exception ex){MessageBox.Show(this,ex.Message,"Common Function");}};
            };
            button(actions,"New",()=>{if(Confirm())LoadEntry(null);});
            button(actions,"Delete",()=>{
                var f=Selected;if(f==null)return;
                if(Count(f.Name)>0||InDraft(f.Name))throw new Exception("This function is in use. Replace its references first.");
                if(MessageBox.Show(this,"Delete "+f.Name+"?","Common Function",MessageBoxButtons.YesNo)==DialogResult.Yes){
                    owner.Functions.Remove(f);Reload(null);Changed();
                }
            });
            list.SelectedIndexChanged+=delegate{
                if(loading)return;
                if(!Confirm()){loading=true;list.SelectedItem=current;loading=false;return;}
                LoadEntry(Selected);
            };
            save.Click+=delegate{try{Store();}catch(Exception ex){MessageBox.Show(this,ex.Message,"Common Function");}};
            name.TextChanged+=delegate{if(!loading)dirty=true;};
            expression.TextChanged+=delegate{if(!loading)dirty=true;Preview();};
            duration.ValueChanged+=delegate{Preview();};
            plot.Resize+=delegate{plot.Invalidate();};
            plot.Paint+=(o,e)=>{
                if(samples==null||plot.Width<100||plot.Height<50)return;
                int w=plot.Width-50,h=plot.Height-36;
                var points=samples.Select((v,i)=>new PointF(25+w*i/(samples.Length-1f),18+h*(float)(high==low?.5:(high-v)/(high-low)))).ToArray();
                e.Graphics.DrawRectangle(Pens.LightGray,25,18,w,h);
                e.Graphics.DrawLines(Pens.Teal,points);
                e.Graphics.DrawString("0",Font,Brushes.Gray,22,h+19);
                e.Graphics.DrawString("u = 1",Font,Brushes.Gray,w-8,h+19);
            };
        }
        DdsFunction current;
        internal bool LeavePage(){if(!Confirm())return false;if(dirty)LoadEntry(current);return true;}
        internal bool Confirm(){return !dirty||MessageBox.Show(this,"Discard unsaved function edits?","Common Function",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;}
        internal void Sync(){
            if(Storage.sequenceData==null)return;
            var book=SequenceBook.For(Storage.sequenceData);
            if(owner!=book){owner=book;Reload(owner.Functions.FirstOrDefault());}
        }
        void Reload(DdsFunction f){
            loading=true;list.Items.Clear();foreach(var item in owner.Functions)list.Items.Add(item);
            LoadEntry(f);
        }
        void LoadEntry(DdsFunction f){
            loading=true;current=f;list.SelectedItem=f;name.ReadOnly=f!=null;
            name.Text=f==null?"":f.Name;expression.Text=f==null?"sin(pi*u)^2":f.Expression;
            loading=false;dirty=false;Preview();
        }
        int Count(string key){
            var waves=owner.WaveLibrary.Select(c=>c.Wave).Concat(owner.Groups.SelectMany(g=>g.Steps).SelectMany(s=>s.Cells.Select(c=>c.Wave).Concat(new[]{s.Rb})));
            return waves.Where(x=>x!=null&&x.Segments!=null).SelectMany(x=>x.Segments)
                .Count(s=>s.Envelope=="Function"&&s.AmFormula==key||s.PhaseShape=="Function"&&s.PmFormula==key);
        }
        void Store(){
            var key=name.Text.Trim();
            if(key.Length==0||key.Any(Char.IsControl))throw new Exception("Enter a function name.");
            if(owner.Functions.Any(f=>f!=current&&String.Equals(f.Name,key,StringComparison.OrdinalIgnoreCase)))throw new Exception("Function name already exists.");
            DdsFormula.Parse(expression.Text,(double)duration.Value);
            var item=current??new DdsFunction{Name=key};
            int count=Count(key);
            if(count>0&&MessageBox.Show(this,"Update "+count+" linked segment(s) in this sequence?","Common Function",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            item.Expression=expression.Text;
            if(current==null)owner.Functions.Add(item);
            Reload(item);Changed();
        }
        void Preview(){
            samples=null;save.Enabled=false;status.ForeColor=Color.Firebrick;
            try{
                var fn=DdsFormula.Parse(expression.Text,(double)duration.Value);
                var data=Enumerable.Range(0,400).Select(i=>fn((i+.5)/400)).ToArray();
                low=data.Min();high=data.Max();samples=data;save.Enabled=true;
                status.ForeColor=Color.Teal;
                status.Text="Preview range: "+low.ToString("G5")+" to "+high.ToString("G5")+(low<0||high>1?"   |   Outside AM range (0 to 1)":"");
            }catch(Exception ex){status.Text=ex.Message;}
            plot.Invalidate();
        }
    }
    internal sealed class WaveformEditor : UserControl {
        internal Action Accept,Back;
        internal bool Dirty {get;private set;}
        internal void LibraryMode(){save.Text="Save waveform";}
        readonly ComboBox mode=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=184};
        readonly DataGridView grid=new DataGridView{RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
            AllowUserToResizeRows=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.CellSelect,
            BackgroundColor=Color.White,MultiSelect=false};
        readonly Label hint=new Label(),info=new Label(),readout=new Label();
        readonly Button add=new Button{Text="+ Segment"},remove=new Button{Text="Remove"},save=new Button{Text="Use waveform"};
        readonly Panel graph=new Panel{BackColor=Color.White};
        readonly NumericUpDown index=new NumericUpDown{Minimum=1,Maximum=1,Value=1};
        readonly ComboBox units=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
        readonly CheckBox zoom=new CheckBox{Text="Zoom"};
        static string ChannelPower(string device,string legacy=null){
            return Storage.sequenceData==null?legacy:SequenceBook.For(Storage.sequenceData).CurveFor(device,legacy);
        }
        string rotationKey;
        double rotationMHz=80;
        readonly TextBox amText=new TextBox{Name="amExpression",MaxLength=256};
        readonly TextBox pmText=new TextBox{Name="pmExpression",MaxLength=256};
        readonly Label amTitle=new Label{Text="AM = Peak ×",ForeColor=Color.Teal};
        readonly Label pmTitle=new Label{Text="PM = Offset + Scale ×",ForeColor=Color.DarkOrange};
        readonly Button help=new Button{Text="?"};
        bool displaying;
        static string Template(string shape){
            switch(shape){
                case "sin2":return "sin(pi*u)^2";
                case "Gaussian":return "exp(-18*(u-0.5)^2)";
                case "Square":return "1";
                case "Triangle":return "1-abs(2*u-1)";
                case "Flat top":return "sin(pi*min(0.5,2*min(u,1-u)))^2";
                case "Constant":return "0";
                case "Quadratic":return "u^2-0.5";
                case "Linear":return "u-0.5";
                case "Sine":return "sin(2*pi*u)";
                case "Cosine x2":return "cos(4*pi*u)";
                default:return "";
            }
        }
        void ShowFunctions(){
            if(loading||displaying||grid.Columns.Count!=8||grid.CurrentCell==null)return;
            displaying=true;
            try{
                var row=grid.CurrentCell.OwningRow;
                foreach(int j in new[]{6,3}){
                    var c=row.Cells[j];var field=j==6?amText:pmText;
                    string shape=Convert.ToString(c.Value);
                    field.ReadOnly=shape.StartsWith("Common: ")||shape.StartsWith("Function: ");
                    field.Text=field.ReadOnly?shape:shape=="Formula"?Convert.ToString(c.Tag):Template(shape);
                    field.BackColor=shape=="Formula"?Color.FromArgb(230,239,237):Color.White;
                }
            }finally{displaying=false;}
        }
        void EditFunction(TextBox box,int col){
            if(loading||displaying||grid.Columns.Count!=8||grid.CurrentCell==null)return;
            var c=grid.CurrentCell.OwningRow.Cells[col];
            displaying=true;try{c.Tag=box.Text;c.Value="Formula";box.BackColor=Color.FromArgb(230,239,237);}finally{displaying=false;}
            Dirty=true;save.Enabled=false;timer.Stop();timer.Start();
        }
        string calibration;
        readonly FastStep original;
        readonly SingleQubitRb initial;
        readonly Timer timer=new Timer{Interval=120};
        bool loading;
        RbTrace trace;
        internal SingleQubitRb Result;
        readonly Button channels=new Button{Name="ddChannels",Text="AM / PM channels..."};
        readonly Label rfLabel=new Label{ForeColor=Color.Teal};
        SingleQubitRb routing;
        Database hardware;
        internal void ConfigureDD(Database db){
            hardware=db;channels.Enabled=true;RefreshTrace();
        }
        void ChooseChannels(){
            if(hardware==null)return;
            using(var form=new Form{Text="DD outputs",StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(478,278),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}){
                var split=new CheckBox{Text="Separate AM and PM on the same Urukul",Checked=routing!=null,Left=16,Top=12,Width=440};
                form.Controls.Add(split);
                var items=hardware.Channels.Where(b=>hardware.Devices[b.Device].Kind=="AD9910").Select(b=>b.Device).Distinct().ToArray();
                var ao=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
                var eo=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
                ao.Items.AddRange(items);eo.Items.AddRange(items);
                var r=routing??new SingleQubitRb();
                ao.SelectedItem=r.AmChannel??SingleQubitRb.Dds;eo.SelectedItem=r.PmChannel;
                Func<double,NumericUpDown> mhz=x=>new NumericUpDown{DecimalPlaces=6,Maximum=499.999999m,Minimum=.000001m,Value=(decimal)x};
                var a=mhz(r.AmMHz);var e=mhz(r.PmMHz);
                var level=new NumericUpDown{DecimalPlaces=5,Increment=.01m,Maximum=1,Value=(decimal)r.PmLevel};
                var fields=new Control[]{ao,a,eo,e,level};
                for(int i=0;i<fields.Length;i++){
                    form.Controls.Add(new Label{Left=16,Top=46+i*30,Width=217,Text=new[]{"AM / AOM","AM carrier (MHz)","PM / EOM","PM carrier (MHz)","PM RF amplitude"}[i]});
                    fields[i].SetBounds(238,42+i*30,220,26);form.Controls.Add(fields[i]);
                }
                var pmLabel=form.Controls.OfType<Label>().Single(x=>x.Text=="PM RF amplitude");
                Action unitsForPM=()=>pmLabel.Text=ChannelPower(eo.Text)==null?"PM RF amplitude":"PM optical power";
                eo.SelectedIndexChanged+=delegate{unitsForPM();};unitsForPM();
                Action toggle=()=>{foreach(var c in fields)c.Enabled=split.Checked;};toggle();split.CheckedChanged+=delegate{toggle();};
                var ok=new Button{Text="Apply",Left=280,Top=240};
                var cancel=new Button{Text="Cancel",Left=380,Top=240,DialogResult=DialogResult.Cancel};
                form.Controls.AddRange(new Control[]{ok,cancel,new Label{Left=16,Top=196,Width=450,Height=41,Text="IO4 marks each pulse. PM amplitude stays fixed inside each rotation and is zero between rotations. Use Continuous on both channels."}});
                form.CancelButton=cancel;
                ok.Click+=delegate{
                    try{
                        var choice=new SingleQubitRb{Echo="CPMG",AmChannel=ao.Text,PmChannel=eo.Text,AmMHz=(double)a.Value,PmMHz=(double)e.Value,PmLevel=(double)level.Value};
                        if(split.Checked){if(!choice.Paired)throw new Exception("Select both channels.");choice.PmCurve=ChannelPower(choice.PmChannel);choice.ValidatePair(hardware);}
                        routing=split.Checked?choice:null;form.DialogResult=DialogResult.OK;
                    }catch(Exception ex){MessageBox.Show(form,ex.Message,"DD outputs");}
                };
                if(form.ShowDialog(this)==DialogResult.OK){Dirty=true;RefreshTrace();}
            }
        }
        internal long MinimumNs;
        int size,lo,hi;
        static int Mode(SingleQubitRb v){return v!=null&&v.Inline?(v.GateStep?(v.SampleNs==4?5:6):(v.Echo=="CPMG pi"?7:8)):v==null||v.Complex?0:v.IsEcho?(v.Echo=="XY16"?4:3):v.Profiles?2:1;}
        readonly DdsCell cell;
        internal WaveformEditor(FastStep step,SingleQubitRb resolved):this(step,resolved,null){}
        readonly Binding limits;
        internal WaveformEditor(FastStep step,SingleQubitRb resolved,DdsCell target):this(step,resolved,target,null){}
        internal WaveformEditor(FastStep step,SingleQubitRb resolved,DdsCell target,Binding settings){
            limits=settings??new Binding{Device=target==null?SingleQubitRb.Dds:target.Device};
            cell=target;
            MinimumSize=Size=new Size(878,570);
            original=step;initial=resolved;
            Action<Control,int,int,int,int> put=(o,x,y,w,h)=>{o.SetBounds(x,y,w,h);Controls.Add(o);};
            mode.Items.AddRange(new object[]{"AM + PM   |   RAM","RB   |   RAM","Long RB   |   Profiles","CPMG test","XY16 test","Gate 4 ns / inline","Gate 16 ns / inline","CPMG pi only / inline","XY16 pi only / inline"});
            put(mode,14,14,190,26);
            if(cell==null){
                routing=initial!=null&&initial.Paired?initial:null;
                rfLabel.Text="RF0    80 MHz    "+limits.AttText+" dB    IO4 marker";
                put(rfLabel,211,18,238,24);put(channels,454,10,172,28);
                channels.Enabled=false;channels.Click+=delegate{ChooseChannels();};
            }
            if(cell!=null){
                mode.Visible=false;
                autoTick=resolved.SampleNs;
                rate.Items.AddRange(new[]{"4 ns","16 ns","Auto"});rate.SelectedIndex=resolved.AutoRate?2:resolved.SampleNs==4?0:1;
                rate.Enabled=allowRate=!step.Bindings.Any(b=>b.Target.EndsWith(" / Samples")||b.Target.EndsWith(" / Gap"));
                rate.SelectedIndexChanged+=delegate{
                    Dirty=true;
                    if(Automatic&&timeMode==SampleMode){
                        autoTick=mode.SelectedIndex==5?4:16;
                        rate.Enabled=false;
                    }
                    int next=rate.SelectedIndex==0?5:6;
                    if(mode.SelectedIndex!=next)mode.SelectedIndex=next;else RefreshTrace();
                };
                put(rate,14,14,75,26);
                var name=new TextBox{Text=cell.Name,MaxLength=32};
                name.TextChanged+=delegate{Dirty=true;cell.Name=name.Text.Trim();};put(name,95,14,144,26);
                var carrier=new NumericUpDown{Minimum=.000001m,Maximum=499.999999m,DecimalPlaces=6,Value=(decimal)cell.MHz};
                carrier.ValueChanged+=delegate{Dirty=true;cell.MHz=(double)carrier.Value;RefreshTrace();};
                put(carrier,245,14,117,26);put(new Label{Text="MHz"},365,17,46,24);
            }
            interleave.Items.AddRange(new[]{"RB reference","Interleave X/2","Interleave Y/2","Interleave X","Interleave Y"});
            put(interleave,464,12,155,26);
            interleave.SelectedIndexChanged+=delegate{if(!loading){Dirty=true;RefreshTrace();}};
            put(ddTools,14,44,848,38);
            ddCount.Items.AddRange(new[]{"Pi pulses","XY16 cycles"});
            ddKind.Items.AddRange(new[]{"Pulse spacing","Total evolution"});
            ddUnits.Items.AddRange(new[]{"ns","us","ms","s"});
            ddTools.Controls.AddRange(new Control[]{ddCount,ddKind,ddUnits,ddSummary});
            foreach(var box in new[]{ddCount,ddKind,ddUnits})box.SelectedIndexChanged+=delegate{if(!loading)ChangeDD();};
            put(halfButton,633,10,114,28);put(fullButton,752,10,112,28);
            halfButton.Click+=delegate{EditRotation(16);};fullButton.Click+=delegate{EditRotation(32);};
            put(add,659,10,102,28);put(remove,768,10,96,28);
            timing.Items.AddRange(new[]{"ns","µs","ms","s","Samples"});timing.Width=83;timing.SelectedIndex=0;
            timing.SelectedIndexChanged+=delegate{ChangeTime();};
            put(timing,420,14,92,26);
            foreach(int n in new[]{0,-1,1}){
                int move=n;
                var b=new Button{Text=n==0?"Duplicate":n<0?"Up":"Down",Width=n==0?85:55,Height=25,Margin=new Padding(1)};
                b.Click+=delegate{MovePart(move);};segmentTools.Controls.Add(b);
            }
            put(segmentTools,654,229,213,31);
            put(hint,14,47,850,40);put(grid,14,88,850,137);
            put(amTitle,14,49,90,22);put(amText,105,45,267,25);
            put(pmTitle,384,49,144,22);put(pmText,530,45,295,25);put(help,832,43,32,26);
            help.Click+=delegate{MessageBox.Show(this,"Choose Function: name to use a shared expression from Common Function. Choose Common: name in AM shape or PM shape to link a native Common Waveform. Its full duration is stretched to this segment. Select Formula for independent editing.\n\nEdit either expression for the selected segment. Pick a preset to reset it.\n\nu = t/T, with t and T in ns. Each sample uses its midpoint.\nAM must return 0 to 1. PM is multiplied by Scale, then Offset is added (degrees).\n\nOperators: + - * / ^   Constants: pi, e\nsin, cos, tan, asin, acos, atan, tanh, exp, log, sqrt, abs, min, max, pow\nAngles in functions are in radians. Use a decimal point.\n\nAM: exp(-0.5*((t-T/2)/50)^2)\nPM: sin(2*pi*u)+0.15*sin(4*pi*u)","DDS formulas");};
            amText.TextChanged+=delegate{EditFunction(amText,6);};
            pmText.TextChanged+=delegate{EditFunction(pmText,3);};
            grid.CurrentCellChanged+=delegate{ShowFunctions();};
            grid.CellValueChanged+=(o,e)=>{
                if(loading||e.RowIndex<0||grid.Columns.Count!=8||(e.ColumnIndex!=6&&e.ColumnIndex!=3))return;
                var c=grid[e.ColumnIndex,e.RowIndex];
                if(Convert.ToString(c.Value)!="Formula")c.Tag=Template(Convert.ToString(c.Value));
                if(c.Tag==null)c.Tag=e.ColumnIndex==6?"sin(pi*u)^2":"sin(2*pi*u)";
                ShowFunctions();
            };
            put(info,14,233,535,38);
            put(graph,14,272,850,178);
            put(new Label{Text="Sample / pulse"},14,466,103,23);put(index,122,461,90,25);put(zoom,224,461,75,25);
            units.Items.AddRange(new object[]{"ns","µs","ms","s"});units.SelectedIndex=0;
            put(units,301,461,62,26);put(readout,375,459,489,42);
            put(new Label{Text=cell!=null?cell.Device+"   /   "+limits.AttText+" dB   /   Max RF Amplitude "+limits.MaxAmplitude+"   /   Save the main .seq to keep edits.":"Use Variables... for peak amplitude, phase, RB or DD. Yellow cells are bound.\r\nSave the main .seq to keep edits. No hardware commands are sent.",ForeColor=Color.DimGray},14,512,573,48);
            var cancel=new Button{Text="Cancel"};
            put(save,603,515,145,32);put(cancel,759,515,105,32);cancel.Click+=delegate{Back();};
            mode.DropDownWidth=235;mode.SelectedIndex=Mode(initial);mode.Enabled=step.Bindings.Count==0;
            mode.SelectedIndexChanged+=delegate{Dirty=true;if(cell==null&&!(grid.Columns.Count==8&&(mode.SelectedIndex==5||mode.SelectedIndex==6||mode.SelectedIndex==0)))Populate();else {hint.Text=hint.Text.Replace("4 ns ticks","@ ns ticks").Replace("16 ns ticks","@ ns ticks").Replace("@ ns ticks",mode.SelectedIndex==5?"4 ns ticks":"16 ns ticks");RefreshTrace();}};
            add.Click+=delegate{Dirty=true;if(grid.Rows.Count<16)grid.Rows.Add(32*Tick/Scale(timeMode),8*Tick/Scale(timeMode),.15,"Sine",90,0,"sin2");RefreshTrace();};
            remove.Click+=delegate{Dirty=true;if(grid.CurrentCell!=null&&grid.Rows.Count>1)grid.Rows.RemoveAt(grid.CurrentCell.RowIndex);RefreshTrace();};
            timer.Tick+=delegate{timer.Stop();RefreshTrace();};
            grid.CellValueChanged+=(sender,e)=>{if(!loading&&e.ColumnIndex!=7){Dirty=true;save.Enabled=false;timer.Stop();timer.Start();}};
            grid.CurrentCellDirtyStateChanged+=delegate{if(!loading&&grid.IsCurrentCellDirty)Dirty=true;if(grid.IsCurrentCellDirty&&grid.CurrentCell is DataGridViewComboBoxCell)grid.CommitEdit(DataGridViewDataErrorContexts.Commit);};
            grid.DataError+=(o,e)=>{e.ThrowException=false;info.Text="Check the selected value.";save.Enabled=false;};
            save.Click+=delegate{if(grid.EndEdit()&&RefreshTrace())Accept();};
            graph.Paint+=(o,e)=>DrawPlot(e.Graphics);
            graph.MouseDown+=StartDrag;
            graph.MouseMove+=Drag;
            graph.MouseUp+=delegate{dragRow=-1;graph.Capture=false;};
            graph.MouseCaptureChanged+=delegate{if(!graph.Capture)dragRow=-1;};
            grid.EditMode=DataGridViewEditMode.EditOnKeystrokeOrF2;
            grid.CellClick+=(o,e)=>{
                if(e.RowIndex>=0&&e.ColumnIndex>=0&&grid[e.ColumnIndex,e.RowIndex] is DataGridViewComboBoxCell){
                    grid.BeginEdit(true);
                    var combo=grid.EditingControl as ComboBox;
                    if(combo!=null)combo.DroppedDown=true;
                }else if(e.RowIndex>=0&&e.ColumnIndex>=0&&!grid[e.ColumnIndex,e.RowIndex].ReadOnly)grid.BeginEdit(true);
            };
            zoom.CheckedChanged+=delegate{Inspect();};units.SelectedIndexChanged+=delegate{Inspect();};index.ValueChanged+=delegate{Inspect();};
            foreach(Control child in Controls){
                if(child==hint||child==grid||child==info||child==graph||child==readout)
                    child.Anchor|=AnchorStyles.Right;
                if(child==segmentTools||child==add||child==remove||child==save||child==cancel)
                    child.Anchor=AnchorStyles.Top|AnchorStyles.Right;
            }
            graph.Resize+=delegate{graph.Invalidate();};
            Populate();
        }
        protected override void Dispose(bool disposing){if(disposing)timer.Dispose();base.Dispose(disposing);}
        WaveSegment[] rotations;
        readonly ComboBox interleave=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
        readonly Button halfButton=new Button{Text="Edit pi/2..."},fullButton=new Button{Text="Edit pi..."};
        readonly FlowLayoutPanel ddTools=new FlowLayoutPanel{WrapContents=false};
        readonly ComboBox ddCount=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=118},
            ddKind=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=138},
            ddUnits=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=65};
        readonly Label ddSummary=new Label{AutoSize=true,Margin=new Padding(5,7,0,0)};
        int countMode,timeKind,unitIndex;
        internal void RbMode(bool profiles){
            mode.SelectedIndex=profiles?2:1;
            grid[1,0].Value=101;grid[1,1].Value=8;
            Dirty=true;RefreshTrace();
        }
        internal void TrainMode(string pattern,bool inline){
            mode.SelectedIndex=(inline?7:3)+(pattern=="XY16"?1:0);
            Dirty=true;RefreshTrace();
        }
        static decimal Unit(int index){return new[]{1m,1000m,1000000m,1000000000m}[index];}
        int DDCount(){
            int count=checked(int.Parse(Cell(0,1))*(countMode==1?16:1));
            if(count<1||count>4096)throw new Exception("Use 1 to 4096 pi pulses.");
            return count;
        }
        int DDSpacing(int count){
            decimal total=decimal.Parse(Cell(1,1))*Unit(unitIndex);
            decimal spacing=total/(timeKind==1?count:1);
            if(spacing<1000000||spacing>1000000000||spacing%16!=0)
                throw new Exception("Pulse spacing must be 1 to 1000 ms on the 16 ns grid. Check count and evolution time.");
            return (int)spacing;
        }
        void DisplayDD(int count,int spacing){
            countMode=ddCount.SelectedIndex;timeKind=ddKind.SelectedIndex;unitIndex=ddUnits.SelectedIndex;
            grid[0,0].Value=countMode==0?"Pi pulse count":"XY16 cycles (16 pulses)";
            grid[1,0].Value=countMode==0?count:count/16;
            grid[0,1].Value=ddKind.Text+" ("+ddUnits.Text+")";
            grid[1,1].Value=(decimal)spacing*(timeKind==1?count:1)/Unit(unitIndex);
            if(grid.Rows.Count>2)grid[0,2].Value="Readout sign (+1 or -1)";
        }
        void ChangeDD(){
            if(grid.Columns.Count!=3||!grid.EndEdit())return;
            loading=true;
            try{
                int count=DDCount();
                if(ddCount.SelectedIndex==1&&count%16!=0)throw new Exception("Use a multiple of 16 pulses before changing to cycles.");
                DisplayDD(count,DDSpacing(count));
            }catch(Exception ex){
                ddCount.SelectedIndex=countMode;ddKind.SelectedIndex=timeKind;ddUnits.SelectedIndex=unitIndex;
                info.Text=ex.Message;info.ForeColor=Color.Firebrick;return;
            }finally{loading=false;}
            RefreshTrace();
        }
        void EditRotation(int count){
            var pulse=(rotations??new WaveSegment[0]).FirstOrDefault(s=>s.Samples==count)??SingleQubitRb.Rotation(count);
            var model=new SingleQubitRb{Length=0,Complex=true,Segments=new[]{pulse.Copy()}};
            using(var form=new Form{Text="Edit "+(count==16?"pi/2":"pi")+"  /  "+count*16+" ns  /  16 ns tick",ClientSize=new Size(878,570),StartPosition=FormStartPosition.CenterParent,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog})
            using(var pane=new WaveformEditor(new FastStep{Rb=model},model,null,routing!=null&&hardware!=null?hardware.Dds(routing.AmChannel):limits)){
                pane.rotationKey=routing==null?SingleQubitRb.Dds:routing.AmChannel;
                pane.rotationMHz=routing==null?80:routing.AmMHz;
                pane.RefreshTrace();
                form.Controls.Add(pane);
                if(count==32)foreach(var binding in original.Bindings.Where(b=>b.Target=="DD / PiPeak"||b.Target=="DD / PiOffsetDeg")){
                    var bound=pane.grid[binding.Target=="DD / PiPeak"?2:5,0];
                    bound.ReadOnly=true;bound.Style.BackColor=Color.LemonChiffon;bound.ToolTipText=binding.Variable;
                }
                pane.timing.Visible=false;pane.mode.Enabled=false;pane.segmentTools.Visible=false;pane.add.Visible=pane.remove.Visible=false;
                pane.grid.Columns[0].ReadOnly=pane.grid.Columns[1].ReadOnly=true;
                pane.hint.Text="Fixed timing. PM is added to each rotation axis. Check pulse area and recalibrate before use.";
                pane.save.Text="Use pulse";
                pane.Accept=()=>{
                    var next=(rotations??new WaveSegment[0]).Where(s=>s.Samples!=count).ToList();
                    next.Add(pane.Result.Segments.Single().Copy());
                    rotations=next.ToArray();Dirty=true;RefreshTrace();form.DialogResult=DialogResult.OK;
                };
                pane.Back=()=>form.DialogResult=DialogResult.Cancel;
                form.ShowDialog(this);
            }
        }
        readonly ComboBox timing=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
        int timeMode;
        readonly ComboBox rate=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
        bool allowRate;
        int autoTick=4;
        bool Automatic {get{return cell!=null&&rate.SelectedIndex==2;}}
        int Tick {get{return Automatic?autoTick:mode.SelectedIndex==5?4:16;}}
        void ResolveRate(){
            if(!Automatic||!allowRate||timeMode==SampleMode)return;
            var targets=Enumerable.Range(0,grid.Rows.Count).SelectMany(i=>new[]{Target(i,0),Target(i,1)}).ToArray();
            // A saved waveform contains actual point counts. Preserve its time base on reopen.
            if(initial.AutoRate&&initial.Segments!=null&&targets.SequenceEqual(initial.Segments.SelectMany(
                p=>new[]{(decimal)p.Samples*initial.SampleNs,(decimal)p.Gap*initial.SampleNs})))
                autoTick=initial.SampleNs;
            else autoTick=SingleQubitRb.ChooseTick(targets);
        }
        const int SampleMode=4;
        decimal Scale(int unit){return unit==SampleMode?Tick:unit==3?1000000000m:unit==2?1000000m:unit==1?1000m:1m;}
        decimal Target(int i,int j){
            decimal value;
            if(!decimal.TryParse(Cell(i,j),System.Globalization.NumberStyles.Float,null,out value)||value<=0)
                throw new Exception("Segment "+(i+1)+": enter a positive "+(j==0?"duration":"gap")+".");
            if(timeMode==SampleMode&&(value!=decimal.Truncate(value)||value<(j==0?2:1)))
                throw new Exception("Segment "+(i+1)+": use whole counts (at least 2 samples and 1 gap tick).");
            return value*Scale(timeMode);
        }
        int Ticks(int i,int j){
            return SingleQubitRb.Count(Target(i,j),j==0?2:1,Tick);
        }
        string DisplayTime(long ns){
            return timeMode==SampleMode?ns+" ns":(ns/Scale(timeMode)).ToString("0.#########")+" "+timing.Text;
        }
        bool UpdateCounts(WaveSegment[] parts,bool gate){
            bool rounded=false;
            long used=1+(gate?SingleQubitRb.Guard(Tick)+1:0);
            for(int i=0;i<parts.Length;i++){
                var part=parts[i];
                used+=(long)part.Samples+part.Gap;
                var output=grid[7,i];
                output.Value=part.Samples+" + "+part.Gap;
                output.ToolTipText=DisplayTime((long)part.Samples*Tick)+" + "+DisplayTime((long)part.Gap*Tick);
                for(int j=0;j<2;j++){
                    var input=grid[j,i];
                    long actual=(long)(j==0?part.Samples:part.Gap)*Tick;
                    bool changed=Target(i,j)!=actual;
                    rounded|=changed;
                    if(!input.ReadOnly){
                        input.Style.BackColor=changed?Color.PeachPuff:Color.Empty;
                        input.ToolTipText=changed?"Rounded to "+DisplayTime(actual)+" on the "+Tick+" ns clock.":"";
                    }
                }
            }
            if(used>1024)throw new Exception("Requires "+used+" / 1024 RAM words including overhead. "+(Tick==4&&timeMode!=SampleMode?"Try Auto or shorten the waveform.":"Shorten the waveform."));
            return rounded;
        }
        void TimeHeaders(){
            grid.Columns[0].HeaderText=timeMode==SampleMode?"Samples":"Duration ("+timing.Text+")";
            grid.Columns[1].HeaderText=timeMode==SampleMode?"Gap (ticks)":"Gap ("+timing.Text+")";
        }
        void ChangeTime(){
            if(loading||timeMode==timing.SelectedIndex||grid.Columns.Count!=8)return;
            if(!grid.EndEdit()){timing.SelectedIndex=timeMode;return;}
            loading=true;
            try{
                ResolveRate();
                var values=Enumerable.Range(0,grid.Rows.Count).SelectMany(i=>new[]{0,1}.Select(j=>
                    timing.SelectedIndex==SampleMode?Ticks(i,j):Target(i,j)/Scale(timing.SelectedIndex))).ToArray();
                timeMode=timing.SelectedIndex;
                rate.Enabled=allowRate&&!(Automatic&&timeMode==SampleMode);
                for(int k=0;k<values.Length;k++)grid[k%2,k/2].Value=values[k].ToString("0.############################");
                TimeHeaders();
                if(timeMode!=SampleMode)units.SelectedIndex=timeMode;
            }catch(Exception e){timing.SelectedIndex=timeMode;info.Text=e.Message;return;}
            finally{loading=false;}
            RefreshTrace();
        }
        void AddPart(WaveSegment a){
                    var row=grid.Rows[grid.Rows.Add(a.Samples*Tick/Scale(timeMode),a.Gap*Tick/Scale(timeMode),a.Peak,a.PhaseShape=="Function"?"Function: "+a.PmFormula:a.PhaseShape=="Common"?"Common: "+a.PmFormula:a.PhaseShape,a.Phase,a.Offset,a.Envelope=="Function"?"Function: "+a.AmFormula:a.Envelope=="Common"?"Common: "+a.AmFormula:a.Envelope=="Sin²"?"sin2":a.Envelope)];
                    row.Cells[6].Tag=a.AmFormula??Template(Convert.ToString(row.Cells[6].Value));row.Cells[3].Tag=a.PmFormula??Template(a.PhaseShape);
        }
        internal void AppendWave(DdsCell source){
            if(cell==null||!grid.EndEdit()||!RefreshTrace())throw new Exception("Open a valid DDS waveform first.");
            if(source.Wave.SampleNs!=Tick||source.MHz!=cell.MHz)
                throw new Exception("Use the same carrier and sample interval. Level units follow the target DDS.");
            var more=source.Wave.Segments;
            if(grid.Rows.Count+more.Length>16)throw new Exception("Maximum 16 segments.");
            int before=grid.Rows.Count;
            try{
                foreach(var part in more)AddPart(part);
                if(!RefreshTrace())throw new Exception(info.Text);
                grid.CurrentCell=grid[0,before];Dirty=true;
            }catch{
                while(grid.Rows.Count>before)grid.Rows.RemoveAt(grid.Rows.Count-1);
                RefreshTrace();throw;
            }
        }
        void MovePart(int delta){
            if(grid.CurrentCell==null||!grid.EndEdit()||!remove.Enabled)return;
            int i=grid.CurrentCell.RowIndex,j=i+delta;
            if(j<0||j>=grid.Rows.Count||delta==0&&grid.Rows.Count>=16)return;
            var src=grid.Rows[i];
            if(delta==0){
                grid.Rows.Insert(i+1,src.Cells.Cast<DataGridViewCell>().Select(c=>c.Value).ToArray());
                foreach(int col in new[]{3,6})grid[col,i+1].Tag=src.Cells[col].Tag;
                j=i+1;
            }else{grid.Rows.RemoveAt(i);grid.Rows.Insert(j,src);}
            Dirty=true;grid.CurrentCell=grid[0,j];ShowFunctions();RefreshTrace();
        }
        readonly FlowLayoutPanel segmentTools=new FlowLayoutPanel{WrapContents=false};
        void Populate(){
            loading=true;timer.Stop();grid.Rows.Clear();grid.Columns.Clear();
            int m=mode.SelectedIndex;
            SingleQubitRb v=initial!=null&&Mode(initial)==m?initial:new SingleQubitRb{Length=m==2?2048:8,PiCount=16};
            if(m==6&&initial!=null&&initial.Complex&&!initial.GateStep)v=initial;
            bool dd=m==3||m==4||m>=7;
            channels.Visible=dd;rfLabel.Visible=!dd;
            ddTools.Visible=dd;hint.Visible=!dd;
            rotations=v.Complex?null:v.Segments;
            interleave.Visible=m==1||m==2;
            interleave.SelectedIndex=String.IsNullOrEmpty(v.Interleave)?0:interleave.Items.IndexOf("Interleave "+v.Interleave);
            halfButton.Visible=m>=1&&m<=4;fullButton.Visible=m==3||m==4||m>=7;
            info.Width=m==0||m==5||m==6?630:850;
            timing.Visible=segmentTools.Visible=add.Visible=remove.Visible=m==0||m==5||m==6;
            foreach(Control ctl in new Control[]{amText,pmText,amTitle,pmTitle,help})ctl.Visible=add.Visible||m==0||m==5||m==6;
            hint.Top=m==0||m==5||m==6?70:47;hint.Height=hint.Top==70?18:40;
            if(m==0||m==5||m==6){
                calibration=ChannelPower(cell==null?rotationKey??SingleQubitRb.Dds:cell.Device,v.OpticalCurve);
                hint.Text="AM / PM: Function = shared formula, Common = Cicero waveform. AM 0-1. Max RF "+limits.MaxAmplitude+". "+(m==5?4:16)+" ns ticks. Yellow = bound.";
                foreach(var name in new[]{"Samples","Gap","Peak Amplitude"})grid.Columns.Add(name,name);
                TimeHeaders();
                if(calibration!=null)grid.Columns[2].HeaderText="Peak Optical Power";
                var shape=new DataGridViewComboBoxColumn{HeaderText="PM shape",FlatStyle=FlatStyle.Flat};
                shape.Items.AddRange("Constant","Sine","Quadratic","Cosine x2","Linear","Formula");grid.Columns.Add(shape);
                grid.Columns.Add("scale","Scale (deg)");grid.Columns.Add("offset","Offset (deg)");
                var envelope=new DataGridViewComboBoxColumn{HeaderText="AM shape",FlatStyle=FlatStyle.Flat};
                envelope.Items.AddRange("sin2","Gaussian","Flat top","Triangle","Square","Formula");grid.Columns.Add(envelope);
                var names=Storage.sequenceData.CommonWaveforms.Select(x=>x.WaveformName)
                    .Concat((v.Segments??new WaveSegment[0]).SelectMany(x=>new[]{x.Envelope=="Common"?x.AmFormula:null,x.PhaseShape=="Common"?x.PmFormula:null}))
                    .Where(n=>!String.IsNullOrWhiteSpace(n)).Distinct().OrderBy(n=>n);
                foreach(var fn in SequenceBook.For(Storage.sequenceData).Functions.Select(f=>f.Name)
                    .Concat((v.Segments??new WaveSegment[0]).SelectMany(x=>new[]{x.Envelope=="Function"?x.AmFormula:null,x.PhaseShape=="Function"?x.PmFormula:null}))
                    .Where(n=>!String.IsNullOrWhiteSpace(n)).Distinct()){
                    shape.Items.Add("Function: "+fn);envelope.Items.Add("Function: "+fn);
                }
                foreach(var name in names){shape.Items.Add("Common: "+name);envelope.Items.Add("Common: "+name);}
                shape.DropDownWidth=envelope.DropDownWidth=260;
                envelope.DisplayIndex=2;
                var points=new DataGridViewTextBoxColumn{Name="Points",HeaderText="Pts + gap",ReadOnly=true,SortMode=DataGridViewColumnSortMode.NotSortable};
                grid.Columns.Add(points);points.DisplayIndex=2;
                points.DefaultCellStyle.BackColor=Color.AliceBlue;
                points.ToolTipText="Actual sample counts. Hover over a row for the programmed duration and gap.";
                envelope.ToolTipText="Gaussian: sigma = duration / 6. Flat top: sin2 edges over the first and last quarter.";
                foreach(var a in v.Segments??(m==5?new[]{new WaveSegment{Samples=75,Gap=1,Shape="Sine",Peak=.20}}:WaveSegment.Example())){
                    AddPart(a);
                }
                remove.Enabled=!original.Bindings.Any(b=>b.Target.StartsWith("Segment "));
                foreach(var cmd in segmentTools.Controls.OfType<Button>())cmd.Enabled=remove.Enabled;
                foreach(var b in original.Bindings.Where(x=>x.Target.StartsWith("Segment "))){
                    int i=int.Parse(b.Target.Split(' ')[1])-1;
                    var cell=grid[b.Target.EndsWith("Samples")?0:b.Target.EndsWith("Gap")?1:b.Target.EndsWith("Peak")?2:b.Target.EndsWith("Phase")?4:5,i];
                    cell.ReadOnly=true;cell.ToolTipText=b.Variable;cell.Style.BackColor=Color.LemonChiffon;
                }
            }else{
                hint.Text=(m>=7?"Inline pi train only. No preparation or readout. Spacing 1 to 1000 ms in 16 ns ticks. XY16 needs a multiple of 16.":m<3?"Seed selects the sequence. Length counts random Cliffords (1 to "+(m==1?11:4096)+"). Recovery is automatic. Measure return to the initial state.":"Spacing is in ns, on a 16 ns grid. Use 1 to 4096 pi pulses, multiples of 16 for XY16. Readout sign is -1 or +1.")+
                    "\r\nBound values are read-only. Change them in Cicero Variables or unbind first. Profile plots show pulse centers.";
                grid.Columns.Add("key","Parameter");grid.Columns.Add("val","Value");grid.Columns.Add("source","Source");
                grid.Columns[0].ReadOnly=grid.Columns[2].ReadOnly=true;
                Action<string,int> param=(key,x)=>{
                    var link=original.Bindings.FirstOrDefault(b=>b.Target==key);
                    var row=grid.Rows[grid.Rows.Add(key,x,link==null?"Manual":link.Variable)];
                    if(link!=null){row.ReadOnly=true;row.DefaultCellStyle.BackColor=Color.LemonChiffon;}
                };
                if(m<3){param("RB / Seed",v.Seed);param("RB / Length",v.Length);}
                else{param("DD / PiCount",v.PiCount);param("DD / SpacingNs",v.SpacingNs);if(m<7)param("DD / ReadoutSign",v.ReadoutSign);
                    ddCount.Enabled=m==4||m==8;
                    ddCount.SelectedIndex=0;ddKind.SelectedIndex=0;ddUnits.SelectedIndex=2;
                    ddKind.Enabled=!original.Bindings.Any(b=>b.Target=="DD / PiCount"||b.Target=="DD / SpacingNs");
                    DisplayDD(v.PiCount,v.SpacingNs);
                }
            }
            foreach(DataGridViewColumn col in grid.Columns)col.SortMode=DataGridViewColumnSortMode.NotSortable;
            if(grid.Rows.Count>0)grid.CurrentCell=grid[0,0];
            loading=false;ShowFunctions();RefreshTrace();
        }
        string Cell(int i,int j){return Convert.ToString(grid[j,i].Value);}
        internal bool UsesFunction(string name){
            return (rotations??new WaveSegment[0]).Any(s=>s.Envelope=="Function"&&s.AmFormula==name||s.PhaseShape=="Function"&&s.PmFormula==name)||grid.Columns.Count==8&&grid.Rows.Cast<DataGridViewRow>().Any(row=>new[]{3,6}.Any(j=>Convert.ToString(row.Cells[j].Value)=="Function: "+name));
        }
        internal void RefreshFunctions(){
            if(grid.Columns.Count!=8){RefreshTrace();return;}
            loading=true;
            try{
                foreach(int j in new[]{3,6}){
                    var column=(DataGridViewComboBoxColumn)grid.Columns[j];
                    var options=column.Items.Cast<string>().Where(x=>!x.StartsWith("Function: "))
                        .Concat(SequenceBook.For(Storage.sequenceData).Functions.Select(f=>"Function: "+f.Name))
                        .Concat(grid.Rows.Cast<DataGridViewRow>().Select(r=>Convert.ToString(r.Cells[j].Value)).Where(x=>x.StartsWith("Function: "))).Distinct().ToArray();
                    column.Items.Clear();column.Items.AddRange(options);
                }
            }finally{loading=false;}
            ShowFunctions();RefreshTrace();
        }
        string ShapeAt(int i,int j){return Cell(i,j).StartsWith("Function: ")?"Function":Cell(i,j).StartsWith("Common: ")?"Common":j==6&&Cell(i,j)=="sin2"?"Sin²":Cell(i,j);}
        string Expression(int i,int j){return ShapeAt(i,j)=="Function"?Cell(i,j).Substring(10):ShapeAt(i,j)=="Common"?Cell(i,j).Substring(8):Cell(i,j)=="Formula"?(string)grid[j,i].Tag:null;}
        double Number(int i,int j){return double.Parse(Cell(i,j),System.Globalization.NumberStyles.Float);}
        internal bool RefreshTrace(){
            if(loading)return false;
            timer.Stop();save.Enabled=false;Result=null;
            try{
                int m=mode.SelectedIndex;
                var v=new SingleQubitRb{Complex=m==0||m==5||m==6,Profiles=m>=2&&m!=5&&m!=6};
                bool rounded=false;
                if(v.Complex){
                    foreach(DataGridViewRow row in grid.Rows){
                        row.Cells[7].Value=null;row.Cells[7].ToolTipText="";
                        for(int col=0;col<2;col++)if(!row.Cells[col].ReadOnly){
                            row.Cells[col].Style.BackColor=Color.Empty;
                            row.Cells[col].ToolTipText="";
                        }
                    }
                    ResolveRate();
                    if(m>=5)v.Echo=Automatic?"Gate Auto "+Tick:m==5?"Gate 4ns":"Gate 16ns";
                    if(cell!=null)hint.Text=(limits.Tracking?"Tracking":"Continuous")+" | Max RF "+limits.MaxAmplitude+". Yellow = bound.   "+
                        (Automatic?"Auto "+Tick+" ns / step "+Tick/4+" / guard "+SingleQubitRb.Guard(Tick)*Tick+" ns"+
                            (timeMode==SampleMode?" (fixed in Samples)":""):"Fixed "+Tick+" ns ticks.");
                    v.Length=0;v.OpticalCurve=initial==null?null:initial.OpticalCurve;
                    v.Segments=Enumerable.Range(0,grid.Rows.Count).Select(i=>new WaveSegment{Samples=Ticks(i,0),Gap=Ticks(i,1),Peak=Number(i,2),Shape=WaveSegment.Encode(ShapeAt(i,6),ShapeAt(i,3)),AmFormula=Expression(i,6),PmFormula=Expression(i,3),Phase=Number(i,4),Offset=Number(i,5)}).ToArray();
                rounded=UpdateCounts(v.Segments,v.GateStep);
                }else if(m<3){
                    if(interleave.SelectedIndex<0)throw new Exception("Choose an interleaved gate.");
                    if(interleave.SelectedIndex>0){
                        v.Interleave=interleave.Text.Substring("Interleave ".Length);
                        if(rotations==null)rotations=new[]{SingleQubitRb.Rotation(16)};
                    }
                    v.Seed=int.Parse(Cell(0,1));v.Length=int.Parse(Cell(1,1));}
                else{v.Echo=m==7?"CPMG pi":m==8?"XY16 pi":m==3?"CPMG":"XY16";v.PiCount=DDCount();v.SpacingNs=DDSpacing(v.PiCount);if(m<7)v.ReadoutSign=int.Parse(Cell(2,1));}
                if(!v.Complex)v.Segments=rotations==null?null:rotations.Select(p=>p.Copy()).ToArray();
                v.SampleCommon(Storage.sequenceData);
                if(routing!=null&&v.IsEcho&&!v.GateStep){
                    v.AmChannel=routing.AmChannel;v.PmChannel=routing.PmChannel;
                    v.AmMHz=routing.AmMHz;v.PmMHz=routing.PmMHz;v.PmLevel=routing.PmLevel;
                    v.PmCurve=ChannelPower(v.PmChannel);
                    if(hardware!=null)v.ValidatePair(hardware);
                }
                if(cell==null&&v.IsEcho&&!v.GateStep){
                    rfLabel.Visible=true;rfLabel.Text=v.Paired?"AM "+v.AmChannel+" / PM "+v.PmChannel:"RF0   80 MHz   IO4 marker";
                }
                string output=v.Paired?v.AmChannel:cell!=null?cell.Device:rotationKey??SingleQubitRb.Dds;
                calibration=ChannelPower(output,v.OpticalCurve);
                if(v.Complex)grid.Columns[2].HeaderText=calibration==null?"Peak Amplitude":"Peak Optical Power";
                var preview=v.Copy();preview.OpticalCurve=calibration;
                trace=preview.ForChannel(output,v.Paired?v.AmMHz:cell==null?rotationMHz:cell.MHz,v.Paired&&hardware!=null?hardware.Dds(v.AmChannel):limits);
                MinimumNs=v.RequiredNs(trace);
                if(v.GateStep&&trace.Words.Count+SingleQubitRb.Guard(v.SampleNs)-1>1022)throw new Exception("Not enough memory for the guard and idle profile.");
                if(v.IsEcho&&!v.GateStep)ddSummary.Text=v.PiCount+" pi  |  "+(v.SpacingNs/1000000m)+" ms spacing  |  T = "+((decimal)v.PiCount*v.SpacingNs/1000000000m)+" s";
                if(v.PiOnly){trace.Codes.RemoveAt(trace.Codes.Count-1);trace.Codes.RemoveAt(0);}
                size=trace.ProfileMode?trace.Codes.Count:trace.Words.Count;
                index.Maximum=Math.Max(1,size);
                info.ForeColor=Color.Teal;info.Text=(cell!=null?cell.Device+" / "+size+" samples / "+limits.AttText+" dB / no IO4 marker":v.Inline?v.Echo+" / "+(v.PiOnly?size+" pi pulses, no pi/2":size+" samples")+" / shared RAM / 80 MHz / IO4 marker":trace.Summary)+"\r\nMinimum step duration: "+MinimumNs+" ns.   "+(size==0?"Identity only.":"Click the plot to inspect a sample or pulse.");
                if(v.Paired)info.Text="AM "+v.AmChannel+" / "+v.AmMHz+" MHz     PM "+v.PmChannel+" / "+v.PmMHz+" MHz / "+v.PmLevel+"     IO4 marker\r\nMinimum step duration: "+MinimumNs+" ns";
                if(v.Complex){
                    int used=size+(v.GateStep?SingleQubitRb.Guard(Tick)-1+2:0);
                    long span=(size-1)*Tick;
                    if(rounded)info.ForeColor=Color.SaddleBrown;
                    info.Text=DisplayTime(span)+" incl. gaps  |  "+used+"/1024 RAM words  |  "+Tick+" ns tick"+(rounded?"  |  Orange = rounded":"")+
                        "\r\nMinimum step duration: "+DisplayTime(MinimumNs)+"  |  "+DisplayTime(MinimumNs-span)+" overhead";
                }else {info.Width=850;if(!String.IsNullOrEmpty(v.Interleave))info.Text="Interleave "+v.Interleave+" / "+info.Text;}
                foreach(var b in original.Bindings){
                    if(b.Target=="Repeat")continue;
                    string field=b.Target.Split('/').Last().Trim();
                    if(b.Target.StartsWith("Segment ")){
                        int i=int.Parse(b.Target.Split(' ')[1])-1;
                        var a=original.Rb.Segments[i];
                        if(field=="Samples")v.Segments[i].Samples=a.Samples;
                        else if(field=="Gap")v.Segments[i].Gap=a.Gap;
                        else if(field=="Peak")v.Segments[i].Peak=a.Peak;
                        else if(field=="Phase")v.Segments[i].Phase=a.Phase;
                        else v.Segments[i].Offset=a.Offset;
                        continue;
                    }
                    if(b.Target=="DD / PiPeak"||b.Target=="DD / PiOffsetDeg"){
                        var prior=original.Rb.Copy().PiShape();
                        if(field=="PiPeak")v.PiShape().Peak=prior.Peak;else v.PiShape().Offset=prior.Offset;
                        continue;
                    }
                    var f=typeof(SingleQubitRb).GetField(field);
                    if(f==null||f.FieldType!=typeof(int))throw new Exception("Unbind incompatible variables first.");
                    f.SetValue(v,f.GetValue(original.Rb));
                }
                Result=v;save.Enabled=true;
            }catch(Exception ex){trace=null;size=0;ddSummary.Text="Check timing";info.Text=ex.Message;info.ForeColor=Color.Firebrick;}
            Inspect();return save.Enabled;
        }
        int dragRow=-1,dragY,dragColumn;
        double dragStart;
        void StartDrag(object sender,MouseEventArgs e){
            dragRow=-1;
            if(size==0||e.Button!=MouseButtons.Left)return;
            int sample=Math.Max(0,Math.Min(size-1,lo+(int)Math.Round((hi-lo-1)*(e.X-57)/(double)(graph.Width-74))));
            index.Value=sample+1;
            if(Result==null||!Result.Complex||e.X<57||e.X>graph.Width-17||e.Y>153)return;
            for(int r=0;r<trace.Starts.Count;r++){
                if(sample<trace.Starts[r]||sample>=trace.Ends[r])continue;
                dragColumn=e.Y<85?2:5;
                var cell=grid[dragColumn,r];
                if(cell.ReadOnly)return;
                grid.CurrentCell=cell;
                grid.EndEdit();
                dragRow=r;dragY=e.Y;dragStart=Number(r,dragColumn);graph.Capture=true;
                return;
            }
        }
        void Drag(object sender,MouseEventArgs e){
            if(dragRow<0||e.Button!=MouseButtons.Left)return;
            double value=dragColumn==2?Math.Min(calibration==null?limits.MaxAmplitude:1,Math.Max(0,dragStart+(dragY-e.Y)/62.5)):
                Math.Min(3600,Math.Max(-3600,dragStart+(dragY-e.Y)*6));
            grid[dragColumn,dragRow].Value=Math.Round(value,5);
            RefreshTrace();
        }
        int Word(int i){
            if(!trace.ProfileMode)return i;
            if(!trace.IsEcho)return (trace.Codes[i]%4)*28+15;
            return trace.EchoIndex(i)+(mode.SelectedIndex>=7?15:i==0||i==size-1?7:15);
        }
        string TimeAt(int i){
            long ns=mode.SelectedIndex>=7?(2L*i+1)*trace.Spacing/2-128:trace.IsEcho?trace.CommandTime(i):trace.ProfileMode?i*800:i*(long)Tick;
            return (ns/(decimal)Math.Pow(1000,units.SelectedIndex)).ToString("0.#########")+" "+units.Text;
        }
        void Inspect(){
            graph.Invalidate();readout.Text="";
            if(size==0)return;
            int j=(int)index.Value-1;
            int span=zoom.Checked?Math.Min(size,trace.ProfileMode?16:64):size;
            lo=Math.Max(0,Math.Min(size-span,j-span/2));hi=lo+span;
            readout.Text="t = "+TimeAt(j)+"   RF Amplitude "+trace.Amplitude(Word(j)).ToString("F5")+"   phase "+trace.Phase(Word(j)).ToString("F2")+" deg"+
                (trace.ProfileMode&&mode.SelectedIndex<7?"   profile "+trace.Codes[j]:"")+"\r\nLocal display range: "+TimeAt(lo)+" to "+TimeAt(hi-1);
        }
        void DrawPlot(Graphics g){
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            if(size==0)return;
            g.DrawString("RF amp.",Font,Brushes.Teal,0,13);g.DrawString("Phase",Font,Brushes.SlateBlue,4,106);
            g.DrawLine(Pens.LightGray,57,76,graph.Width-17,76);g.DrawLine(Pens.LightGray,57,120,graph.Width-17,120);
            Func<int,float> x=i=>57+(graph.Width-74f)*(i-lo)/Math.Max(1,hi-lo-1);
            for(int i=lo;i<hi;i++){
                int w=Word(i);float a=76-(float)trace.Amplitude(w)*62.5f,b=120-(float)trace.Phase(w)/6;
                if(trace.ProfileMode||i==lo){
                    g.DrawLine(Pens.Teal,x(i),76,x(i),a);g.FillEllipse(Brushes.SlateBlue,x(i)-2,b-2,4,4);
                }else{
                    int prev=Word(i-1);
                    g.DrawLine(Pens.Teal,x(i-1),76-(float)trace.Amplitude(prev)*62.5f,x(i),a);
                    g.DrawLine(Pens.SlateBlue,x(i-1),120-(float)trace.Phase(prev)/6,x(i),b);
                }
            }
            float pos=x((int)index.Value-1);g.DrawLine(Pens.SlateGray,pos,5,pos,155);
            g.DrawString((trace.ProfileMode?"Pulse":"Sample")+" #"+(lo+1),Font,Brushes.DimGray,52,156);
            g.DrawString("#"+hi,Font,Brushes.DimGray,graph.Width-78,156);
        }
    }
}
