using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using DataStructures;
using Kind = DataStructures.HardwareChannel.HardwareConstants.ChannelTypes;

namespace WordGenerator
{
    // Keep the original widgets, their event handlers and their bindings. Only move them.
    internal static class ChannelRows
    {
        internal static void Reposition(Control parent, List<int> ids)
        {
            var slots = new SortedSet<int>();
            var rank = new Dictionary<int,int>();
            for(int i=0;i<ids.Count;i++) rank.Add(ids[i],i);
            foreach(Control row in parent.Controls)
                if(row.Tag is int && rank.ContainsKey((int)row.Tag)) slots.Add(row.Top);
            if(slots.Count!=ids.Count) return;
            int[] positions=new int[slots.Count];
            slots.CopyTo(positions);
            parent.SuspendLayout();
            try
            {
                foreach(Control row in parent.Controls)
                {
                    int i;
                    if(row.Tag is int && rank.TryGetValue((int)row.Tag,out i)) row.Top=positions[i];
                }
            }
            finally {parent.ResumeLayout();}
        }

        internal static void Bind(Label handle, Control row, Kind type, int id, ToolTip tip)
        {
            row.Tag=id;
            handle.Cursor=Cursors.SizeNS;
            tip.SetToolTip(handle, (tip.GetToolTip(handle)+"\nDrag to move. Right-click to sort.").Trim());
            Rectangle threshold=Rectangle.Empty;
            Control target=null;
            Color oldColor=Color.Empty;
            Action clear=delegate {
                if(target!=null && !target.IsDisposed) target.BackColor=oldColor;
                target=null;
            };
            handle.MouseDown+=delegate(object sender,MouseEventArgs e){
                if(e.Button==MouseButtons.Right && handle.ContextMenuStrip==null) AttachMenu(handle,type,id);
                if(e.Button!=MouseButtons.Left) return;
                Size size=SystemInformation.DragSize;
                threshold=new Rectangle(e.X-size.Width/2,e.Y-size.Height/2,size.Width,size.Height);
                handle.Capture=true;
            };
            handle.MouseMove+=delegate(object sender,MouseEventArgs e){
                if(e.Button!=MouseButtons.Left || threshold.IsEmpty || row.Parent==null) return;
                clear();
                if(threshold.Contains(e.Location)) return;
                Control panel=row.Parent;
                Point point=panel.PointToClient(handle.PointToScreen(e.Location));
                if(!panel.ClientRectangle.Contains(point)) return;
                foreach(Control item in panel.Controls)
                    if(item.Tag is int && (int)item.Tag!=id && point.Y>=item.Top && point.Y<item.Bottom)
                    {
                        target=item;
                        oldColor=item.BackColor;
                        item.BackColor=SystemColors.Highlight;
                        break;
                    }
            };
            handle.MouseUp+=delegate(object sender,MouseEventArgs e){
                int destination=-1;
                if(e.Button==MouseButtons.Left && target!=null && row.Parent!=null)
                {
                    Point point=row.Parent.PointToClient(handle.PointToScreen(e.Location));
                    if(row.Parent.ClientRectangle.Contains(point) && point.Y>=target.Top && point.Y<target.Bottom)
                        destination=ChannelOrder.Ids(type).IndexOf((int)target.Tag);
                }
                clear();
                threshold=Rectangle.Empty;
                if(destination>=0) Move(type,id,destination);
            };
            handle.MouseCaptureChanged+=delegate {if(!handle.Capture) {clear();threshold=Rectangle.Empty;}};
        }

