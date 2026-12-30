using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Data;
using System.Text;
using System.Windows.Forms;

namespace WordGenerator.Controls
{
    public partial class DigitalChannelLabelsPanel : UserControl
    {
        public List<Label> channelLabels;

        internal void RefreshLocks(){
            if(channelLabels==null)return;
            foreach(var label in channelLabels){
                var name=label as LineName;
                if(name==null)continue;
                bool locked=DigitalGrid.Reserved((int)name.Tag);
                if(name.Locked==locked)continue;
                name.Locked=locked;
                name.Padding=locked?new Padding(16,0,0,0):Padding.Empty;
                name.AccessibleDescription=locked?"ARTIQ reserved trigger":"";
                toolTip1.SetToolTip(name,(locked?"ARTIQ reserved trigger / rising edge\n":"")+name.Description);
                name.Invalidate();
            }
        }
        internal sealed class LineName : Label {
            internal bool Locked;
            internal string Description;
            protected override void OnPaint(PaintEventArgs e){
                base.OnPaint(e);
                if(!Locked)return;
                int y=(Height-12)/2;
                var g=e.Graphics;
                var ink=BackColor.GetBrightness()>.62f?Brushes.Black:Brushes.White;
                var pen=ink==Brushes.White?Pens.White:Pens.Black;
                g.DrawArc(pen,5,y,6,6,180,180);
                g.DrawLine(pen,5,y+3,5,y+5);
                g.DrawLine(pen,11,y+3,11,y+5);
                g.FillRectangle(ink,3,y+5,11,7);
                using(var gap=new SolidBrush(BackColor))g.FillRectangle(gap,8,y+7,1,3);
            }
        }
        public int rowHeight; 

        public DigitalChannelLabelsPanel()
        {
            InitializeComponent();
            this.BorderStyle = BorderStyle.FixedSingle;
            this.AutoScroll = true;
        }

       

        public void layout()
        {
            this.SuspendLayout();
            if (channelLabels != null)
            {
                foreach (Label lbl in channelLabels)
                {
                    this.Controls.Remove(lbl);
                    lbl.Dispose();
                }

                channelLabels.Clear();
            }
            else
                channelLabels = new List<Label>();

            this.ResumeLayout(true);

            this.SuspendLayout();

            List<int> digitalIDs = ChannelOrder.Ids(DataStructures.HardwareChannel.HardwareConstants.ChannelTypes.digital);

            for (int i = 0; i < digitalIDs.Count; i++)
            {
                Label fillerLbl = new Label();
                fillerLbl.Text = "";
                fillerLbl.Width = 18;
                fillerLbl.Height = rowHeight;
                fillerLbl.Location = new Point(this.Width-20, i * rowHeight);
                fillerLbl.TextAlign = ContentAlignment.MiddleRight;
                fillerLbl.AutoEllipsis = true;
                fillerLbl.AutoSize = false;

                

                int digitalID = digitalIDs[i];
                var lbl = new LineName();
                lbl.Text = Storage.settingsData.logicalChannelManager.ChannelCollections[DataStructures.HardwareChannel.HardwareConstants.ChannelTypes.digital].Channels[digitalID].Name;
                lbl.Width = this.Width - 40;
                lbl.Height = rowHeight;
                lbl.Location = new Point(20, i * rowHeight);
                lbl.TextAlign = ContentAlignment.MiddleRight;
                lbl.AutoEllipsis = true;
                lbl.AutoSize = false;

                this.toolTip1.SetToolTip(lbl, Storage.settingsData.logicalChannelManager.Digitals[digitalID].Description);
                
                

                Label idLbl = new Label();
                idLbl.Width = 20;
                idLbl.Height = rowHeight;
                idLbl.Text = digitalID.ToString();
                idLbl.Location = new Point(0, i * rowHeight);
                idLbl.TextAlign = ContentAlignment.MiddleLeft;

                this.toolTip1.SetToolTip(idLbl, Storage.settingsData.logicalChannelManager.Digitals[digitalID].Description);

                Color bCol = DigitalGrid.ChannelColor(digitalID);

                lbl.BackColor = bCol;
                idLbl.BackColor = bCol;
                fillerLbl.BackColor = bCol;

                lbl.ForeColor = Color.White;
                idLbl.ForeColor = Color.White;

                ChannelRows.Bind(lbl,lbl,DataStructures.HardwareChannel.HardwareConstants.ChannelTypes.digital,digitalID,toolTip1);
                ChannelRows.Bind(idLbl,idLbl,DataStructures.HardwareChannel.HardwareConstants.ChannelTypes.digital,digitalID,toolTip1);
                lbl.Description=toolTip1.GetToolTip(lbl);
                channelLabels.Add(lbl);
                channelLabels.Add(idLbl);
   //             channelLabels.Add(fillerLbl);

 
            }

            this.Controls.AddRange(channelLabels.ToArray());
            RefreshLocks();

            this.ResumeLayout();

        }

        private void DigitalChannelLabelsPanel_Load(object sender, EventArgs e)
        {

        }
    }
}

