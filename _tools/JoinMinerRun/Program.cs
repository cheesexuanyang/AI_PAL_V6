using System;
using MecWise.Blazor.Api.Services.ChatApp.ViewBuilder;

// Runs the JoinMiner against one database and prints what it found. Names only, no data.
class Program
{
    static int Main(string[] args)
    {
        string cn = args.Length > 0 ? args[0]
            : @"Data Source=DESKTOP-9KCFIUQ\SQL2025;Initial Catalog=MecWiseHRV68_STD;Integrated Security=SSPI";
        DateTime t0 = DateTime.Now;
        JoinMiner.Result r = JoinMiner.Run(cn, delegate (string s) { Console.WriteLine("  " + s); });
        Console.WriteLine("views " + r.Views + ", with pairs " + r.ViewsWithPairs + ", pairs " + r.Pairs +
                          ", unresolved " + r.Unresolved + ", bad column " + r.BadColumn +
                          ", " + (DateTime.Now - t0).TotalSeconds.ToString("0") + " s");
        return 0;
    }
}
