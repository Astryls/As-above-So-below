using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Semantic audit of every Harmony patch in the mod against the real target signatures.
// args: <sourceDir> <refsFile> <outFile>

if (args[0] == "sig")
{
    // sig <refsFile> <queriesFile>: print every declared overload of Type::Member with parameter names, from metadata alone.
    var sigRefs = File.ReadAllLines(args[1]).Where(l => l.Trim().Length > 0).Select(l => l.Trim()).Where(File.Exists).Select(r => (MetadataReference)MetadataReference.CreateFromFile(r)).ToList();
    var sigComp = CSharpCompilation.Create("sigprobe", Array.Empty<SyntaxTree>(), sigRefs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All));
    foreach (var q in File.ReadAllLines(args[2]).Where(l => l.Trim().Length > 0 && !l.StartsWith("#")))
    {
        var parts = q.Trim().Split("::");
        var t = sigComp.GetTypeByMetadataName(parts[0]);
        if (t == null) { Console.WriteLine($"{q}: TYPE NOT FOUND"); continue; }
        var found = false;
        for (var cur = t; cur != null; cur = cur.BaseType)
        {
            foreach (var mem in cur.GetMembers(parts[1]))
            {
                found = true;
                var declared = SymbolEqualityComparer.Default.Equals(cur, t) ? "declared" : $"inherited from {cur.Name}";
                if (mem is IMethodSymbol ms) Console.WriteLine($"{q}: [{declared}] {(ms.IsStatic ? "static " : "")}{ms.ReturnType.ToDisplayString()} {ms.Name}({ParamList(ms)})");
                else if (mem is IPropertySymbol ps) Console.WriteLine($"{q}: [{declared}] property {ps.Type.ToDisplayString()} {ps.Name} get={(ps.GetMethod != null)} set={(ps.SetMethod != null)}");
                else if (mem is IFieldSymbol fs) Console.WriteLine($"{q}: [{declared}] field {fs.Type.ToDisplayString()} {fs.Name}");
                else Console.WriteLine($"{q}: [{declared}] {mem.Kind} {mem.Name}");
            }
            if (found) break;
        }
        if (!found) Console.WriteLine($"{q}: MEMBER NOT FOUND on {t.ToDisplayString()} or bases");
    }
    return;
}

var sourceDir = args[0];
var refs = File.ReadAllLines(args[1]).Where(l => l.Trim().Length > 0).Select(l => l.Trim()).ToList();
var outFile = args[2];

var parseOptions = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: new[] { "TRACE", "RELEASE", "NETFRAMEWORK", "NET472", "NET472_OR_GREATER", "NET471_OR_GREATER", "NET47_OR_GREATER", "NET462_OR_GREATER", "NET461_OR_GREATER", "NET46_OR_GREATER", "NET452_OR_GREATER", "NET451_OR_GREATER", "NET45_OR_GREATER", "NET40_OR_GREATER", "NET35_OR_GREATER", "NET30_OR_GREATER", "NET20_OR_GREATER" });
var files = Directory.EnumerateFiles(sourceDir, "*.cs", SearchOption.AllDirectories)
    .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
    .OrderBy(f => f).ToList();
var trees = files.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), parseOptions, path: f)).ToList();
var metadata = refs.Select(r => (MetadataReference)MetadataReference.CreateFromFile(r)).ToList();
var compilation = CSharpCompilation.Create("AsAboveSoBelow", trees, metadata,
    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable, metadataImportOptions: MetadataImportOptions.All));

var report = new StringBuilder();
var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
report.AppendLine($"# Harmony semantic audit");
report.AppendLine($"files={files.Count} compileErrors={errors.Count}");
foreach (var e in errors.Take(20)) report.AppendLine("  COMPILE " + e);
report.AppendLine();

var findings = new List<Finding>();
var summary = new Counts();

var harmonyPatchAttr = compilation.GetTypeByMetadataName("HarmonyLib.HarmonyPatch");
var codeInstruction = compilation.GetTypeByMetadataName("HarmonyLib.CodeInstruction");
var ienumerableT = compilation.GetTypeByMetadataName("System.Collections.Generic.IEnumerable`1");
var exceptionT = compilation.GetTypeByMetadataName("System.Exception");
var objectT = compilation.GetSpecialType(SpecialType.System_Object);
var methodBaseT = compilation.GetTypeByMetadataName("System.Reflection.MethodBase");

