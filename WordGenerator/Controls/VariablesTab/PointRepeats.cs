using System;
using System.Collections.Generic;
using DataStructures;

namespace WordGenerator.Controls
{
    // Use only native ListData and Variable fields. No new serialized types.
    internal static class PointRepeats
    {
        internal const string Name = "CiceroRepeatIndex";
        internal const string Marker = "Cicero Set Repeat - zero-based shot within point";
        internal static int Last { get { return ListData.NLists - 1; } }

        internal static bool ValidIteration(SequenceData s, int i)
        {
            return s != null && s.Lists.ListLocked && i >= 0 && i < s.Lists.iterationsCount();
        }

        internal static int Count(SequenceData s)
        {
            if (s.Lists.ListLocked) throw new InvalidOperationException("Unlock Lists before setting repeats.");
            Variable owner = null;
            foreach (var v in s.Variables)
            {
                if (v.VariableName == Name)
                {
                    if (owner != null || v.Description != Marker || !v.ListDriven || v.ListNumber != Last+1 ||
                        v.IsSpecialVariable || v.DerivedVariable || v.PermanentVariable)
                        throw new InvalidOperationException(Name + " is already in use or was edited.");
                    owner = v;
                }
                else if (v.ListDriven && v.ListNumber == Last+1)
                    throw new InvalidOperationException("List 10 is bound to another variable. No data changed.");
            }
            var data = s.Lists.Lists[Last];
            if (owner == null)
            {
                if (s.Lists.ListEnabled[Last] || (data != null && data.Count != 0))
                    throw new InvalidOperationException("Set Repeat needs an empty, disabled List 10.");
                return 0;
            }
            if (!s.Lists.ListEnabled[Last] || data == null || data.Count == 0)
                throw new InvalidOperationException("Restore the repeat list or remove the helper variable first.");
            for (int i=0; i<data.Count; ++i)
                if (data[i] != i) throw new InvalidOperationException("List 10 was edited. No data changed.");
            return data.Count;
        }

        internal static void Apply(SequenceData s, int count, List<double>[] rows)
        {
            int old = Count(s);
            if (count < 1 || count > 100000) throw new InvalidOperationException("Enter 1 to 100000 shots per point.");
            var lists = s.Lists;
            if (rows[Last] == null || rows[Last].Count != old)
                throw new InvalidOperationException("List 10 contains unsaved edits.");
            for (int k=0; k<old; ++k)
                if (rows[Last][k] != k) throw new InvalidOperationException("List 10 contains unsaved edits.");
            int last = -1;
            long total = count;
            for (int i=0; i<Last; ++i)
            {
                if (!lists.ListEnabled[i]) continue;
                if (!s.Variables.Exists(v => v.ListDriven && v.ListNumber == i+1))
                    throw new InvalidOperationException("Bind List " + (i+1) + " to a variable or disable it.");
                if (rows[i] == null || rows[i].Count == 0)
                    throw new InvalidOperationException("Check the entries in List " + (i+1) + ".");
                if (last < 0 || lists.Cross[last]) total *= rows[i].Count;
                else if (rows[last].Count != rows[i].Count)
                    throw new InvalidOperationException("Parallel lists must be of equal length.");
                if (total > Int32.MaxValue) throw new InvalidOperationException("Too many iterations.");
                last = i;
            }
            if (old == 0 && count == 1) return;
            var values = new List<double>(count);
            for (int i=0; i<count; ++i) values.Add(i);
            if (old == 0)
                s.Variables.Add(new Variable { VariableName=Name, Description=Marker, ListNumber=Last+1, ListDriven=true });
            if (last >= 0) lists.Cross[last] = true;
            lists.Lists[Last] = values;
            lists.ListEnabled[Last] = true;
        }
    }
}
