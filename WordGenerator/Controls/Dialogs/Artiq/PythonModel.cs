using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace WordGenerator.Artiq {
    // Read only static Python literals. Types are determined by the two model roots,
    // never by a type name in the file. Internal runtime caches are excluded.
    internal static class PythonModel {
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static FieldInfo[] Fields(Type t){
            return t.GetFields(BindingFlags.Instance|BindingFlags.Public).Where(f=>f.Name!="Id").ToArray();
        }
        static Value Pack(object obj){
            if(obj==null)return new Value{Literal="None"};
            if(obj is string)return Value.String((string)obj);
            if(obj is double)return new Value{Literal=((double)obj).ToString("R",Inv)};
            if(obj.GetType().IsPrimitive)return new Value{Literal=Convert.ToString(obj,Inv)};
            if(obj is IEnumerable)return new Value{Items=((IEnumerable)obj).Cast<object>().Select(Pack).ToList()};
            var map=Value.Map();
            foreach(var f in Fields(obj.GetType()))map.Fields.Add(f.Name,Pack(f.GetValue(obj)));
            return map;
        }
        static object Unpack(Value v,Type t){
            if(v.Literal=="None"){
                if(t==typeof(string)||t==typeof(SingleQubitRb)||t==typeof(ChannelGroup)||t==typeof(RamanGroup)||t==typeof(WaveSegment[]))return null;
                throw new InvalidDataException("Unexpected None for "+t.Name);
            }
            if(t==typeof(string)&&v.Literal!=null&&v.Literal.StartsWith("\""))return v.Text;
            if(t==typeof(bool)&&(v.Literal=="True"||v.Literal=="False"))return v.Literal=="True";
            if(t==typeof(int))return int.Parse(v.Literal,Inv);
            if(t==typeof(long))return long.Parse(v.Literal,Inv);
            if(t==typeof(double)){
                double number=double.Parse(v.Literal,NumberStyles.Float,Inv);
                if(!double.IsInfinity(number)&&!double.IsNaN(number))return number;
            }
            if(v.Items!=null&&(t.IsArray||t.IsGenericType&&t.GetGenericTypeDefinition()==typeof(List<>))){
                var element=t.IsArray?t.GetElementType():t.GetGenericArguments()[0];
                var list=t.IsArray?(IList)Array.CreateInstance(element,v.Items.Count):(IList)Activator.CreateInstance(t);
                for(int i=0;i<v.Items.Count;i++){
                    var x=Unpack(v.Items[i],element);
                    if(x==null)throw new InvalidDataException("Empty list item.");
                    if(t.IsArray)list[i]=x;else list.Add(x);
                }
                return list;
            }
            if(v.Fields==null||t.IsPrimitive||t==typeof(string)||t.IsArray||t.IsGenericType)throw new InvalidDataException("Expected "+t.Name);
            var target=Activator.CreateInstance(t);
            var fields=Fields(t);
            foreach(var kv in v.Fields){
                var f=fields.SingleOrDefault(x=>x.Name==kv.Key);
                if(f==null)throw new InvalidDataException("Unknown "+t.Name+" field: "+kv.Key);
                f.SetValue(target,Unpack(kv.Value,f.FieldType));
            }
            foreach(var f in fields)if(!v.Fields.ContainsKey(f.Name)&&!(t==typeof(SingleQubitRb)&&f.Name=="Interleave"))throw new InvalidDataException("Missing "+t.Name+" field: "+f.Name);
            return target;
        }
        static void CheckGroup(FastGroup g){
            if(String.IsNullOrWhiteSpace(g.Name)||g.Steps.Count==0||g.Steps.Count>4096)throw new InvalidDataException("Use a named group with 1 to 4096 steps.");
            if(g.Steps.Any(s=>s.AnalogIndex!=-1))throw new InvalidDataException("Analog groups are local to a .seq file. Use the main Save Sequence command.");
            foreach(var s in g.Steps){
                if(s.Ns<1||s.Ns>1000000000000L||s.Repeat<1||s.Repeat>4096||s.Name==null||s.DurationVariable==null||s.FrequencyVariable==null||s.DurationUnit<0||s.DurationUnit>3||
                   s.Bindings.Any(b=>String.IsNullOrEmpty(b.Target)||String.IsNullOrEmpty(b.Variable))||
                   s.Cells.Any(c=>String.IsNullOrEmpty(c.Device)||!new[]{"Constant","RAM","Inherit","Off"}.Contains(c.Mode)||c.Mode=="RAM"&&(c.Wave==null||c.Wave.Segments==null)))
                    throw new InvalidDataException("Invalid sequence step.");
            }
        }
        // Keep Python functions authoritative, with one reference per expression.
        static void Expressions(Value v,Func<string,string,string> translate){
            if(v.Items!=null)foreach(var child in v.Items)Expressions(child,translate);
            if(v.Fields==null)return;
            if(v.Fields.ContainsKey("AmFormula")&&v.Fields.ContainsKey("PmFormula")){
                var parts=v.Get("Shape").Text.Split('/');
                if(parts.Length==2&&parts[0]=="Formula")v.Fields["AmFormula"]=Value.String(translate("am",v.Get("AmFormula").Text));
                if(parts.Last()=="Formula")v.Fields["PmFormula"]=Value.String(translate("pm",v.Get("PmFormula").Text));
            }
            foreach(var child in v.Fields.Values)Expressions(child,translate);
        }
        static void Functions(string text,Dictionary<string,string> functions){

            string pending=null;
            int line=0;
            foreach(var raw in text.Replace("\r","").Split('\n')){
                line++;
                string trimmed=raw.Trim();
                if(trimmed==""||trimmed.StartsWith("#"))continue;
                if(pending!=null){
                    if(!Char.IsWhiteSpace(raw[0])||!trimmed.StartsWith("return ")||trimmed.Contains("^"))
                        throw new InvalidDataException("Line "+line+": expected an indented return expression. Use ** for powers.");
                    string expression=trimmed.Substring(7).Trim().Replace("**","^");
                    DdsFormula.Parse(expression,1);
                    functions.Add(pending,expression);pending=null;continue;
                }
                if(trimmed=="from math import *")continue;
                var def=Regex.Match(raw,@"^def ((?:am|pm)_[0-9]+)\(u,\s*t,\s*T\):\s*$");
                if(!def.Success)throw new InvalidDataException("Line "+line+": unsupported Python statement.");
                pending=def.Groups[1].Value;
            }
            if(pending!=null)throw new InvalidDataException("Missing return in "+pending);

        }
        internal static string Write(object model){
            if(model is FastGroup)CheckGroup((FastGroup)model);
            else if(!(model is DdsCell))throw new InvalidDataException("Unknown model.");
            var definition=Pack(model);
            var functions=new System.Text.StringBuilder();
            int index=0;
            Expressions(definition,(kind,expr)=>{
                DdsFormula.Parse(expr,1);
                string name=kind+"_"+(++index);
                functions.Append("def "+name+"(u, t, T):\n    return "+expr.Replace("\r"," ").Replace("\n"," ").Replace("^","**")+"\n\n");
                return "@"+name;
            });
            return "# Cicero ARTIQ editable definition v1 (no hardware commands)\n"+
                (index==0?"":"from math import *\n\n"+functions.ToString())+
                (model is FastGroup?"sequence":"waveform")+" = "+definition.Format()+"\n";
        }
        internal static object Read(string text,bool sequence){
            if(text.Length>4194304)throw new InvalidDataException("File too large.");
            var header=Regex.Match(text,@"(?m)^(waveform|sequence)[ \t]*=");
            if(!header.Success&&sequence)return ReadPulses(text);
            if(!header.Success||header.Groups[1].Value!=(sequence?"sequence":"waveform"))
                throw new InvalidDataException("Expected a Cicero "+(sequence?"sequence":"waveform")+" definition.");
            var functions=new Dictionary<string,string>();
            Functions(text.Substring(0,header.Index),functions);
            var definition=new StaticReader(text.Substring(header.Index+header.Length)).Single();
            Expressions(definition,(kind,reference)=>{
                if(!reference.StartsWith("@"))return reference;
                string name=reference.Substring(1);
                if(!name.StartsWith(kind+"_")||!functions.ContainsKey(name))throw new InvalidDataException("Unknown function "+name);
                string expression=functions[name];functions.Remove(name);return expression;
            });
            if(functions.Count!=0)throw new InvalidDataException("Unreferenced function: "+functions.Keys.First());
            var obj=Unpack(definition,sequence?typeof(FastGroup):typeof(DdsCell));
            if(sequence)CheckGroup((FastGroup)obj);
            return obj;
        }
        // A straight-line pulse fragment assumes low inputs and ends low.
        static FastGroup ReadPulses(string text){
            var g=new FastGroup{Name="Imported TTL"};
            int line=0;
            foreach(string raw in text.Split('\n')){
                line++;
                string statement=raw.Split('#')[0].Trim();
                if(statement=="")continue;
                var m=Regex.Match(statement,@"^(?:self\.(ttl[0-9]+)\.pulse|delay)\s*\(\s*([0-9]+(?:\.[0-9]+)?)\s*\*\s*(ns|us|ms|s)\s*\)$");
                if(!m.Success)throw new InvalidDataException("Line "+line+": expected self.ttl4.pulse(10*us) or delay(2*us). Import a straight-line fragment or an editable sequence definition.");
                var unit=m.Groups[3].Value;
                decimal n=decimal.Parse(m.Groups[2].Value,Inv)*(unit=="s"?1000000000:unit=="ms"?1000000:unit=="us"?1000:1);
                if(n<1||n>1000000000000m||decimal.Truncate(n)!=n)throw new InvalidDataException("Line "+line+": expected whole ns.");
                string key=m.Groups[1].Value;
                var step=new FastStep{Name=key==""?"Delay":key+" pulse",Ns=(long)n};
                if(key!=""){
                    if(g.Steps.Count>0&&g.Steps.Last().High.Contains(key))throw new InvalidDataException("Line "+line+": separate pulses with a delay.");
                    step.High.Add(key);
                }
                g.Steps.Add(step);
                if(g.Steps.Count>4096)throw new InvalidDataException("Too many steps.");
            }
            var devices=g.Steps.SelectMany(s=>s.High).Distinct().ToList();
            if(devices.Count==0||devices.Count>128)throw new InvalidDataException("Expected TTL pulses on 1 to 128 outputs.");
            foreach(var s in g.Steps)s.Low.AddRange(devices.Except(s.High));
            CheckGroup(g);
            return g;
        }
    }
}