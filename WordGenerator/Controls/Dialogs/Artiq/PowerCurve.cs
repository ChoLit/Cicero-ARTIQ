using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Drawing;
using System.Globalization;
using System.Collections.Generic;

namespace WordGenerator.Artiq {
    // One measured monotonic branch. A waveform keeps a frozen copy of its calibration.
    internal sealed class PowerCurve {
        readonly List<double> x=new List<double>(),y=new List<double>();
        internal readonly string Text;
        internal readonly bool Smooth;
        internal int Count {get{return x.Count;}}
        internal double PowerAt(int i){return y[i];}
        double[] slopes;
        // Shape-preserving cubic Hermite interpolation of RF Amplitude as a function of power.
        static double Edge(double h,double g,double d,double next){
            return Math.Max(0,((2*h+g)*d-h*next)/(h+g));
        }
        void Derivatives(){
            int last=x.Count-1;
            var h=new double[last];var d=new double[last];slopes=new double[x.Count];
            for(int i=0;i<last;i++){
                h[i]=y[i+1]-y[i];d[i]=(x[i+1]-x[i])/h[i];
                if(Double.IsInfinity(d[i]))throw new InvalidDataException("Calibration points too close.");
            }
            slopes[0]=Edge(h[0],h[1],d[0],d[1]);
            slopes[last]=Edge(h[last-1],h[last-2],d[last-1],d[last-2]);
            for(int i=1;i<last;i++){
                double a=2*h[i]+h[i-1],b=h[i]+2*h[i-1];
                slopes[i]=(a+b)/(a/d[i-1]+b/d[i]);
            }
            if(slopes.Any(s=>Double.IsInfinity(s)||Double.IsNaN(s)))throw new InvalidDataException("Invalid calibration slope.");
        }
        internal readonly double MHz,Att;
        static double Number(string s){return double.Parse(s,NumberStyles.Float,CultureInfo.InvariantCulture);}
        internal static string PathFor(string channel){
            if(String.IsNullOrEmpty(channel)||channel.Any(c=>!Char.IsLetterOrDigit(c)&&c!='_'))throw new InvalidDataException("Select a DDS channel.");
            return HardwareManager.Profile+"."+channel+".power.csv";
        }
        internal static string Load(string channel){
            var path=PathFor(channel);
            if(!File.Exists(path))throw new InvalidDataException("Save a measured curve for "+channel+" under DDS Waveform > AO Calibration first.");
            return File.ReadAllText(path);
        }
        internal PowerCurve(string text,string channel,double mhz,double att,double limit=1){
            Text=text;
            var rows=text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            if(rows.Length==0)throw new InvalidDataException("Missing calibration data.");
            var fields=rows[0].Split(',');
            if(fields.Length!=5||fields[0]!=Stations.Active||fields[1]!=channel||(fields[4]!="AO1"&&fields[4]!="AO2"))
                throw new InvalidDataException("Calibration station or DDS channel mismatch.");
            Smooth=fields[4]=="AO2";
            MHz=Number(fields[2]);Att=Number(fields[3]);
            if(!(MHz>0&&MHz<500&&Att>=0&&Att<=31.5)||(!double.IsNaN(mhz)&&(MHz!=mhz||Att!=att)))
                throw new InvalidDataException("Check calibration frequency and attenuation for "+channel+".");
            if(rows.Length<3||rows.Length>4097)throw new InvalidDataException("Use 2 to 4096 calibration points.");
            foreach(string row in rows.Skip(1)){
                var cells=row.Split(',');
                if(cells.Length!=2)throw new InvalidDataException("Expected RF Amplitude,Measured Optical Power.");
                double a=Number(cells[0]),b=Number(cells[1]);
                if(!(a>=0&&a<=limit&&b>=0&&b<=1)||(x.Count==0?a!=0||b!=0:a<=x.Last()||b<=y.Last()))
                    throw new InvalidDataException("Start at 0,0. Both columns must increase. Maximum RF Amplitude "+limit+". Maximum power 1.");
                x.Add(a);y.Add(b);
            }
            if(Smooth&&x.Count>=3)Derivatives();
            if(y.Last()!=1)throw new InvalidDataException("Normalize the last measured optical power to 1.");
        }
        internal double Asf(double power){
            if(!(power>=0&&power<=1))throw new InvalidDataException("Normalized optical power must be 0 to 1.");
            int i=y.BinarySearch(power);
            if(i>=0)return x[i];
            i=~i;
            if(slopes!=null){
                double h=y[i]-y[i-1],u=(power-y[i-1])/h,v=1-u;
                double value=v*v*(1+2*u)*x[i-1]+u*u*(1+2*v)*x[i]+h*u*v*(v*slopes[i-1]-u*slopes[i]);
                return Math.Max(x[i-1],Math.Min(x[i],value));
            }
            return x[i-1]+(power-y[i-1])/(y[i]-y[i-1])*(x[i]-x[i-1]);
        }
    }
    internal sealed class CalibrationPage:UserControl {
        readonly ChannelEditor time;
        readonly ComboBox channels=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=185};
        readonly NumericUpDown frequency=new NumericUpDown{DecimalPlaces=6,Minimum=.000001m,Maximum=499.999999m,Value=80,Width=111};
        readonly NumericUpDown attenuation=new NumericUpDown{DecimalPlaces=1,Maximum=31.5m,Increment=.5m,Value=20,Width=73};
        readonly NumericUpDown probe=new NumericUpDown{DecimalPlaces=4,Maximum=1,Increment=.01m,Value=.5m};
        readonly Label result=new Label{AutoSize=true,Margin=new Padding(8)};
        readonly DataGridView data=new DataGridView{Dock=DockStyle.Fill,RowHeadersWidth=36,BackgroundColor=Color.White,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,EditMode=DataGridViewEditMode.EditOnKeystrokeOrF2};
        readonly ComboBox fit=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=176};
        readonly Button save=new Button{Text="Save curve",AutoSize=true};
        readonly Label summary=new Label{Dock=DockStyle.Bottom,Height=56,Padding=new Padding(4),ForeColor=Color.Teal};
        readonly Panel plot=new Panel{Dock=DockStyle.Fill,BackColor=Color.White};
        internal Action<string,string> OnCurveSaved;
        PowerCurve curve;
        string selected;
        bool loading,dirty;
        static Label LabelFor(string text){return new Label{Text=text,AutoSize=true,Margin=new Padding(7,8,3,0)};}
        string RowsText(){
            var lines=new List<string>();
            foreach(DataGridViewRow row in data.Rows){
                if(row.IsNewRow)continue;
                string a=Convert.ToString(row.Cells[0].Value).Trim(),b=Convert.ToString(row.Cells[1].Value).Trim();
                if(a==""&&b=="")continue;
                double x,y;
                if(!double.TryParse(a,NumberStyles.Float,CultureInfo.InvariantCulture,out x)||!double.TryParse(b,NumberStyles.Float,CultureInfo.InvariantCulture,out y))
                    throw new InvalidDataException("Row "+(row.Index+1)+": enter RF Amplitude and power using decimal points.");
                lines.Add(a+","+b);
            }
            return String.Join("\n",lines);
        }
        void LoadRows(string text){
            var pairs=new List<string[]>();
            foreach(var row in text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)){
                var cols=row.Trim().Split(new[]{',','\t',';'},StringSplitOptions.None);
                if(cols.Length==1)cols=row.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
                if(cols.Length!=2)throw new InvalidDataException("Paste two columns: RF Amplitude and measured power.");
                if(cols[0].Trim().Equals("ASF",StringComparison.OrdinalIgnoreCase)||cols[0].Trim().Equals("RF Amplitude",StringComparison.OrdinalIgnoreCase))continue;
                pairs.Add(cols);
            }
            if(pairs.Count<1||pairs.Count>4096)throw new InvalidDataException("Use 1 to 4096 measured points.");
            bool before=loading;loading=true;
            try{data.Rows.Clear();foreach(var pair in pairs)data.Rows.Add(pair[0],pair[1]);}
            finally{loading=before;}
            if(!loading){dirty=true;Preview();}
        }
        string Snapshot(){return String.Join(",",Stations.Active,selected,frequency.Value.ToString(CultureInfo.InvariantCulture),attenuation.Value.ToString(CultureInfo.InvariantCulture),fit.SelectedIndex==1?"AO2":"AO1")+"\n"+RowsText();}
        void Preview(){
            if(loading)return;
            curve=null;summary.Text="";save.Enabled=false;
            try{
                if(selected==null)throw new InvalidDataException("Add a DDS channel in Hardware Configuration.");
                curve=new PowerCurve(Snapshot(),selected,(double)frequency.Value,(double)attenuation.Value);
                result.Text="Required RF Amplitude = "+curve.Asf((double)probe.Value).ToString("F6")+(dirty?"   /   Unsaved":"");
                result.ForeColor=Color.Teal;save.Enabled=true;
                summary.Text=curve.Count+" measured points  /  "+(curve.Smooth&&curve.Count>2?"Monotone cubic":"Linear")+
                    "\r\nRF Amplitude range: 0 to "+curve.Asf(1).ToString("G6")+(time.Hardware!=null&&selected!=null&&curve.Asf(1)>time.Hardware.Dds(selected).MaxAmplitude?"   (above channel limit)":"");
            }catch(Exception ex){result.ForeColor=Color.Firebrick;result.Text=ex.Message;}
            plot.Invalidate();
        }
        internal CalibrationPage(ChannelEditor t){
            time=t;Dock=DockStyle.Fill;Padding=new Padding(10);
            var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=45,WrapContents=false,AutoScroll=true};
            var check=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=43,AutoScroll=true};
            fit.Items.AddRange(new[]{"Linear","Monotone cubic (PCHIP)"});fit.SelectedIndex=0;
            data.Columns.Add("asf","RF Amplitude");data.Columns.Add("power","Measured Optical Power");
            foreach(DataGridViewColumn col in data.Columns)col.SortMode=DataGridViewColumnSortMode.NotSortable;
            var box=new Panel{Dock=DockStyle.Left,Width=360,Padding=new Padding(0,0,10,0)};
            var tools=new FlowLayoutPanel{Dock=DockStyle.Top,Height=39};
            var paste=new Button{Text="Paste columns",AutoSize=true};
            var normalize=new Button{Text="Normalize",AutoSize=true};
            var remove=new Button{Text="Delete row",AutoSize=true};
            tools.Controls.AddRange(new Control[]{paste,normalize,remove});
            box.Controls.Add(data);box.Controls.Add(tools);box.Controls.Add(summary);
            paste.Click+=delegate{try{LoadRows(Clipboard.GetText());}catch(Exception ex){MessageBox.Show(this,ex.Message);}};
            data.KeyDown+=(o,e)=>{if(e.Control&&e.KeyCode==Keys.V){e.SuppressKeyPress=true;paste.PerformClick();}};
            remove.Click+=delegate{if(data.CurrentRow!=null&&!data.CurrentRow.IsNewRow)data.Rows.Remove(data.CurrentRow);};
            normalize.Click+=delegate{
                try{
                    var values=RowsText().Split('\n').Select(line=>line.Split(',').Select(v=>Double.Parse(v,CultureInfo.InvariantCulture)).ToArray()).ToArray();
                    if(values.Length<2||!(values.Last()[1]>0))throw new InvalidDataException("Enter positive peak power first.");
                    string rows=String.Join("\n",values.Select(v=>v[0].ToString("R",CultureInfo.InvariantCulture)+","+(v[1]/values.Last()[1]).ToString("R",CultureInfo.InvariantCulture)));
                    LoadRows(rows);
                }catch(Exception ex){MessageBox.Show(this,ex.Message);}
            };
            var import=new Button{Text="Import CSV...",AutoSize=true};
            var export=new Button{Text="Export CSV...",AutoSize=true};
            top.Controls.AddRange(new Control[]{LabelFor("DDS"),channels,LabelFor("MHz"),frequency,LabelFor("dB"),attenuation,import,export,save});
            check.Controls.AddRange(new Control[]{LabelFor("Interpolation"),fit,LabelFor("Target power"),probe,result});
            Controls.Add(plot);Controls.Add(box);Controls.Add(check);
            Controls.Add(new Label{Dock=DockStyle.Top,Height=50,Text="Enter RF Amplitude and diffracted power. Paste replaces all rows. Start at 0,0 and use the rising branch. Normalize divides by the last power.\r\nOne curve per station and DDS. New selections use the saved curve. Existing waveforms keep their copy. No hardware output."});
            Controls.Add(top);
            channels.SelectionChangeCommitted+=delegate{
                if(dirty&&MessageBox.Show(this,"Discard unsaved calibration edits?","AO Calibration",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){channels.SelectedItem=selected;return;}
                SelectDevice();
            };
            VisibleChanged+=delegate{
                if(!Visible||time.Hardware==null)return;
                var devices=time.Hardware.Channels.Where(b=>time.Hardware.Devices[b.Device].Kind=="AD9910").Select(b=>b.Device).ToArray();
                channels.Items.Clear();channels.Items.AddRange(devices);
                if(selected!=null&&devices.Contains(selected)){channels.SelectedItem=selected;return;}
                channels.SelectedIndex=devices.Length==0?-1:0;SelectDevice();
            };
            EventHandler edit=delegate{if(!loading){dirty=true;Preview();}};
            data.CellValueChanged+=delegate{edit(null,EventArgs.Empty);};data.RowsRemoved+=delegate{edit(null,EventArgs.Empty);};fit.SelectedIndexChanged+=edit;frequency.ValueChanged+=edit;attenuation.ValueChanged+=edit;probe.ValueChanged+=delegate{Preview();};
            save.Click+=delegate{
                try{
                    if(NiWorker.Active||NiWorker.PendingStep!=null||NiWorker.Overrides())throw new Exception("Finish Run and release outputs before saving a curve.");
                    Preview();if(curve==null||selected==null)return;
                    string path=PowerCurve.PathFor(selected);
                    if(File.Exists(path)&&MessageBox.Show(this,"Replace the saved curve for "+selected+"?","AO Calibration",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    string temp=path+"."+Guid.NewGuid().ToString("N");
                    File.WriteAllText(temp,curve.Text);
                    if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
                    if(OnCurveSaved!=null)OnCurveSaved(selected,curve.Text);
                    dirty=false;Preview();result.Text+="   /   Saved";
                }catch(Exception e){MessageBox.Show(this,e.Message);}
            };
            import.Click+=delegate{try{using(var f=new OpenFileDialog{Filter="CSV|*.csv"})if(f.ShowDialog(this)==DialogResult.OK){
                LoadRows(File.ReadAllText(f.FileName));
            }}catch(Exception e){MessageBox.Show(this,e.Message);}};
            export.Click+=delegate{try{if(curve==null)return;using(var f=new SaveFileDialog{Filter="CSV|*.csv",FileName=selected+".csv"})if(f.ShowDialog(this)==DialogResult.OK)
                File.WriteAllText(f.FileName,"RF Amplitude,Measured Optical Power\r\n"+RowsText());}catch(Exception e){MessageBox.Show(this,e.Message);}};
            plot.Paint+=(o,e)=>{
                int w=plot.Width-105,h=plot.Height-85;if(w<50||h<50)return;
                if(curve==null){e.Graphics.DrawString("Enter at least two increasing points to preview the calibration.",Font,Brushes.DimGray,22,24);return;}
                var g=e.Graphics;
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.DrawString("Normalized diffracted power",Font,Brushes.Teal,46,5);
                double max=curve.Asf(1);
                for(int i=0;i<=5;i++){
                    float x=50+w*i/5f,y=30+h-h*i/5f;
                    g.DrawLine(Pens.Gainsboro,x,30,x,30+h);g.DrawLine(Pens.Gainsboro,50,y,50+w,y);
                    g.DrawString((i*.2).ToString("F1"),Font,Brushes.Gray,12,y-7);
                    g.DrawString((i*.2*max).ToString("G4"),Font,Brushes.Gray,x-10,36+h);
                }
                g.DrawString("RF Amplitude",Font,Brushes.Black,w/2,h+58);
                using(var pen=new Pen(Color.Teal,2))g.DrawLines(pen,Enumerable.Range(0,501).Select(i=>new PointF(50+(float)(w*curve.Asf(i/500.0)/max),30+h-h*i/500f)).ToArray());
                for(int j=0;j<curve.Count;j++){
                    double y=curve.PowerAt(j);
                    g.FillEllipse(Brushes.MidnightBlue,46+(float)(w*curve.Asf(y)/max),26+h-h*(float)y,8,8);
                }
                g.DrawString("Measured",Font,Brushes.MidnightBlue,285,5);
                g.DrawString("Target",Font,Brushes.DarkOrange,380,5);
                float px=50+(float)(w*curve.Asf((double)probe.Value)/max),py=30+h-h*(float)probe.Value;
                g.DrawLine(Pens.DarkOrange,50,py,px,py);g.DrawLine(Pens.DarkOrange,px,py,px,30+h);
                g.FillEllipse(Brushes.DarkOrange,45+(float)(w*curve.Asf((double)probe.Value)/max),25+h-h*(float)probe.Value,10,10);
            };
            plot.Resize+=delegate{plot.Invalidate();};
        }
        void SelectDevice(){
            loading=true;selected=channels.SelectedItem as string;data.Rows.Clear();fit.SelectedIndex=0;frequency.Value=80;attenuation.Value=selected==null?20:(decimal)time.Hardware.Dds(selected).AttDb;
            try{
                if(selected!=null&&File.Exists(PowerCurve.PathFor(selected))){
                    var saved=new PowerCurve(PowerCurve.Load(selected),selected,double.NaN,0);
                    frequency.Value=(decimal)saved.MHz;attenuation.Value=(decimal)saved.Att;
                    fit.SelectedIndex=saved.Smooth?1:0;LoadRows(saved.Text.Substring(saved.Text.IndexOf('\n')+1));
                }
            }catch(Exception e){MessageBox.Show(this,e.Message);}
            finally{loading=false;dirty=false;Preview();}
        }
    }
}
