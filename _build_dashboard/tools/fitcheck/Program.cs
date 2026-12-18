using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

// FitCheck (17-Dec-2026): see FitCheck.csproj. Reads only; writes a copy of the site's bin into the temp folder.
class Program
{
    static bool Ours(string name) => name.StartsWith("MecWise", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Mecwise", StringComparison.OrdinalIgnoreCase);

    static int Main(string[] args)
    {
        string site = args[0];
        var swaps = args.Skip(1).ToList();
        string tmp = Path.Combine(Path.GetTempPath(), "fitcheck_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        string before = Path.Combine(tmp, "before"), after = Path.Combine(tmp, "after");
        Directory.CreateDirectory(before); Directory.CreateDirectory(after);
        foreach (var f in Directory.GetFiles(site, "*.dll")) { File.Copy(f, Path.Combine(before, Path.GetFileName(f))); File.Copy(f, Path.Combine(after, Path.GetFileName(f))); }
        foreach (var s in swaps) File.Copy(s, Path.Combine(after, Path.GetFileName(s)), true);

        var b = Unresolved(before); var a = Unresolved(after);
        var lost = a.Except(b).OrderBy(x => x).ToList();
        Console.WriteLine("References that do not resolve: site as it is " + b.Count + ", with the new DLLs " + a.Count + "; NEW ones: " + lost.Count);
        foreach (var l in lost.Take(60)) Console.WriteLine("   LOST  " + l);

        foreach (var s in swaps)
        {
            string name = Path.GetFileName(s), old = Path.Combine(site, name);
            Console.WriteLine();
            if (!File.Exists(old)) { Console.WriteLine(name + ": not on the site (new file)"); continue; }
            Diff(old, s);
        }
        return lost.Count == 0 ? 0 : 1;
    }

    static HashSet<string> Unresolved(string dir)
    {
        var res = new DefaultAssemblyResolver(); res.AddSearchDirectory(dir);
        var p = new ReaderParameters { AssemblyResolver = res };
        var bad = new HashSet<string>();
        foreach (var f in Directory.GetFiles(dir, "*.dll").Where(x => Ours(Path.GetFileName(x))))
        {
            ModuleDefinition m;
            try { m = ModuleDefinition.ReadModule(f, p); } catch { continue; }
            string me = Path.GetFileNameWithoutExtension(f);
            foreach (var t in m.GetTypeReferences())
            {
                if (!(t.Scope is AssemblyNameReference an) || !Ours(an.Name)) continue;
                try { if (t.Resolve() == null) bad.Add(me + " -> type " + t.FullName); } catch (Exception e) { bad.Add(me + " -> type " + t.FullName + " (" + e.GetType().Name + ")"); }
            }
            foreach (var r in m.GetMemberReferences())
            {
                var dt = r.DeclaringType;
                if (dt == null) continue;
                var et = dt.GetElementType();
                if (!(et.Scope is AssemblyNameReference an) || !Ours(an.Name)) continue;
                try { if (r.Resolve() == null) bad.Add(me + " -> " + r.FullName); } catch (Exception e) { bad.Add(me + " -> " + r.FullName + " (" + e.GetType().Name + ")"); }
            }
        }
        return bad;
    }

    static void Diff(string oldPath, string newPath)
    {
        var o = ModuleDefinition.ReadModule(oldPath); var n = ModuleDefinition.ReadModule(newPath);
        Func<ModuleDefinition, Dictionary<string, MethodDefinition>> methods = m => m.GetTypes().SelectMany(t => t.Methods).GroupBy(x => x.FullName).ToDictionary(g => g.Key, g => g.First());
        Func<ModuleDefinition, HashSet<string>> members = m => new HashSet<string>(m.GetTypes().SelectMany(t => new[] { "type " + t.FullName }
            .Concat(t.Fields.Select(f => f.FullName)).Concat(t.Properties.Select(pp => pp.FullName))));
        var om = methods(o); var nm = methods(n); var of = members(o); var nf = members(n);
        Console.WriteLine(Path.GetFileName(newPath) + ": " + o.Assembly.Name.Version + " -> " + n.Assembly.Name.Version);
        foreach (var x in nf.Except(of).OrderBy(x => x)) Console.WriteLine("   +  " + x);
        foreach (var x in of.Except(nf).OrderBy(x => x)) Console.WriteLine("   -  " + x);
        // compiler-made names (lambdas, closures) change with any edit in the same file: counted, not listed
        Func<string, bool> made = s => s.Contains("<") || s.Contains("__");
        var added = nm.Keys.Except(om.Keys).ToList(); var gone = om.Keys.Except(nm.Keys).ToList();
        foreach (var x in added.Where(x => !made(x)).OrderBy(x => x)) Console.WriteLine("   +m " + x);
        foreach (var x in gone.Where(x => !made(x)).OrderBy(x => x)) Console.WriteLine("   -m " + x);
        int changed = 0, madeChanged = 0;
        foreach (var k in om.Keys.Intersect(nm.Keys).OrderBy(x => x))
        {
            if (Il(om[k]) == Il(nm[k])) continue;
            if (made(k)) { madeChanged++; continue; }
            changed++; Console.WriteLine("   ~  " + k);
        }
        Console.WriteLine("   (" + changed + " methods changed; compiler-made: " + added.Count(made) + " added, " + gone.Count(made) + " gone, " + madeChanged + " changed)");
    }

    static string Il(MethodDefinition m)
    {
        if (!m.HasBody) return "";
        var sb = new StringBuilder();
        foreach (var i in m.Body.Instructions)
        {
            sb.Append(i.OpCode.Name).Append(' ');
            var op = i.Operand;
            if (op is Instruction t) sb.Append("@").Append(m.Body.Instructions.IndexOf(t));
            else if (op is Instruction[] ts) sb.Append(string.Join(",", ts.Select(x => m.Body.Instructions.IndexOf(x))));
            else if (op is MemberReference mr) sb.Append(mr.FullName.Contains("<") ? "<made>" : mr.FullName);
            else if (op is VariableDefinition v) sb.Append("v").Append(v.Index);
            else if (op is ParameterDefinition pd) sb.Append("p").Append(pd.Index);
            else sb.Append(op);
            sb.Append(';');
        }
        return sb.ToString();
    }
}
