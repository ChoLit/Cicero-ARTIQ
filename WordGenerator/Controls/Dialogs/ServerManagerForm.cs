using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using DataStructures;

namespace WordGenerator
{
    public partial class ServerManagerForm : Form
    {


        delegate bool boolMessageLogDelegate (EventHandler<MessageEvent> messageLog) ;
        

        public ServerManagerForm()
        {
            InitializeComponent();
            core.SetBounds(button1.Left,button1.Bottom+8,button1.Width,Math.Max(80,textBox1.Bottom-button1.Bottom-10));
            core.Text=Artiq.CorePresence.Status;
            Controls.Add(core);
            this.propertyGrid1.SelectedObject = Storage.settingsData.serverManager;
        }

        readonly Label core=new Label{AutoEllipsis=true,BorderStyle=BorderStyle.Fixed3D,Padding=new Padding(4)};
        async void CheckCore(){
            core.Text="ARTIQ / Checking...";
            string message=await Artiq.CorePresence.Check();
            if(IsDisposed||Disposing)return;
            core.Text=message;core.ForeColor=Artiq.CorePresence.Online?Color.DarkGreen:Color.Firebrick;
            addMessageLogText("ARTIQ",new MessageEvent(message));
        }
        private static boolMessageLogDelegate connectDelegate;
        private static IAsyncResult connectAsyncResult;


        private void button1_Click(object sender, EventArgs e)
        {
            if (Storage.settingsData.serverManager.clearConnections())
            {
                CheckCore();
                // The following call is done async to prevent blocking of the UI thread while networking stuff happens.
                connectDelegate = new boolMessageLogDelegate(Storage.settingsData.serverManager.connectAllEnabledServer);
                AsyncCallback connectDoneCallback = new AsyncCallback(callBack);
                connectAsyncResult = connectDelegate.BeginInvoke(addMessageLogText, connectDoneCallback, null);
                
            }
            else
            {
                addMessageLogText(this, new MessageEvent("Unable to access server manager, as a network connection is currently being attempted."));
            }
        }

        public void callBack(IAsyncResult result)
        {
            if (this.InvokeRequired)
            {
                AsyncCallback cb = new AsyncCallback(callBack);
                this.Invoke(cb, new object[] { result });
            }
            else
            {
                this.propertyGrid1.Refresh();
            }
        }


        public void addMessageLogText(object sender, MessageEvent e)
        {
            WordGenerator.MainClientForm.instance.handleMessageEvent(sender, e);

            if (this.InvokeRequired)
            {
                EventHandler<MessageEvent> ev = new EventHandler<MessageEvent>(addMessageLogText);
                this.BeginInvoke(ev, new object[] { sender, e });
            }
            else
            {
                MessageEvent message = e as MessageEvent;
                if (message != null)
                {
                    textBox1.AppendText(message.MyTime.ToString() + " " + sender.ToString() + ": " + message.ToString() + "\r\n");
                }
                else
                {
                    textBox1.AppendText(sender.ToString() + ": " + e.ToString() + "\r\n");
                }
            }
        }

        private void propertyGrid1_Click(object sender, EventArgs e)
        {

        }
    }
}
namespace WordGenerator.Artiq {
    internal static class CorePresence {
        static int generation;
        static string verified,station;
        internal static string Status="ARTIQ / Not checked";
        internal static bool Online {get{return verified!=null&&station==Stations.Active;}}
        internal static bool Matches(Database db){return Online&&db!=null&&db.Render()==verified;}
        internal static event Action Changed;
        internal static void Invalidate(){
            generation++;verified=null;Status="ARTIQ / Not checked";
            if(Changed!=null)Changed();
        }
        internal static bool Handshake(System.IO.Stream stream){
            var hello=Encoding.ASCII.GetBytes("ARTIQ management\n\0");
            stream.Write(hello,0,hello.Length);
            int reply=stream.ReadByte();
            return reply=='e'||reply=='E';
        }
        static bool Probe(string host){
            using(var socket=new System.Net.Sockets.TcpClient()){
                var connect=socket.BeginConnect(host,1380,null,null);
                using(var wait=connect.AsyncWaitHandle){
                    if(!wait.WaitOne(1500))throw new TimeoutException("Management connection timed out.");
                    socket.EndConnect(connect);
                }
                using(var stream=socket.GetStream()){
                    stream.ReadTimeout=1200;stream.WriteTimeout=1200;
                    return Handshake(stream);
                }
            }
        }
        internal static async System.Threading.Tasks.Task<string> Check(){
            Invalidate();int mark=generation;
            string target="ARTIQ";
            try{
                string file=HardwareManager.Profile;
                station=Stations.Active;
                if(!System.IO.File.Exists(file))return Status="ARTIQ / Not configured";
                var db=Database.Load(file);
                var host=OverridePlan.Address(db);target+=" / "+station+" / "+host;
                var text=db.Render();
                bool ok=await System.Threading.Tasks.Task.Run(()=>Probe(host));
                if(mark!=generation)return Status;
                if(file!=HardwareManager.Profile||Database.Load(file).Render()!=text)throw new InvalidOperationException("Station changed. Check again.");
                if(!ok)throw new InvalidOperationException("Unexpected management reply.");
                verified=text;
                Status=target+" / Core online";
            }catch(Exception ex){if(mark==generation)Status=target+" / Not verified: "+ex.Message;}
            if(mark==generation&&Changed!=null)Changed();
            return Status;
        }
    }
}