foreach (var type in AllTypes(compilation.Assembly.GlobalNamespace))
{
    var classAttrs = type.GetAttributes().Where(a => IsHarmonyPatch(a.AttributeClass)).ToList();
    var patchMethods = type.GetMembers().OfType<IMethodSymbol>()
        .Where(m => m.MethodKind == MethodKind.Ordinary && (KindOf(m) != null))
        .ToList();
    var hasTargetMethod = type.GetMembers("TargetMethod").Any() || type.GetMembers("TargetMethods").Any();
    if (classAttrs.Count == 0 && patchMethods.Count == 0) continue;
    if (classAttrs.Count == 0 && !patchMethods.Any(m => m.GetAttributes().Any(a => IsHarmonyPatch(a.AttributeClass) || IsHarmonyKindAttr(a.AttributeClass))))
        continue; // helper class that merely has a method named Prefix etc. but is not a patch class
    summary.classes++;
    if (classAttrs.Count == 0)
    {
        var l0 = type.Locations.FirstOrDefault(l => l.IsInSource);
        findings.Add(new(l0 == null ? type.Name : $"{Path.GetRelativePath(sourceDir, l0.SourceTree.FilePath)}({l0.GetLineSpan().StartLinePosition.Line + 1})", type.Name, "ERROR", "patch methods carry Harmony attributes but the CLASS has no [HarmonyPatch]; HarmonyBoot only processes types with the class-level attribute, so this class is never patched"));
    }

    var spec = new TargetSpec();
    foreach (var a in classAttrs) spec.Merge(a);
    var prefixWritesState = patchMethods.Any(pm => KindOf(pm) == "Prefix" && pm.Parameters.Any(p => p.Name == "__state" && p.RefKind != RefKind.None));
    foreach (var pm in patchMethods)
    {
        var k = KindOf(pm);
        var l1 = pm.Locations.FirstOrDefault(l => l.IsInSource);
        var w1 = l1 == null ? type.Name : $"{Path.GetRelativePath(sourceDir, l1.SourceTree.FilePath)}({l1.GetLineSpan().StartLinePosition.Line + 1})";
        if ((k == "Postfix" || k == "Finalizer") && pm.Parameters.Any(p => p.Name == "__state") && !prefixWritesState)
            findings.Add(new(w1, $"{type.Name}.{pm.Name}", "WARN", $"{k} reads __state but no prefix in this class writes it (ref/out __state); it will always be default"));
        if (k == "Prefix" && pm.ReturnsVoid && pm.Parameters.Any(p => p.Name == "__result" && p.RefKind != RefKind.None))
        {
            // does the body assign __result? if so, the original overwrites it (prefix-returns-void rule)
            var body = pm.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() as MethodDeclarationSyntax;
            var assigns = body?.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(ae => ae.Left.ToString() == "__result") ?? false;
            if (assigns) findings.Add(new(w1, $"{type.Name}.{pm.Name}", "ERROR", "void prefix assigns __result; the original still runs and overwrites it (prefix-returns-void)"));
        }
        if (k == "Prefix" && !pm.ReturnsVoid)
        {
            var body = pm.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() as MethodDeclarationSyntax;
            if (body != null)
            {
                var returnsFalse = body.DescendantNodes().OfType<ReturnStatementSyntax>().Any(r => r.Expression != null && r.Expression.ToString() != "true")
                    || (body.ExpressionBody != null && body.ExpressionBody.Expression.ToString() != "true");
                if (!returnsFalse) findings.Add(new(w1, $"{type.Name}.{pm.Name}", "INFO", "bool prefix that only ever returns true (could be void)"));
            }
        }
    }

    foreach (var m in patchMethods)
    {
        var mspec = spec.Clone();
        foreach (var a in m.GetAttributes().Where(a => IsHarmonyPatch(a.AttributeClass))) mspec.Merge(a);
        var kind = KindOf(m);
        summary.methods++;
        var loc = m.Locations.FirstOrDefault(l => l.IsInSource);
        var where = loc == null ? type.Name : $"{Path.GetRelativePath(sourceDir, loc.SourceTree.FilePath)}({loc.GetLineSpan().StartLinePosition.Line + 1})";
        var id = $"{type.Name}.{m.Name}";

        if (!m.IsStatic) findings.Add(new(where, id, "ERROR", "patch method is not static; Harmony requires static patch methods"));

        // Target resolution
        IMethodSymbol target = null;
        string targetDesc;
        string unresolvedReason = null;
        if (hasTargetMethod)
        {
            target = TryResolveFromTargetMethod(type, compilation, out targetDesc);
            if (target == null) { unresolvedReason = "TargetMethod(s) resolved at runtime: " + targetDesc; }
        }
        else
        {
            target = mspec.Resolve(compilation, out targetDesc, out unresolvedReason, findings, where, id);
        }

        if (target == null)
        {
            summary.unresolved++;
            findings.Add(new(where, id, "UNVERIFIED", $"{kind} params=({ParamList(m)}) ret={m.ReturnType.ToDisplayString()} :: {unresolvedReason}"));
            CheckShapeOnly(m, kind, findings, where, id);
            continue;
        }
        summary.resolved++;
        CheckAgainstTarget(m, kind, target, findings, where, id, targetDesc);
    }
}

