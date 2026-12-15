using System;
using MecWise.Blazor.Api.Services.ChatApp.ViewBuilder;

// Runs the FactMiner against one database: counts only, no values are read out or kept.
class Program
{
    static int Main(string[] args)
    {
        string cn = @"Data Source=DESKTOP-9KCFIUQ\SQL2025;Initial Catalog=MecWiseHRV68_STD;Integrated Security=SSPI";
        int cap = 180;
        string only = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "-cap" && i + 1 < args.Length) cap = int.Parse(args[++i]);
            else if (args[i] == "-only" && i + 1 < args.Length) only = args[++i];
            else cn = args[i];
        }
        DateTime t0 = DateTime.Now;
        int n = FactMiner.Run(cn, delegate (string s) { Console.WriteLine("  " + s); }, cap, only);
        Console.WriteLine("measured " + n + " sources, " + (DateTime.Now - t0).TotalMinutes.ToString("0.0") + " min");
        return 0;
    }
}
