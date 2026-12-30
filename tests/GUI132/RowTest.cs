using System;
using System.Drawing;
using System.Windows.Forms;
using WordGenerator;
using System.Reflection;
class RowTest {
 [STAThread] static void Main(){
 Application.EnableVisualStyles();
 using(var p=new FlowLayoutPanel{Width=360,Height=530,FlowDirection=FlowDirection.TopDown,WrapContents=false}){
 for(int i=0;i<12;i++){
 var r=new DigitalOverride{BackColor=Color.RoyalBlue};
 bool input=i%4==3,active=i%4!=0;
 int n=0;
 typeof(DigitalOverride).GetMethod("BindPreview",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(r,new object[]{"4 Raman trigger","ttl4",input,active,active,new Action<bool,bool>((a,b)=>n++)});
 var v=(CheckBox)r.Controls["valueBox"];var o=(CheckBox)r.Controls["overrideCheck"];
 if(i%4==2){o.Text="Dwell?";v.Text="High:";}
 p.Controls.Add(r);r.Font=new Font("Segoe UI",12+3*(i/4),GraphicsUnit.Pixel);
 r.CreateControl();r.PerformLayout();
 if(!input){
 if(v.Right>r.ClientSize.Width-8||o.Right>=v.Left||v.Width<v.PreferredSize.Width||v.Bottom>r.ClientSize.Height||v.Enabled!=active)throw new Exception("bounds");
 if(active){v.Checked=false;v.Checked=true;if(n!=2)throw new Exception("callback");}
 }
 }
 using(var b=new Bitmap(p.Width,p.Height)){p.DrawToBitmap(b,p.ClientRectangle);b.Save("ttl.png");}
 Console.WriteLine("PASS TTL Value, Dwell and callbacks at 12, 15 and 18 px");
 }
 }
}


