using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WordGenerator.Artiq
{
    internal sealed class ChannelPicker : Form
    {
        readonly Database db;
        readonly List<Binding> options;
        readonly HashSet<string> picked=new HashSet<string>();
        readonly CheckedListBox list=new CheckedListBox {Dock=DockStyle.Fill,CheckOnClick=true,HorizontalScrollbar=true};
        readonly ComboBox type=new ComboBox {Width=138,DropDownStyle=ComboBoxStyle.DropDownList};
        readonly TextBox filter=new TextBox {Width=200};
        readonly Button ok=new Button {Text="Add Selected",Width=150,Enabled=false,DialogResult=DialogResult.OK};
        readonly Label count=new Label {AutoSize=true,Margin=new Padding(6,7,4,0)};
        List<Binding> visible;
        public ChannelPicker(Database database) {
            db=database;
            Text="Add Logical Channels";
            StartPosition=FormStartPosition.CenterParent;
            ClientSize=new Size(635,490);
            MinimumSize=new Size(560,360);
            Padding=new Padding(10);
            options=db.Endpoints().Where(b=>!db.Channels.Any(c=>c.Hardware==b.Hardware)).ToList();
            var bar=new FlowLayoutPanel {Dock=DockStyle.Top, Height=34};
            type.Items.Add("All available");
            type.Items.AddRange(options.Select(b=>db.Devices[b.Device].DisplayKind).Distinct().ToArray());
            bar.Controls.AddRange(new Control[]{type,filter,count});
            var footer=new FlowLayoutPanel {Dock=DockStyle.Bottom, Height=39,FlowDirection=FlowDirection.RightToLeft};
            var cancel=new Button {Text="Cancel",DialogResult=DialogResult.Cancel};
            footer.Controls.AddRange(new Control[]{cancel,ok});
            Controls.Add(list);
            Controls.Add(new Label {Text="TTLOut: waveform   |   TTLInOut: trigger   |   DDS: RF   |   Zotino: analog preview",
                Dock=DockStyle.Bottom,Height=30,TextAlign=ContentAlignment.MiddleLeft});
            Controls.Add(bar); Controls.Add(footer);
            AcceptButton=ok; CancelButton=cancel;
            list.ItemCheck+=delegate(object sender,ItemCheckEventArgs e) {
                if(e.NewValue==CheckState.Checked) picked.Add(visible[e.Index].Hardware);
                else picked.Remove(visible[e.Index].Hardware);
                ShowCount();
            };
            type.SelectedIndexChanged+=delegate {RefreshList();};
            filter.TextChanged+=delegate {RefreshList();};
            type.SelectedIndex=0;
        }
        void ShowCount() {
            count.Text=visible.Count+" available   /   "+picked.Count+" selected";
            ok.Enabled=picked.Count>0;
        }
        void RefreshList() {
            list.Items.Clear();
            visible=options.Where(b=>(type.SelectedIndex==0 || db.Devices[b.Device].DisplayKind==type.Text) &&
                b.Hardware.IndexOf(filter.Text,StringComparison.OrdinalIgnoreCase)>=0).ToList();
            foreach(var b in visible) {
                var dev=db.Devices[b.Device];
                var args=dev.Get("arguments");
                string address=args.Get("channel").Text;
                string detail=dev.Kind=="AD9910"?args.Get("cpld_device").Text+"   /   CS "+args.Get("chip_select").Text:
                    address==""?"":"RTIO "+address;
                list.Items.Add(b.Hardware+"       "+dev.DisplayKind+"       "+detail,picked.Contains(b.Hardware));
            }
            ShowCount();
        }
        internal Database Result() {
            var next=db.Copy();
            int id=0;
            foreach(var b in options.Where(p=>picked.Contains(p.Hardware))) {
                while(next.Channels.Any(c=>c.Id==id)) id++;
                string name=b.Device+(b.Port<0?"":"_"+b.Port);
                while(next.Channels.Any(c=>String.Equals(c.Name,name,StringComparison.OrdinalIgnoreCase))) name+="_";
                next.Channels.Add(new Binding {Device=b.Device,Port=b.Port,Id=id++,Name=name,Description=""});
            }
            next.Validate();
            return next;
        }
    }
}
