using System;
using System.Globalization;
using System.IO;
namespace WordGenerator.Artiq {
    // Small expression grammar. Compile once per segment, never evaluate user code.
    internal sealed class DdsFormula {
        readonly string src;
        readonly double duration;
        int pos,depth;
        DdsFormula(string text,double ns){src=text;duration=ns;}
        internal static Func<double,double> Parse(string text,double ns){
            if(String.IsNullOrWhiteSpace(text)||text.Length>256)throw new InvalidDataException("Enter a formula (1-256 characters).");
            var p=new DdsFormula(text,ns);
            var result=p.Expression(0);
            p.Space();
            if(p.pos!=text.Length)throw p.Error("Unexpected input");
            return result;
        }
        InvalidDataException Error(string what){return new InvalidDataException(what+" at column "+(pos+1)+".");}
        char Current {get{return pos<src.Length?src[pos]:'\0';}}
        void Space(){while(char.IsWhiteSpace(Current))pos++;}
        bool Take(char token){Space();if(Current!=token)return false;pos++;return true;}
        void Close(){if(!Take(')'))throw Error("Expected ')'");}
        static double Finite(double x){
            if(Double.IsNaN(x)||Double.IsInfinity(x))throw new InvalidDataException("Non-finite result. Check division and function domains.");
            return x;
        }
        Func<double,double> Expression(int min){
            if(++depth>32)throw Error("Expression too deeply nested");
            Func<double,double> value;
            if(Take('-')){var negative=Expression(3);value=u=>-negative(u);}
            else if(Take('+'))value=Expression(3);
            else if(Take('(')){value=Expression(0);Close();}
            else value=Atom();
            while(true){
                Space();char op=Current;
                int level=op=='+'||op=='-'?1:op=='*'||op=='/'?2:op=='^'?3:-1;
                if(level<min)break;
                pos++;
                var left=value;var right=Expression(op=='^'?level:level+1);
                value=u=>{
                    double a=left(u),b=right(u);
                    return Finite(op=='+'?a+b:op=='-'?a-b:op=='*'?a*b:op=='/'?a/b:Math.Pow(a,b));
                };
            }
            depth--;return value;
        }
        Func<double,double> Atom(){
            int start=pos;
            if(char.IsDigit(Current)||Current=='.'){
                while(char.IsDigit(Current)||Current=='.')pos++;
                if(Current=='e'||Current=='E'){
                    pos++;if(Current=='-'||Current=='+')pos++;
                    while(char.IsDigit(Current))pos++;
                }
                double x;
                if(!Double.TryParse(src.Substring(start,pos-start),NumberStyles.Float,CultureInfo.InvariantCulture,out x))throw Error("Invalid number");
                Finite(x);return u=>x;
            }
            if(!char.IsLetter(Current))throw Error("Expected number, variable or function");
            while(char.IsLetter(Current))pos++;
            string name=src.Substring(start,pos-start);
            switch(name){
                case "pi":return u=>Math.PI;
                case "e":return u=>Math.E;
                case "u":return u=>u;
                case "t":return u=>u*duration;
                case "T":return u=>duration;
            }
            if(!Take('('))throw Error("Unknown variable "+name);
            var a=Expression(0);
            if(name=="min"||name=="max"||name=="pow"){
                if(!Take(','))throw Error("Expected ','");
                var b=Expression(0);Close();
                return u=>Finite(name=="min"?Math.Min(a(u),b(u)):name=="max"?Math.Max(a(u),b(u)):Math.Pow(a(u),b(u)));
            }
            Close();
            Func<double,double> fn;
            switch(name){
                case "sin":fn=Math.Sin;break;
                case "cos":fn=Math.Cos;break;
                case "tan":fn=Math.Tan;break;
                case "tanh":fn=Math.Tanh;break;
                case "exp":fn=Math.Exp;break;
                case "log":fn=Math.Log;break;
                case "sqrt":fn=Math.Sqrt;break;
                case "abs":fn=Math.Abs;break;
                case "asin":fn=Math.Asin;break;
                case "acos":fn=Math.Acos;break;
                case "atan":fn=Math.Atan;break;
                default:throw Error("Unknown function "+name);
            }
            return u=>Finite(fn(a(u)));
        }
    }
}