// Manual harmony.Patch(...) calls: list them with their HarmonyMethod arguments for the manual pass.
foreach (var tree in trees)
{
    var model = compilation.GetSemanticModel(tree);
    foreach (var inv in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
    {
        if (inv.Expression is not MemberAccessExpressionSyntax mae || mae.Name.Identifier.Text != "Patch") continue;
        var sym = model.GetSymbolInfo(inv).Symbol as IMethodSymbol;
        if (sym == null || sym.ContainingType?.Name != "Harmony" || sym.ContainingNamespace?.Name != "HarmonyLib") continue;
        summary.manualPatches++;
        var line = inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var where = $"{Path.GetRelativePath(sourceDir, tree.FilePath)}({line})";
        var callArgs = inv.ArgumentList.Arguments.Select(a => (a.NameColon?.Name.Identifier.Text ?? "original") + "=" + Compact(a.Expression.ToString())).ToList();
        // Try to resolve patch methods named by new HarmonyMethod(typeof(T), "Name") or AccessTools.Method(typeof(T), nameof(...)).
        var notes = new List<string>();
        foreach (var a in inv.ArgumentList.Arguments)
        {
            var pm = ResolvePatchMethodFromExpr(a.Expression, model);
            if (pm != null)
            {
                var role = a.NameColon?.Name.Identifier.Text ?? "?";
                var kind = role switch { "prefix" => "Prefix", "postfix" => "Postfix", "transpiler" => "Transpiler", "finalizer" => "Finalizer", _ => KindOf(pm) ?? "Postfix" };
                var target = ResolveAccessToolsTarget(inv.ArgumentList.Arguments.FirstOrDefault(x => x.NameColon == null || x.NameColon.Name.Identifier.Text == "original")?.Expression, model, compilation, out var tdesc);
                var pid = $"{pm.ContainingType.Name}.{pm.Name}";
                var ploc = pm.Locations.FirstOrDefault(l => l.IsInSource);
                var pwhere = ploc == null ? where : $"{Path.GetRelativePath(sourceDir, ploc.SourceTree.FilePath)}({ploc.GetLineSpan().StartLinePosition.Line + 1})";
                if (target != null) { summary.resolved++; CheckAgainstTarget(pm, kind, target, findings, pwhere, pid, tdesc); notes.Add($"{role}:{pid} vs {tdesc}"); }
                else { summary.unresolved++; findings.Add(new(pwhere, pid, "UNVERIFIED", $"{kind} params=({ParamList(pm)}) ret={pm.ReturnType.ToDisplayString()} :: manual Patch at {where}, target {tdesc ?? "runtime"}")); CheckShapeOnly(pm, kind, findings, pwhere, pid); }
            }
        }
        findings.Add(new(where, "harmony.Patch", "MANUAL", string.Join(", ", callArgs) + (notes.Count > 0 ? " :: " + string.Join("; ", notes) : "")));
    }
}

// ---------------------------------------------------------------------------------------------
// Reflection-by-string audit: AccessTools.* / Type.Get* with a compile-time type and a constant name.
int reflChecked = 0, reflUnresolvable = 0;
var typeByNameCache = new Dictionary<string, INamedTypeSymbol>();
INamedTypeSymbol TypeByName(string n)
{
    if (n == null) return null;
    if (typeByNameCache.TryGetValue(n, out var c)) return c;
    var t = compilation.GetTypeByMetadataName(n);
    if (t == null && n.Contains('+') == false && n.Contains('.'))
    {
        // nested types written with '.' instead of '+'
        var idx = n.LastIndexOf('.');
        var outer = compilation.GetTypeByMetadataName(n.Substring(0, idx));
        t = outer?.GetTypeMembers(n.Substring(idx + 1)).FirstOrDefault();
    }
    typeByNameCache[n] = t;
    return t;
}
string RootNs(string n) => n.Split('.')[0];
var knownRoots = new HashSet<string>(compilation.References.SelectMany(r => { var a = compilation.GetAssemblyOrModuleSymbol(r) as IAssemblySymbol; return a == null ? Array.Empty<string>() : a.GlobalNamespace.GetNamespaceMembers().Select(ns => ns.Name).ToArray(); }));

foreach (var tree in trees)
{
    var model = compilation.GetSemanticModel(tree);
    var rel = Path.GetRelativePath(sourceDir, tree.FilePath);
    // map of symbol -> the single TypeByName literal assigned to it (field or local), within this tree
    var typeVars = new Dictionary<ISymbol, string>(SymbolEqualityComparer.Default);
    var typeVarMulti = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
    void Record(ISymbol sym, string lit)
    {
        if (sym == null) return;
        if (typeVars.TryGetValue(sym, out var prev)) { if (prev != lit) typeVarMulti.Add(sym); }
        else typeVars[sym] = lit;
    }
    string TypeByNameLiteral(ExpressionSyntax e)
    {
        if (e is InvocationExpressionSyntax i && i.Expression is MemberAccessExpressionSyntax m && m.Name.Identifier.Text == "TypeByName" && i.ArgumentList.Arguments.Count == 1)
            return ConstString(i.ArgumentList.Arguments[0].Expression, model);
        return null;
    }
    foreach (var asg in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>())
    {
        var lit = TypeByNameLiteral(asg.Right); if (lit == null) continue;
        Record(model.GetSymbolInfo(asg.Left).Symbol, lit);
    }
    foreach (var vd in tree.GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>())
    {
        if (vd.Initializer == null) continue;
        var lit = TypeByNameLiteral(vd.Initializer.Value);
        if (lit == null && vd.Initializer.Value is ConditionalExpressionSyntax) continue;
        if (lit == null) continue;
        Record(model.GetDeclaredSymbol(vd), lit);
    }
    INamedTypeSymbol TypeFromExpr(ExpressionSyntax e, out string how)
    {
        how = null;
        if (e is TypeOfExpressionSyntax tof) { how = "typeof"; return model.GetTypeInfo(tof.Type).Type as INamedTypeSymbol; }
        var lit = TypeByNameLiteral(e);
        if (lit != null) { how = $"TypeByName(\"{lit}\")"; return TypeByName(lit); }
        var sym = model.GetSymbolInfo(e).Symbol;
        if (sym != null && typeVars.TryGetValue(sym, out var l2) && !typeVarMulti.Contains(sym)) { how = $"{sym.Name}=TypeByName(\"{l2}\")"; return TypeByName(l2); }
        // typeof(X).BaseType etc: give up
        return null;
    }
    foreach (var inv in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
    {
        if (inv.Expression is not MemberAccessExpressionSyntax mae) continue;
        var name = mae.Name.Identifier.Text;
        var line = inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var where = $"{rel}({line})";
        var owner = mae.Expression.ToString();
        var rargs = inv.ArgumentList.Arguments;
        if (owner == "AccessTools")
        {
            if (name == "TypeByName" && rargs.Count == 1)
            {
                var lit = ConstString(rargs[0].Expression, model);
                if (lit == null) continue;
                reflChecked++;
                if (TypeByName(lit) == null)
                {
                    if (knownRoots.Contains(RootNs(lit))) findings.Add(new(where, "TypeByName", "ERROR", $"TypeByName(\"{lit}\"): no such type in the referenced build of that assembly"));
                    else { reflUnresolvable++; findings.Add(new(where, "TypeByName", "UNVERIFIED", $"TypeByName(\"{lit}\"): assembly not among the references given to this audit")); }
                }
                continue;
            }
            var memberOps = new HashSet<string> { "Field", "DeclaredField", "Method", "DeclaredMethod", "Property", "DeclaredProperty", "PropertyGetter", "DeclaredPropertyGetter", "PropertySetter", "DeclaredPropertySetter", "Inner", "Constructor", "DeclaredConstructor", "FieldRefAccess", "StaticFieldRefAccess", "MethodDelegate" };
            if (!memberOps.Contains(name)) continue;
            INamedTypeSymbol t = null; string member = null; string how = null; ITypeSymbol wantFieldType = null;
            var genericArgs = (mae.Name as GenericNameSyntax)?.TypeArgumentList.Arguments;
            if (name is "FieldRefAccess" or "StaticFieldRefAccess")
            {
                if (genericArgs != null && genericArgs.Value.Count == 2 && rargs.Count == 1)
                { t = model.GetTypeInfo(genericArgs.Value[0]).Type as INamedTypeSymbol; wantFieldType = model.GetTypeInfo(genericArgs.Value[1]).Type; member = ConstString(rargs[0].Expression, model); how = "generic"; }
                else if (genericArgs != null && genericArgs.Value.Count == 1 && rargs.Count == 2)
                { t = TypeFromExpr(rargs[0].Expression, out how); wantFieldType = model.GetTypeInfo(genericArgs.Value[0]).Type; member = ConstString(rargs[1].Expression, model); }
                else continue;
            }
            else
            {
                if (rargs.Count == 0) continue;
                t = TypeFromExpr(rargs[0].Expression, out how);
                member = rargs.Count > 1 ? ConstString(rargs[1].Expression, model) : null;
            }
            if (t == null || (member == null && name is not ("Constructor" or "DeclaredConstructor"))) { continue; }
            reflChecked++;
            bool declaredOnly = name.StartsWith("Declared");
            var desc = $"AccessTools.{name}({t.ToDisplayString()}, \"{member}\")";
            if (name is "Constructor" or "DeclaredConstructor")
            {
                var at = rargs.Count > 1 ? TypeArray(rargs[1].Expression, model) : null;
                var ctors = t.InstanceConstructors.Where(c => at == null ? c.Parameters.Length == 0 : TargetSpec.ParamsMatch(c, at.Value)).ToList();
                if (at == null && rargs.Count > 1) continue; // non-literal type array: cannot judge
                if (ctors.Count == 0) findings.Add(new(where, "reflection", "ERROR", $"{desc}: no matching constructor"));
                continue;
            }
            if (name == "Inner")
            {
                if (t.GetTypeMembers(member).Length == 0) findings.Add(new(where, "reflection", "ERROR", $"{desc}: no nested type"));
                continue;
            }
            ISymbol found = null; INamedTypeSymbol foundOn = null;
            for (var cur = t; cur != null; cur = cur.BaseType)
            {
                var ms = cur.GetMembers(member);
                if (name is "Field" or "DeclaredField" or "FieldRefAccess" or "StaticFieldRefAccess") found = ms.OfType<IFieldSymbol>().FirstOrDefault();
                else if (name is "Property" or "DeclaredProperty" or "PropertyGetter" or "DeclaredPropertyGetter" or "PropertySetter" or "DeclaredPropertySetter") found = ms.OfType<IPropertySymbol>().FirstOrDefault();
                else found = (ISymbol)ms.OfType<IMethodSymbol>().FirstOrDefault() ?? (member.StartsWith("get_") || member.StartsWith("set_") ? (ISymbol)cur.GetMembers(member.Substring(4)).OfType<IPropertySymbol>().FirstOrDefault() : null);
                if (found != null) { foundOn = cur; break; }
                if (declaredOnly) break;
            }
            if (found == null) { findings.Add(new(where, "reflection", "ERROR", $"{desc}: no such member on {t.Name}{(declaredOnly ? " (declared only)" : " or its bases")}")); continue; }
            if (name is "Method" or "DeclaredMethod" && rargs.Count > 2)
            {
                var at = TypeArray(rargs[2].Expression, model);
                if (at != null)
                {
                    var cands = foundOn.GetMembers(member).OfType<IMethodSymbol>().Where(c => TargetSpec.ParamsMatch(c, at.Value)).ToList();
                    if (cands.Count == 0) findings.Add(new(where, "reflection", "ERROR", $"{desc}: no overload with the given parameter types ({string.Join(",", at.Value.Select(x => x.type.Name))}); declared: {string.Join(" | ", foundOn.GetMembers(member).OfType<IMethodSymbol>().Select(ParamList))}"));
                }
            }
            else if (name is "Method" or "DeclaredMethod")
            {
                var overloads = foundOn.GetMembers(member).OfType<IMethodSymbol>().Count();
                if (overloads > 1) findings.Add(new(where, "reflection", "WARN", $"{desc}: {overloads} overloads and no parameter types given (AccessTools picks the first; AmbiguousMatch is possible)"));
            }
            if (name is "PropertyGetter" or "DeclaredPropertyGetter" && ((IPropertySymbol)found).GetMethod == null) findings.Add(new(where, "reflection", "ERROR", $"{desc}: property has no getter"));
            if (name is "PropertySetter" or "DeclaredPropertySetter" && ((IPropertySymbol)found).SetMethod == null) findings.Add(new(where, "reflection", "ERROR", $"{desc}: property has no setter"));
            if (wantFieldType != null && found is IFieldSymbol fs)
            {
                var exact = SymbolEqualityComparer.Default.Equals(fs.Type, wantFieldType);
                var ok = exact || (!fs.Type.IsValueType && Assignable(compilation, fs.Type, wantFieldType));
                if (!ok) findings.Add(new(where, "reflection", "ERROR", $"{desc}: FieldRefAccess type {wantFieldType.ToDisplayString()} vs field type {fs.Type.ToDisplayString()} (Harmony throws at first use)"));
                if (name == "StaticFieldRefAccess" && !fs.IsStatic) findings.Add(new(where, "reflection", "ERROR", $"{desc}: StaticFieldRefAccess on an instance field"));
                if (name == "FieldRefAccess" && fs.IsStatic && genericArgs?.Count == 2) findings.Add(new(where, "reflection", "WARN", $"{desc}: FieldRefAccess<T,F> on a STATIC field (use StaticFieldRefAccess)"));
            }
        }
        else if ((name is "GetField" or "GetMethod" or "GetProperty") && mae.Expression is TypeOfExpressionSyntax tof2 && rargs.Count >= 1)
        {
            var t = model.GetTypeInfo(tof2.Type).Type as INamedTypeSymbol; var member = ConstString(rargs[0].Expression, model);
            if (t == null || member == null) continue;
            reflChecked++;
            bool any = false;
            for (var cur = t; cur != null && !any; cur = cur.BaseType) any = cur.GetMembers(member).Length > 0;
            if (!any) findings.Add(new(where, "reflection", "ERROR", $"typeof({t.Name}).{name}(\"{member}\"): no such member"));
        }
    }
}

report.AppendLine($"patchClasses={summary.classes} patchMethods={summary.methods} resolvedTargets={summary.resolved} unresolvedTargets={summary.unresolved} manualPatchCalls={summary.manualPatches} reflectionLookupsChecked={reflChecked} reflectionUnverifiable={reflUnresolvable}");
report.AppendLine();
foreach (var sev in new[] { "ERROR", "WARN", "INFO", "UNVERIFIED", "MANUAL" })
{
    var rows = findings.Where(f => f.Severity == sev).OrderBy(f => f.Where).ToList();
    report.AppendLine($"## {sev} ({rows.Count})");
    foreach (var f in rows) report.AppendLine($"{f.Where} {f.Id}: {f.Message}");
    report.AppendLine();
}
File.WriteAllText(outFile, report.ToString());
Console.WriteLine(report.ToString().Split('\n').Take(12).Aggregate((a, b) => a + "\n" + b));

// ---------------------------------------------------------------------------------------------

static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceSymbol ns)
{
    foreach (var t in ns.GetTypeMembers()) foreach (var x in WithNested(t)) yield return x;
    foreach (var n in ns.GetNamespaceMembers()) foreach (var x in AllTypes(n)) yield return x;
}
static IEnumerable<INamedTypeSymbol> WithNested(INamedTypeSymbol t)
{
    yield return t;
    foreach (var n in t.GetTypeMembers()) foreach (var x in WithNested(n)) yield return x;
}
static bool IsHarmonyPatch(INamedTypeSymbol a) => a != null && a.Name == "HarmonyPatch" && a.ContainingNamespace?.Name == "HarmonyLib";
static bool IsHarmonyKindAttr(INamedTypeSymbol a) => a != null && a.ContainingNamespace?.Name == "HarmonyLib" && (a.Name is "HarmonyPrefix" or "HarmonyPostfix" or "HarmonyTranspiler" or "HarmonyFinalizer" or "HarmonyReversePatch");
static string KindOf(IMethodSymbol m)
{
    foreach (var a in m.GetAttributes())
    {
        if (a.AttributeClass?.ContainingNamespace?.Name != "HarmonyLib") continue;
        switch (a.AttributeClass.Name)
        {
            case "HarmonyPrefix": return "Prefix";
            case "HarmonyPostfix": return "Postfix";
            case "HarmonyTranspiler": return "Transpiler";
            case "HarmonyFinalizer": return "Finalizer";
            case "HarmonyReversePatch": return "ReversePatch";
        }
    }
    return m.Name switch { "Prefix" => "Prefix", "Postfix" => "Postfix", "Transpiler" => "Transpiler", "Finalizer" => "Finalizer", _ => null };
}
static string ParamList(IMethodSymbol m) => string.Join(", ", m.Parameters.Select(p => (p.RefKind != RefKind.None ? p.RefKind.ToString().ToLower() + " " : "") + p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) + " " + p.Name));
static string Compact(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ");

static void CheckShapeOnly(IMethodSymbol m, string kind, List<Finding> findings, string where, string id)
{
    if (kind == "Prefix" && m.ReturnType.SpecialType != SpecialType.System_Void && m.ReturnType.SpecialType != SpecialType.System_Boolean)
        findings.Add(new(where, id, "ERROR", $"prefix returns {m.ReturnType.ToDisplayString()}; Harmony accepts only void or bool"));
    if (kind == "Transpiler" && !(m.ReturnType is INamedTypeSymbol nt && nt.Name == "IEnumerable" && nt.TypeArguments.Length == 1 && nt.TypeArguments[0].Name == "CodeInstruction"))
        findings.Add(new(where, id, "ERROR", $"transpiler returns {m.ReturnType.ToDisplayString()}; must be IEnumerable<CodeInstruction>"));
    if (kind == "Finalizer" && m.ReturnType.SpecialType != SpecialType.System_Void && m.ReturnType.Name != "Exception")
        findings.Add(new(where, id, "ERROR", $"finalizer returns {m.ReturnType.ToDisplayString()}; must be void or Exception"));
    foreach (var p in m.Parameters)
    {
        if (p.Name == "__exception" && kind != "Finalizer") findings.Add(new(where, id, "ERROR", "__exception is only injected into finalizers"));
        if (p.Name == "__runOriginal" && p.RefKind != RefKind.None) findings.Add(new(where, id, "ERROR", "__runOriginal must be by value"));
    }
}

static void CheckAgainstTarget(IMethodSymbol m, string kind, IMethodSymbol target, List<Finding> findings, string where, string id, string targetDesc)
{
    CheckShapeOnly(m, kind, findings, where, id);
    var comp = ((ISourceAssemblySymbol)m.ContainingAssembly).Compilation;
    if (kind == "Transpiler")
    {
        foreach (var p in m.Parameters)
        {
            var ok = p.Type.Name == "IEnumerable" || p.Type.Name == "ILGenerator" || p.Type.Name == "MethodBase";
            if (!ok) findings.Add(new(where, id, "ERROR", $"transpiler parameter '{p.Name}' of type {p.Type.ToDisplayString()} is not an injectable transpiler argument"));
        }
        return;
    }
    if (kind == "ReversePatch") return;
    if (kind == "Postfix" && m.ReturnType.SpecialType != SpecialType.System_Void)
    {
        // pass-through postfix: first parameter type == return type == original return type
        if (m.Parameters.Length == 0 || !SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, m.ReturnType) || !Assignable(comp, target.ReturnType, m.ReturnType))
            findings.Add(new(where, id, "ERROR", $"postfix returns {m.ReturnType.ToDisplayString()} but is not a valid pass-through of the original return type {target.ReturnType.ToDisplayString()}"));
    }
    foreach (var p in m.Parameters)
    {
        var n = p.Name;
        if (n == "__instance")
        {
            if (target.IsStatic) findings.Add(new(where, id, "ERROR", "__instance requested on a static target"));
            else if (!Assignable(comp, target.ContainingType, p.Type)) findings.Add(new(where, id, "ERROR", $"__instance type {p.Type.ToDisplayString()} is not assignable from target type {target.ContainingType.ToDisplayString()}"));
            continue;
        }
        if (n == "__result")
        {
            if (target.ReturnsVoid) { findings.Add(new(where, id, "ERROR", "__result requested on a void target")); continue; }
            if (p.RefKind != RefKind.None)
            {
                if (!SymbolEqualityComparer.Default.Equals(p.Type, target.ReturnType))
                    findings.Add(new(where, id, SameShape(p.Type, target.ReturnType) ? "WARN" : "ERROR", $"ref/out __result type {p.Type.ToDisplayString()} != original return type {target.ReturnType.ToDisplayString()} (Harmony passes the address of the result local; the types must match exactly)"));
            }
            else if (!Assignable(comp, target.ReturnType, p.Type))
                findings.Add(new(where, id, "ERROR", $"__result type {p.Type.ToDisplayString()} is not assignable from original return type {target.ReturnType.ToDisplayString()}"));
            continue;
        }
        if (n == "__state" || n == "__originalMethod" || n == "__args" || n == "__runOriginal" || n == "__exception") continue;
        if (n.StartsWith("___"))
        {
            var fname = n.Substring(3);
            var f = FindField(target.ContainingType, fname);
            if (f == null) findings.Add(new(where, id, "ERROR", $"field injection '{n}': no field '{fname}' on {target.ContainingType.ToDisplayString()} or its bases"));
            else if (p.RefKind != RefKind.None ? !SymbolEqualityComparer.Default.Equals(p.Type, f.Type) : !Assignable(comp, f.Type, p.Type))
                findings.Add(new(where, id, "ERROR", $"field injection '{n}': patch type {p.Type.ToDisplayString()} vs field type {f.Type.ToDisplayString()}"));
            else if (f.IsStatic == false && target.IsStatic) findings.Add(new(where, id, "ERROR", $"field injection '{n}' is an instance field but the target is static"));
            continue;
        }
        if (n.StartsWith("__") && int.TryParse(n.Substring(2), out var idx))
        {
            if (idx >= target.Parameters.Length) { findings.Add(new(where, id, "ERROR", $"positional injection {n}: target has only {target.Parameters.Length} parameters")); continue; }
            CheckParamTypes(comp, p, target.Parameters[idx], findings, where, id, n);
            continue;
        }
        var tp = target.Parameters.FirstOrDefault(x => x.Name == n);
        if (tp == null)
        {
            findings.Add(new(where, id, "ERROR", $"parameter '{n}' matches no parameter of {targetDesc} (original parameters: {string.Join(", ", target.Parameters.Select(x => x.Name))}); Harmony throws at patch time"));
            continue;
        }
        CheckParamTypes(comp, p, tp, findings, where, id, n);
    }
}

