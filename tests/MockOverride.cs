using System;
using System.IO;
class MockOverride {
    static int Main(string[] args){
        if(args.Length==1 && args[0]=="resident.py"){
            var mode=Environment.GetEnvironmentVariable("CICERO_MOCK_REPLY");
            var trace=Environment.GetEnvironmentVariable("CICERO_SIM_TRACE");
            Action<string> logEvent=t=>{if(trace!=null)File.AppendAllText(trace,t+"\n");};
            for(;;){
                string line=Console.ReadLine();
                if(line==null)return 0;
                string[] fields=line.TrimStart((char)65279,'[').Split(',');
                string id=fields[0];
                if(fields[1]=="0"){Console.WriteLine("RELEASED");return 0;}
                if(fields[1]=="1"){
                    logEvent("load");
                    if(mode=="badload")return 5;
                    if(mode=="slowload"){System.Threading.Thread.Sleep(500);continue;}
                    Console.WriteLine("LOADED "+id);continue;
                }
                if(mode=="stall")continue;
                if(mode=="stale"){Console.WriteLine("READY 0");continue;}
                logEvent("ready");
                Console.WriteLine("READY "+id);
                if(mode=="echo32")System.Threading.Thread.Sleep(Environment.GetEnvironmentVariable("CICERO_ECHO_CYCLES")=="256"?65536:32000);
                if(mode!="early")System.Threading.Thread.Sleep(60);
                Console.WriteLine("DONE "+(mode=="badfinish"?"0":id));
            }
        }
        if(args.Length==1 && args[0]=="shot.py"){
            if(File.ReadAllText("shot.py").Contains("FAIL_TEST"))return 0;
            Console.WriteLine("CICERO_NI_READY");
            System.Threading.Thread.Sleep(100);
            Console.WriteLine("CICERO_NI_DONE");
            return 0;
        }
        if(args.Length!=1 || args[0]!="live.py")return 2;
        string log=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"mock.log");
        File.AppendAllText(log,"Connected;");
        while(true){
            Console.WriteLine("CICERO_READY");
            string line=Console.ReadLine();
            if(line==null)return 3;
            if(line.StartsWith("-3 "))continue;
            File.AppendAllText(log,line+";");
            if(line.StartsWith("-1 "))break;
        }
        Console.WriteLine("CICERO_OVERRIDE_COMPLETED");
        return 0;
    }
}