        private static void AttachMenu(Label handle,Kind type,int id)
        {
            var menu=new ContextMenuStrip();
            handle.ContextMenuStrip=menu;
            handle.Disposed+=delegate {menu.Dispose();};
            menu.Items.Add("Move to top",null,delegate {Move(type,id,0);});
            menu.Items.Add("Move up",null,delegate {Move(type,id,ChannelOrder.Ids(type).IndexOf(id)-1);});
            menu.Items.Add("Move down",null,delegate {Move(type,id,ChannelOrder.Ids(type).IndexOf(id)+1);});
            menu.Items.Add("Move to bottom",null,delegate {Move(type,id,ChannelOrder.Ids(type).Count-1);});
            menu.Items.Add("Move to row...",null,delegate {ChoosePosition(handle,type,id);});
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Name A to Z",null,delegate {Sort(type,true,false);});
            menu.Items.Add("Name Z to A",null,delegate {Sort(type,true,true);});
            menu.Items.Add("Logical ID descending",null,delegate {Sort(type,false,true);});
            menu.Items.Add("Restore logical ID order",null,delegate {Sort(type,false,false);});
            menu.Opening+=delegate {
                var ids=ChannelOrder.Ids(type);
                int index=ids.IndexOf(id);
                menu.Items[0].Enabled=menu.Items[1].Enabled=index>0;
                menu.Items[2].Enabled=menu.Items[3].Enabled=index>=0 && index<ids.Count-1;
            };
        }

        private static void ChoosePosition(Control owner,Kind type,int id)
        {
            var ids=ChannelOrder.Ids(type);
            using(var dialog=new Form {Text="Move "+type+" #"+id,ClientSize=new Size(244,106),
                StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
                MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false})
            {
                var input=new NumericUpDown {Left=134,Top=15,Width=90,Minimum=1,Maximum=ids.Count,Value=ids.IndexOf(id)+1};
                var ok=new Button {Text="Move",Left=68,Top=62,DialogResult=DialogResult.OK};
                var cancel=new Button {Text="Cancel",Left=150,Top=62,DialogResult=DialogResult.Cancel};
                dialog.Controls.AddRange(new Control[]{input,ok,cancel,new Label {Text="Row (1 - "+ids.Count+")",Left=15,Top=18,AutoSize=true}});
                dialog.AcceptButton=ok; dialog.CancelButton=cancel;
                if(dialog.ShowDialog(owner)==DialogResult.OK) Move(type,id,(int)input.Value-1);
            }
        }

        private static void Move(Kind type,int id,int index)
        {
            var draft=ChannelOrder.Draft();
            if(draft.Move(type,Storage.settingsData.logicalChannelManager.GetDeviceCollection(type),id,index))
                Apply(draft,type);
        }

        private static void Sort(Kind type,bool byName,bool descending)
        {
            var draft=ChannelOrder.Draft();
            draft.Sort(type,Storage.settingsData.logicalChannelManager.GetDeviceCollection(type),byName,descending);
            Apply(draft,type);
        }

        private static void Apply(ChannelOrder draft,Kind type)
        {
            draft.Apply();
            if(MainClientForm.instance!=null) MainClientForm.instance.ReorderChannels(type);
        }
    }

    public partial class MainClientForm
    {
        internal void ReorderChannels(Kind type)
        {
            var ids=ChannelOrder.Ids(type);
            sequencePage.ReorderChannels(type,ids);
            overridePage.ReorderChannels(type,ids);
        }
    }

    public partial class OverridePage
    {
        internal void ReorderChannels(Kind type,List<int> ids)
        {
            ChannelRows.Reposition(type==Kind.digital ? digitalOverridePanel : analogOverridePanel,ids);
        }
    }
}

namespace WordGenerator.Controls
{
    public partial class SequencePage
    {
        internal void ReorderChannels(Kind type,List<int> ids)
        {
            if(type==Kind.digital)
            {
                digitalGrid.ReloadChannels();
                ChannelRows.Reposition(digitalChannelLabelsPanel,ids);
            }
            else
            {
                ChannelRows.Reposition(analogChannelLabelsPanel,ids);
                analogPreviewPane.redrawBuffer();
                analogPreviewPane.Invalidate();
            }
        }
    }
}
