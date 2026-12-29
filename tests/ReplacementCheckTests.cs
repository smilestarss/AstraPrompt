using System;
using AstraPrompt;
using Result = AstraPrompt.ReplacementCheck.Result;

// 无窗口、系统剪贴板或网络依赖。时间和读回值均由测试提供。
internal static class ReplacementCheckTests
{
    private const string Original="可以", Edited="回填测试 7391";
    private static int count;

    private static void Check(string name,Result expected,Func<int,string> read,
        bool allowWhole=true,Func<int,bool> focused=null,Func<int,string> id=null,
        int earliest=0, int skipAfter=0,bool alreadyObserved=false)
    {
        var check=new ReplacementCheck(Original,Edited,allowWhole,alreadyObserved);
        for (int t=100;t<=7000;t+=100)
        {
            if (skipAfter!=0 && t>skipAfter && t<4800) continue;
            string editor=id==null ? "A" : id(t);
            var result=check.Observe(t,editor,read(t),focused==null || focused(t));
            if (result==Result.Wait) continue;
            if (result!=expected || t<earliest)
                throw new Exception(name+" at "+t+"ms, got "+result+", expected "+expected);
            count++;
            return;
        }
        throw new Exception(name+" did not terminate");
    }

    public static void Main()
    {
        Check("stable",Result.Confirmed,t=>Edited,earliest:1100);
        Check("late",Result.Confirmed,t=>t<4300 ? Original : Edited,earliest:5300);
        Check("at deadline",Result.Confirmed,t=>t<5000 ? Original : Edited,earliest:6000);
        Check("reverted",Result.Reverted,t=>t<600 ? Edited : Original);
        Check("reverted after whole",Result.Reverted,t=>Original,alreadyObserved:true);
        Check("partial reverted",Result.Reverted,t=>t==200 ? "回填" : Original);
        Check("original",Result.TryWhole,t=>Original,earliest:5000);
        Check("recheck original",Result.Original,t=>Original,false);
        Check("recheck late",Result.Confirmed,t=>t<3000 ? null : Edited,false,earliest:4000);
        Check("missing",Result.Original,t=>t==200 ? null : Original);
        Check("lost focus",Result.Original,t=>Original,focused:t=>t!=300);
        Check("identity changed",Result.Original,t=>Original,id:t=>t==300 ? "B" : "A");
        Check("refresh",Result.Confirmed,t=>Edited,id:t=>t<800 ? "A" : "B",earliest:1800);
        Check("gap original",Result.Original,t=>Original,skipAfter:500);
        Check("gap edited",Result.Confirmed,t=>Edited,skipAfter:500,earliest:5800);
        Check("missing digit",Result.Different,t=>"回填测试 739");
        Check("repeated text",Result.Different,t=>Edited+Edited);
        Check("wrong digit",Result.Different,t=>"回填测试 7392");
        Check("missing space",Result.Different,t=>"回填测试7391");
        Check("nbsp",Result.Confirmed,t=>"回填测试\u00a07391");
        Check("manual edit",Result.Different,t=>t<600 ? Edited : "手改后");
        Check("no result",Result.Unknown,t=>null);
        Check("unstable",Result.Unknown,t=>t%200==0 ? Edited : Original);
        Console.WriteLine("PASS "+count+" replacement checks");
    }
}