static void CheckParamTypes(Compilation comp, IParameterSymbol p, IParameterSymbol tp, List<Finding> findings, string where, string id, string n)
{
    bool exact = SymbolEqualityComparer.Default.Equals(p.Type, tp.Type);
    if (p.RefKind != RefKind.None)
    {
        if (!exact) findings.Add(new(where, id, SameShape(p.Type, tp.Type) ? "WARN" : "ERROR", $"ref parameter '{n}': patch type {p.Type.ToDisplayString()} != original {tp.Type.ToDisplayString()} (by-ref injection needs the exact type)"));
    }
    else
    {
        if (!exact && !Assignable(comp, tp.Type, p.Type))
            findings.Add(new(where, id, "ERROR", $"parameter '{n}': patch type {p.Type.ToDisplayString()} is not assignable from original {tp.Type.ToDisplayString()}"));
        else if (!exact && p.Type.SpecialType != SpecialType.System_Object)
            findings.Add(new(where, id, "INFO", $"parameter '{n}': patch type {p.Type.ToDisplayString()} is a base of original {tp.Type.ToDisplayString()} (fine)"));
    }
}

static bool SameShape(ITypeSymbol a, ITypeSymbol b) => a.ToDisplayString() == b.ToDisplayString();

static bool Assignable(Compilation comp, ITypeSymbol from, ITypeSymbol to)
{
    if (SymbolEqualityComparer.Default.Equals(from, to)) return true;
    if (to.SpecialType == SpecialType.System_Object) return true;
    var conv = comp.ClassifyCommonConversion(from, to);
    return conv.IsImplicit && !conv.IsUserDefined;
}

