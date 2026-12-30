using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace WordGenerator.Artiq {
    public sealed class OperationStep {
        public ChannelGroup Time;
        public RamanGroup Raman;
        public long GapNs;
        public int Repeat=1;
        internal string Title {get{return Raman==null?Time.Name:"RAM / "+Raman.Name;}}
        internal long Duration(){
            if((Time==null)==(Raman==null)||GapNs<0||GapNs>1000000000000L||Repeat<1||Repeat>4096)
                throw new InvalidDataException("Check step, gap and repeat count.");
            if(Time!=null){
                Time.Check();
                if(Time.Length==0)throw new InvalidDataException("Empty group: "+Time.Name);
                return Time.Length;
            }
            var p=Raman.Build();
            return (long)p.A.Count*p.DtNs;
        }
    }
    public sealed class Operation {
        public string Trigger="";
        public long OffsetNs=2000;
        public List<OperationStep> Steps=new List<OperationStep>();
        internal ChannelGroup Timeline(bool preview,out List<long> starts){
            var result=new ChannelGroup{Name="Operation",Trigger=Trigger,OffsetNs=OffsetNs};
            starts=new List<long>();
            long cursor=0;
            foreach(var step in Steps){
                long duration=step.Duration();
                for(int i=0;i<step.Repeat;i++){
                    cursor=checked(cursor+step.GapNs);
                    if(cursor+duration>1000000000000L)throw new InvalidDataException("Operation exceeds 1000 seconds.");
                    if(step.Time!=null){
                        foreach(var p in step.Time.Pulses){
                            var copy=p.Copy();copy.StartNs+=cursor;result.Pulses.Add(copy);
                        }
                    }else{
                        starts.Add(cursor);
                        if(preview)foreach(var dev in new[]{step.Raman.Aom,step.Raman.Eom})
                            result.Pulses.Add(new Burst{Device=dev+" (RAM gate)",Kind="TTLOut",StartNs=cursor,WidthNs=duration});
                    }
                    cursor+=duration;
                    if(result.Pulses.Count+(preview?0:2*starts.Count)>4096)
                        throw new InvalidDataException("Reduce repeats. Limit is 4096 pulses including RAM gates.");
                }
            }
            result.Check();
            return result;
        }
        internal static bool SameProfile(RamanGroup first,RamanGroup other){
            return typeof(RamanGroup).GetFields().Where(f=>!f.IsStatic && f.Name!="Name" && f.Name!="Trigger" && f.Name!="DelayMu")
                .All(f=>Object.Equals(f.GetValue(first),f.GetValue(other)));
        }
        internal string Generate(Database db,bool forced){
            List<long> starts;
            var channels=Timeline(false,out starts);
            var profiles=Steps.Where(s=>s.Raman!=null).Select(s=>s.Raman).ToList();
            if(profiles.Count>0){
                var first=profiles[0];
                if(profiles.Any(p=>typeof(RamanGroup).GetFields().Where(f=>!f.IsStatic && f.Name!="Name" && f.Name!="Trigger" && f.Name!="DelayMu")
                    .Any(f=>!Object.Equals(f.GetValue(first),f.GetValue(p)))))
                    throw new InvalidDataException("Only one distinct Raman RAM profile can be preloaded per operation.");
                var data=first.Build();
                long length=(long)data.DtNs*data.A.Count;
                decimal tick=PythonExport.Tick(db);
                if(length<=8*tick || starts.Zip(starts.Skip(1),(a,b)=>b-a-length).Any(g=>g<8*tick))
                    throw new InvalidDataException("Leave at least 8 mu between Raman gates.");
            }
            return PythonExport.Generate(db,channels,forced,profiles.FirstOrDefault(),starts);
        }
        internal void Save(string path){
            List<long> starts; Timeline(true,out starts);
            using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                new XmlSerializer(typeof(Operation)).Serialize(f,this);
        }
        internal static Operation Load(string path){
            using(var r=XmlReader.Create(path,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5000000})){
                var op=(Operation)new XmlSerializer(typeof(Operation)).Deserialize(r);
                List<long> starts;op.Timeline(true,out starts);
                return op;
            }
        }
    }
    internal sealed class OperationEditor:UserControl {
        readonly ChannelEditor time;

        readonly StationSnapshot profile=ArtiqSettings.Library;
        Operation op {get{return profile.Legacy;}set{profile.Legacy=value;}}
        readonly ComboBox source=Choice(210),trigger=Choice(140),view=Choice(108);
        readonly NumericUpDown gap=Num(1000000000000m,0),repeat=Num(4096,1),offset=Num(1000000000,0);
        readonly DataGridView table=new DataGridView{Dock=DockStyle.Top,Height=165,ReadOnly=true,RowHeadersVisible=false,
            AllowUserToAddRows=false,AllowUserToDeleteRows=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,BackgroundColor=Color.White};
        readonly Panel scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true};
        readonly LaneView wave=new LaneView{SelectLane=key=>{}};
        readonly Label status=new Label{Dock=DockStyle.Bottom,Height=43,Padding=new Padding(5)};
        bool syncing;
        int Index {get{return table.CurrentRow==null?-1:table.CurrentRow.Index;}}
        static ComboBox Choice(int width){return new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=width};}
        static NumericUpDown Num(decimal max,int min){return new NumericUpDown{Maximum=max,Minimum=min,Value=min,Width=min==1?66:115};}
        static Label L(string s){return new Label{Text=s,AutoSize=true,Margin=new Padding(6,7,2,0)};}
        static FlowLayoutPanel Bar(){return new FlowLayoutPanel{Dock=DockStyle.Top,Height=39,WrapContents=false,AutoScroll=true};}
        void Button(Control bar,string title,Action click){
            var b=new Button{Text=title,AutoSize=true};
            b.Click+=delegate{try{click();}catch(Exception e){MessageBox.Show(this,e.Message,"ARTIQ Operations");}};
            bar.Controls.Add(b);
        }
        internal OperationEditor(ChannelEditor t){
            time=t;Dock=DockStyle.Fill;Name="operations";Padding=new Padding(6);
            var top=Bar();var add=Bar();var edit=Bar();
            top.Controls.AddRange(new Control[]{L("Start"),trigger,L("Offset ns"),offset});
            Button(top,"New",()=>{if(Replace()){op=new Operation();Sync();}});
            Button(top,"Open...",Open);
            Button(top,"Save As...",Save);
            Button(top,"Export Python...",()=>PythonExport.Save(FindForm(),op.Generate(time.Hardware,time.HasOverrides)));
            add.Controls.AddRange(new Control[]{L("Source"),source,L("Gap before each (ns)"),gap,L("Repeat"),repeat});
            Button(add,"Add step",()=>Insert(false));
            Button(add,"Replace step",()=>Insert(true));
            Button(edit,"Update gap / repeat",()=>{
                int i=Selected();var step=op.Steps[i];long oldGap=step.GapNs;int oldCount=step.Repeat;
                step.GapNs=(long)gap.Value;step.Repeat=(int)repeat.Value;
                try{ValidateSize();}catch{step.GapNs=oldGap;step.Repeat=oldCount;throw;}
                Draw(i);
            });
            Button(edit,"Up",()=>MoveStep(-1));Button(edit,"Down",()=>MoveStep(1));
            Button(edit,"Remove",()=>{int i=Selected();op.Steps.RemoveAt(i);Draw(i);});
            view.Items.AddRange(new[]{"Amplitude","Frequency","Phase"});view.SelectedIndex=0;
            edit.Controls.AddRange(new Control[]{L("DDS view"),view,L("RAM lanes show switch gates")});
            view.SelectedIndexChanged+=delegate{wave.Mode=view.SelectedIndex;wave.Invalidate();};
            foreach(string name in new[]{"Step","Snapshot","Gap ns","Repeat","First start ns","Length each ns","End ns"}){
                var c=table.Columns[table.Columns.Add("c"+table.Columns.Count,name)];
                c.SortMode=DataGridViewColumnSortMode.NotSortable;
                c.FillWeight=table.Columns.Count==2?180:table.Columns.Count==1?45:100;
            }
            table.SelectionChanged+=delegate{if(!syncing)ReadStep();};
            trigger.SelectedIndexChanged+=delegate{
                if(syncing)return;
                op.Trigger=trigger.SelectedIndex<=0?"":(string)trigger.SelectedItem;Check();
            };
            offset.ValueChanged+=delegate{if(!syncing){op.OffsetNs=(long)offset.Value;Check();}};
            scroll.Controls.Add(wave);
            scroll.Resize+=delegate{wave.Width=Math.Max(650,scroll.ClientSize.Width-18);};
            Controls.Add(scroll);Controls.Add(table);Controls.Add(edit);Controls.Add(add);Controls.Add(top);Controls.Add(status);
        }
        internal void Sync(){
            syncing=true;
            var previous=source.SelectedItem;
            source.Items.Clear();
            source.Items.AddRange(time.Library.Where(g=>g.Pulses.Count>0).ToArray());

            if(previous!=null)source.SelectedItem=previous;
            if(source.SelectedIndex<0 && source.Items.Count>0)source.SelectedIndex=0;
            trigger.Items.Clear();trigger.Items.Add("Internal start");
            var db=time.Hardware;
            if(db!=null)foreach(var b in db.Channels.Where(x=>db.Devices[x.Device].Kind=="TTLInOut"))trigger.Items.Add(b.Device);
            if(!String.IsNullOrEmpty(op.Trigger)&&!trigger.Items.Contains(op.Trigger))trigger.Items.Add(op.Trigger);
            trigger.SelectedIndex=String.IsNullOrEmpty(op.Trigger)?0:trigger.Items.IndexOf(op.Trigger);
            offset.Value=op.OffsetNs;
            syncing=false;Draw(Index);
        }
        void ValidateSize(){List<long> starts;op.Timeline(true,out starts);}
        int Selected(){if(Index<0)throw new InvalidDataException("Select a step.");return Index;}
        void Insert(bool replace){
            var g=source.SelectedItem as ChannelGroup;var r=source.SelectedItem as RamanGroup;
            if(g==null && r==null)throw new InvalidDataException("Create a group first.");
            var s=new OperationStep{Time=g==null?null:g.Copy(),Raman=r==null?null:r.Copy(),Repeat=(int)repeat.Value,GapNs=(long)gap.Value};
            int i=replace?Selected():op.Steps.Count;
            var old=replace?op.Steps[i]:null;
            if(replace)op.Steps[i]=s;else op.Steps.Add(s);
            try{ValidateSize();}catch{if(replace)op.Steps[i]=old;else op.Steps.RemoveAt(i);throw;}
            Draw(i);
        }
        void MoveStep(int delta){
            int i=Selected(),j=i+delta;if(j<0||j>=op.Steps.Count)return;
            var s=op.Steps[i];op.Steps.RemoveAt(i);op.Steps.Insert(j,s);Draw(j);
        }
        void ReadStep(){
            if(Index<0)return;
            var s=op.Steps[Index];gap.Value=s.GapNs;repeat.Value=s.Repeat;
        }
        void Draw(int index){
            syncing=true;table.Rows.Clear();
            long end=0;
            foreach(var s in op.Steps){
                long start=end+s.GapNs,d=s.Duration();end+=(d+s.GapNs)*s.Repeat;
                table.Rows.Add(table.Rows.Count+1,s.Title,s.GapNs,s.Repeat,start,d,end);
            }
            if(op.Steps.Count>0)table.CurrentCell=table.Rows[Math.Max(0,Math.Min(index,op.Steps.Count-1))].Cells[0];
            syncing=false;ReadStep();
            List<long> starts;var plot=op.Timeline(true,out starts);
            var keys=plot.Pulses.Select(p=>p.Device).Distinct().ToList();
            wave.Height=40+61*keys.Count;wave.Visible=keys.Count>0;
            wave.Set(keys,plot,new Dictionary<string,Burst>(),null);
            Check();
        }
        void Check(){
            status.ForeColor=Color.Teal;
            status.Text="Legacy XML / Python export only. Add Pulse Library or Raman snapshots. Use the Sequence page for NI Run.";
            if(op.Steps.Count==0)return;
            try{
                op.Generate(time.Hardware,time.HasOverrides);
                status.Text="Offline  |  "+Stations.Active+"  |  "+table.Rows[table.Rows.Count-1].Cells[6].Value+" ns + offset. One start per operation. Replace snapshots after editing sources.";
            }catch(Exception e){status.ForeColor=Color.Firebrick;status.Text="Export blocked. "+e.Message;}
        }
        bool Replace(){return op.Steps.Count==0||MessageBox.Show(this,"Replace the current operation, including unsaved steps?","Operations",MessageBoxButtons.YesNo)==DialogResult.Yes;}
        void Open(){
            using(var f=new OpenFileDialog{Filter="ARTIQ operation|*.xml"}){
                if(f.ShowDialog(this)!=DialogResult.OK)return;
                var next=Operation.Load(f.FileName);if(Replace()){op=next;Sync();}
            }
        }
        void Save(){
            using(var f=new SaveFileDialog{Filter="ARTIQ operation|*.xml",FileName="Operation.xml",OverwritePrompt=false})
                if(f.ShowDialog(this)==DialogResult.OK)op.Save(f.FileName);
        }
    }
}
