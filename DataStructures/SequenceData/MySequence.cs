
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using DataStructures;
using System.Runtime.Serialization;

namespace DataStructures
{
 
    public class SequenceData2
    {
    
        private struct ListItem
        {
            public uint onCounts;
            public uint offCounts;
            public uint repeats;

            public ListItem(uint onCounts, uint offCounts, uint repeats)
            {
                this.onCounts = onCounts;
                this.offCounts = offCounts;
                this.repeats = repeats;
            }

        }

        public bool computecounts(SequenceData sequence)
        {
            List<ListItem> listItems = new List<ListItem>();
            ListItem item = new ListItem();

            item.repeats = (uint)sequence.generateVariableTimebaseSegments(0, 0.01).nSegmentSamples();
            
            item.offCounts = (uint)(sequence.generateVariableTimebaseSegments(0, 0.01).nMasterSamples() / 2);
            item.onCounts = (uint)(sequence.generateVariableTimebaseSegments(0, 0.01).nMasterSamples() - item.offCounts);
            return false;
        }
    }
}