static IFieldSymbol FindField(INamedTypeSymbol t, string name)
{
    for (var cur = t; cur != null; cur = cur.BaseType)
    {
        var f = cur.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault();
        if (f != null) return f;
    }
    return null;
}

static IMethodSymbol TryResolveFromTargetMethod(INamedTypeSymbol type, Compilation comp, out string desc)
{
    desc = "TargetMethod";
    var tm = type.GetMembers("TargetMethod").OfType<IMethodSymbol>().FirstOrDefault();
    if (tm == null) { desc = "TargetMethods (enumerable)"; return null; }
    var syntaxRef = tm.DeclaringSyntaxReferences.FirstOrDefault();
    if (syntaxRef == null) return null;
    var node = syntaxRef.GetSyntax();
    var model = comp.GetSemanticModel(node.SyntaxTree);
    var invs = node.DescendantNodes().OfType<InvocationExpressionSyntax>().ToList();
    IMethodSymbol found = null; int count = 0;
    foreach (var inv in invs)
    {
        var t = ResolveAccessToolsTarget(inv, model, comp, out var d);
        if (t != null) { found = t; desc = d; count++; }
    }
    if (count == 1) return found;
    if (count > 1) { desc = $"{count} candidate AccessTools calls in TargetMethod body"; return null; }
    desc = "TargetMethod body: " + Compact(string.Join(" | ", invs.Take(3).Select(i => i.ToString())));
    return null;
}

