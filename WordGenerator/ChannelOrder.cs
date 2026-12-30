using System;
using System.IO;
using System.Collections.Generic;
using System.Windows.Forms;
using DataStructures;
using Kind = DataStructures.HardwareChannel.HardwareConstants.ChannelTypes;

namespace WordGenerator
{
    // A layout contains only logical IDs. It never changes the channel dictionary or sequence.
    internal sealed class ChannelOrder
    {
        private readonly Dictionary<Kind,List<int>> rows = new Dictionary<Kind,List<int>>();
        private static ChannelOrder current = new ChannelOrder();
        private static SettingsData owner;
        private static string filename;

        internal static List<int> Ids(Kind type, ChannelCollection collection)
        {
            return current.Resolve(type, collection);
        }

        internal static List<int> Ids(Kind type)
        {
            return Ids(type, Storage.settingsData.logicalChannelManager.GetDeviceCollection(type));
        }

        internal List<int> Resolve(Kind type, ChannelCollection collection)
        {
            List<int> saved;
            List<int> available = collection.getSortedChannelIDList();
            if (!rows.TryGetValue(type,out saved)) return available;
            var result = new List<int>();
            var seen = new HashSet<int>();
            foreach (int id in saved)
                if (collection.Channels.ContainsKey(id) && seen.Add(id)) result.Add(id);
            foreach (int id in available)
                if (seen.Add(id)) result.Add(id);
            return result;
        }

        internal static ChannelOrder Draft()
        {
            var draft = new ChannelOrder();
            foreach (var entry in current.rows) draft.rows.Add(entry.Key,new List<int>(entry.Value));
            return draft;
        }

        internal bool Move(Kind type, ChannelCollection channels, int id, int position)
        {
            var ids = Resolve(type,channels);
            int index = ids.IndexOf(id);
            if (index<0 || position<0 || position>=ids.Count || position==index) return false;
            ids.RemoveAt(index);
            ids.Insert(position,id);
            rows[type]=ids;
            return true;
        }

        internal void Sort(Kind type,ChannelCollection channels,bool byName,bool descending)
        {
            if (!byName && !descending) { rows.Remove(type); return; }
            var ids=channels.getSortedChannelIDList();
            ids.Sort(delegate(int left,int right) {
                int a=descending ? right : left, b=descending ? left : right;
                if(!byName) return a.CompareTo(b);
                int cmp=StringComparer.CurrentCultureIgnoreCase.Compare(
                    channels.Channels[a].Name,channels.Channels[b].Name);
                return cmp==0 ? left.CompareTo(right) : cmp;
            });
            rows[type]=ids;
        }

        internal static void UseSettings(SettingsData settings,string path)
        {
            bool same = owner!=null && Object.ReferenceEquals(owner,settings);
            owner=settings;
            try
            {
                string key=String.IsNullOrEmpty(path) ? "default" : Path.GetFullPath(path).ToUpperInvariant();
                string hash;
                using(var sha=System.Security.Cryptography.SHA256.Create())
                    hash=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key))).Replace("-","");
                var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Cicero","ChannelOrder");
                string next=Path.Combine(folder,hash+".txt");
                if(same && next==filename) return;
                filename=next;
                if(!same) current=Read(filename);
                else current.Write(filename); // Settings Save As carries the current layout.
            }
            catch(Exception e)
            {
                filename=null;
                if(!same) current=new ChannelOrder();
                MessageBox.Show("Channel layout unavailable. "+e.Message,"Cicero");
            }
        }

        internal void Apply()
        {
            current=this;
            try { Write(filename); }
            catch(Exception e) { MessageBox.Show("Order applied for this session only. "+e.Message,"Cicero"); }
        }

        internal static ChannelOrder Read(string file)
        {
            var result=new ChannelOrder();
            if(!File.Exists(file)) return result;
            foreach(string line in File.ReadAllLines(file))
            {
                var fields=line.Split(',');
                Kind type;
                if(!Enum.TryParse<Kind>(fields[0],out type) || !Enum.IsDefined(typeof(Kind),type)) continue;
                var ids=new List<int>();
                for(int i=1;i<fields.Length;i++)
                {
                    int id;
                    if(int.TryParse(fields[i],out id)) ids.Add(id);
                }
                result.rows[type]=ids;
            }
            return result;
        }

        internal void Write(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(var writer=new StreamWriter(tmp))
                    foreach(var pair in rows)
                        writer.WriteLine(pair.Key+","+String.Join(",",pair.Value));
                if(File.Exists(file)) File.Replace(tmp,file,null);
                else File.Move(tmp,file);
            }
            finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}