static IMethodSymbol ResolveAccessToolsTarget(ExpressionSyntax expr, SemanticModel model, Compilation comp, out string desc)
{
    desc = expr == null ? "none" : Compact(expr.ToString());
    if (expr is not InvocationExpressionSyntax inv) return null;
    if (inv.Expression is not MemberAccessExpressionSyntax mae) return null;
    var owner = mae.Expression.ToString();
    if (owner != "AccessTools" && owner != "HarmonyLib.AccessTools") return null;
    var name = mae.Name.Identifier.Text;
    var args = inv.ArgumentList.Arguments;
    if (args.Count == 0) return null;
    var typeSym = TypeOfArg(args[0].Expression, model);
    if (typeSym == null) return null;
    string member = args.Count > 1 ? ConstString(args[1].Expression, model) : null;
    ImmutableArray<(ITypeSymbol type, bool byRef)>? argTypes = args.Count > 2 ? TypeArray(args[2].Expression, model) : null;
    if (name == "Method" || name == "DeclaredMethod")
    {
        if (member == null) { desc = $"{typeSym.ToDisplayString()}.<non-constant name>"; return null; }
        var cands = typeSym.GetMembers(member).OfType<IMethodSymbol>().Where(x => x.MethodKind == MethodKind.Ordinary).ToList();
        if (cands.Count == 0 && (member.StartsWith("get_") || member.StartsWith("set_")))
        {
            var prop = typeSym.GetMembers(member.Substring(4)).OfType<IPropertySymbol>().FirstOrDefault();
            var acc = member.StartsWith("get_") ? prop?.GetMethod : prop?.SetMethod;
            if (acc != null) cands.Add(acc);
        }
        desc = $"{typeSym.ToDisplayString()}.{member} [{cands.Count} declared]";
        if (cands.Count == 0 && name == "Method")
            for (var b = typeSym.BaseType; b != null && cands.Count == 0; b = b.BaseType) cands = b.GetMembers(member).OfType<IMethodSymbol>().ToList();
        if (argTypes != null) cands = cands.Where(c => TargetSpec.ParamsMatch(c, argTypes.Value)).ToList();
        desc = $"{typeSym.ToDisplayString()}.{member}" + (argTypes != null ? "(" + string.Join(",", argTypes.Value.Select(t => t.type.Name)) + ")" : "");
        return cands.Count == 1 ? cands[0] : null;
    }
    if (name == "PropertyGetter" || name == "DeclaredPropertyGetter" || name == "PropertySetter" || name == "DeclaredPropertySetter")
    {
        if (member == null) return null;
        IPropertySymbol prop = null;
        for (var cur = typeSym; cur != null && prop == null; cur = cur.BaseType) prop = cur.GetMembers(member).OfType<IPropertySymbol>().FirstOrDefault();
        desc = $"{typeSym.ToDisplayString()}.{member} {(name.Contains("Getter") ? "get" : "set")}";
        return name.Contains("Getter") ? prop?.GetMethod : prop?.SetMethod;
    }
    if (name == "Constructor" || name == "DeclaredConstructor")
    {
        var at = args.Count > 1 ? TypeArray(args[1].Expression, model) : null;
        var cands = typeSym.InstanceConstructors.ToList();
        if (at != null) cands = cands.Where(c => TargetSpec.ParamsMatch(c, at.Value)).ToList();
        else cands = cands.Where(c => c.Parameters.Length == 0).ToList();
        desc = $"{typeSym.ToDisplayString()}..ctor";
        return cands.Count == 1 ? cands[0] : null;
    }
    return null;
}

static INamedTypeSymbol TypeOfArg(ExpressionSyntax e, SemanticModel model)
{
    if (e is TypeOfExpressionSyntax t) return model.GetTypeInfo(t.Type).Type as INamedTypeSymbol;
    // Type.GetType("...") / a variable: unresolvable statically
    return null;
}
static string ConstString(ExpressionSyntax e, SemanticModel model)
{
    var c = model.GetConstantValue(e);
    return c.HasValue ? c.Value as string : null;
}
static ImmutableArray<(ITypeSymbol type, bool byRef)>? TypeArray(ExpressionSyntax e, SemanticModel model)
{
    InitializerExpressionSyntax init = e switch
    {
        ImplicitArrayCreationExpressionSyntax i => i.Initializer,
        ArrayCreationExpressionSyntax a => a.Initializer,
        CollectionExpressionSyntax => null,
        _ => null
    };
    if (init == null) return null;
    var list = new List<(ITypeSymbol type, bool byRef)>();
    foreach (var el in init.Expressions)
    {
        if (el is TypeOfExpressionSyntax t) { var ts = model.GetTypeInfo(t.Type).Type; if (ts == null) return null; list.Add((ts, false)); }
        else if (el is InvocationExpressionSyntax inv && inv.Expression is MemberAccessExpressionSyntax mae && mae.Name.Identifier.Text == "MakeByRefType" && mae.Expression is TypeOfExpressionSyntax t2)
        { var ts = model.GetTypeInfo(t2.Type).Type; if (ts == null) return null; list.Add((ts, true)); }
        else return null;
    }
    return list.ToImmutableArray();
}

static bool ParamsMatchUnused(IMethodSymbol c, ImmutableArray<(ITypeSymbol type, bool byRef)> argTypes)
{
    if (c.Parameters.Length != argTypes.Length) return false;
    for (int i = 0; i < argTypes.Length; i++)
    {
        var want = argTypes[i].type; bool wantRef = argTypes[i].byRef;
        var have = c.Parameters[i];
        if (!SymbolEqualityComparer.Default.Equals(have.Type, want)) return false;
        if ((have.RefKind != RefKind.None) != wantRef) return false;
    }
    return true;
}

static IMethodSymbol ResolvePatchMethodFromExpr(ExpressionSyntax e, SemanticModel model)
{
    // new HarmonyMethod(typeof(T), "Name") | new HarmonyMethod(AccessTools.Method(typeof(T), "Name")) | new HarmonyMethod(SymbolFinder(...)) 
    if (e is not ObjectCreationExpressionSyntax oc) return null;
    if (model.GetTypeInfo(oc).Type?.Name != "HarmonyMethod") return null;
    var args = oc.ArgumentList?.Arguments;
    if (args == null || args.Value.Count == 0) return null;
    var first = args.Value[0].Expression;
    INamedTypeSymbol t = null; string name = null;
    if (first is TypeOfExpressionSyntax tof && args.Value.Count > 1) { t = model.GetTypeInfo(tof.Type).Type as INamedTypeSymbol; name = ConstString(args.Value[1].Expression, model); }
    else if (first is InvocationExpressionSyntax inv && inv.Expression is MemberAccessExpressionSyntax mae && (mae.Name.Identifier.Text is "Method" or "DeclaredMethod") && inv.ArgumentList.Arguments.Count >= 2)
    { t = TypeOfArg(inv.ArgumentList.Arguments[0].Expression, model); name = ConstString(inv.ArgumentList.Arguments[1].Expression, model); }
    if (t == null || name == null) return null;
    var ms = t.GetMembers(name).OfType<IMethodSymbol>().ToList();
    return ms.Count == 1 ? ms[0] : null;
}


record Finding(string Where, string Id, string Severity, string Message);
class Counts { public int classes, methods, resolved, unresolved, manualPatches; }

class TargetSpec
{
    public static bool ParamsMatch(IMethodSymbol c, ImmutableArray<(ITypeSymbol type, bool byRef)> argTypes)
    {
        if (c.Parameters.Length != argTypes.Length) return false;
        for (int i = 0; i < argTypes.Length; i++)
        {
            var have = c.Parameters[i];
            if (!SymbolEqualityComparer.Default.Equals(have.Type, argTypes[i].type)) return false;
            if ((have.RefKind != RefKind.None) != argTypes[i].byRef) return false;
        }
        return true;
    }
    public INamedTypeSymbol DeclaringType; public string TypeName; public string MethodName; public int MethodType; public ImmutableArray<ITypeSymbol>? ArgTypes; public ImmutableArray<int>? Variations;
    public TargetSpec Clone() => (TargetSpec)MemberwiseClone();
    public void Merge(AttributeData a)
    {
        var ctor = a.AttributeConstructor; if (ctor == null) return;
        for (int i = 0; i < ctor.Parameters.Length && i < a.ConstructorArguments.Length; i++)
        {
            var pn = ctor.Parameters[i].Name; var v = a.ConstructorArguments[i];
            switch (pn)
            {
                case "declaringType": if (v.Value is INamedTypeSymbol dt) DeclaringType = dt; break;
                case "typeName": TypeName = v.Value as string; break;
                case "methodName": case "propertyName": MethodName = v.Value as string; break;
                case "methodType": MethodType = Convert.ToInt32(v.Value); break;
                case "argumentTypes": if (v.Kind == TypedConstantKind.Array && !v.Values.IsDefault) { if (v.Values.Any(x => x.Value is not ITypeSymbol)) ArgTypes = null; else ArgTypes = v.Values.Select(x => (ITypeSymbol)x.Value).ToImmutableArray(); } break;
                case "argumentVariations": if (v.Kind == TypedConstantKind.Array && !v.Values.IsDefault) Variations = v.Values.Select(x => Convert.ToInt32(x.Value)).ToImmutableArray(); break;
            }
        }
    }
    public IMethodSymbol Resolve(Compilation comp, out string desc, out string reason, List<Finding> findings, string where, string id)
    {
        reason = null; desc = "";
        var t = DeclaringType;
        if (t == null && TypeName != null) t = comp.GetTypeByMetadataName(TypeName);
        if (t == null) { reason = TypeName != null ? $"type '{TypeName}' is not in any referenced assembly (foreign mod, runtime-only)" : "no declaring type in attributes"; desc = TypeName ?? "?"; return null; }
        desc = t.ToDisplayString() + "." + (MethodName ?? MethodType switch { 3 => ".ctor", 4 => ".cctor", _ => "?" });
        List<IMethodSymbol> cands;
        switch (MethodType)
        {
            case 0:
                if (MethodName == null) { reason = "no method name"; return null; }
                cands = t.GetMembers(MethodName).OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary).ToList();
                if (cands.Count == 0 && (MethodName.StartsWith("get_") || MethodName.StartsWith("set_")))
                {
                    var prop = t.GetMembers(MethodName.Substring(4)).OfType<IPropertySymbol>().FirstOrDefault();
                    var acc = MethodName.StartsWith("get_") ? prop?.GetMethod : prop?.SetMethod;
                    if (acc != null) { findings.Add(new(where, id, "WARN", $"{desc}: accessor named as a string; reflection finds it, but MethodType.Getter/Setter with nameof() is what the app's verify_patches understands")); cands.Add(acc); }
                }
                if (cands.Count == 0)
                {
                    IMethodSymbol inherited = null;
                    for (var b = t.BaseType; b != null && inherited == null; b = b.BaseType) inherited = b.GetMembers(MethodName).OfType<IMethodSymbol>().FirstOrDefault();
                    findings.Add(new(where, id, "ERROR", inherited != null ? $"{desc}: method is not DECLARED on {t.Name} (only inherited from {inherited.ContainingType.Name}); Harmony binds declared members only" : $"{desc}: no such method on {t.Name}"));
                    reason = "no such declared method"; return null;
                }
                break;
            case 1: case 2:
                {
                    var prop = t.GetMembers(MethodName ?? "").OfType<IPropertySymbol>().FirstOrDefault();
                    if (prop == null) { findings.Add(new(where, id, "ERROR", $"{desc}: no declared property")); reason = "no such property"; return null; }
                    var acc = MethodType == 1 ? prop.GetMethod : prop.SetMethod;
                    if (acc == null) { findings.Add(new(where, id, "ERROR", $"{desc}: property has no {(MethodType == 1 ? "getter" : "setter")}")); reason = "no accessor"; return null; }
                    desc += MethodType == 1 ? " get" : " set";
                    return acc;
                }
            case 3:
                cands = t.InstanceConstructors.ToList();
                if (ArgTypes == null) cands = cands.Where(c => c.Parameters.Length == 0).ToList();
                break;
            case 4:
                return t.StaticConstructors.FirstOrDefault();
            default:
                reason = $"MethodType {MethodType} (Enumerator/Async) not modelled"; return null;
        }
        if (ArgTypes != null) { var at = ArgTypes.Value.Select((t, i) => (t, Variations != null && Variations.Value.Length > i && Variations.Value[i] != 0)).ToImmutableArray(); cands = cands.Where(c => ParamsMatch(c, at)).ToList(); }
        if (cands.Count == 1) { desc += "(" + string.Join(",", cands[0].Parameters.Select(p => p.Type.Name)) + ")"; return cands[0]; }
        if (cands.Count == 0) { findings.Add(new(where, id, "ERROR", $"{desc}: no overload matches the declared argument types")); reason = "no overload matches"; return null; }
        findings.Add(new(where, id, "ERROR", $"{desc}: {cands.Count} overloads and none chosen by argument types (Harmony: Ambiguous match)"));
        reason = "ambiguous"; return null;
    }
}
