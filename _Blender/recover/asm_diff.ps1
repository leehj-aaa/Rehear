# Recovery 2026-11-22: compare two builds of an assembly method by method (IL with tokens resolved to names),
# to find exactly which types / methods of the scripts on disk differ from last night's compiled version.
#   pwsh asm_diff.ps1 <reference.dll> <current.dll> [out.json]
param([string]$Ref, [string]$Cur, [string]$Out = '', [switch]$Loose)
$code = @'
using System; using System.IO; using System.Linq; using System.Collections.Generic; using System.Text;
using System.Reflection; using System.Reflection.Emit; using System.Reflection.Metadata; using System.Reflection.Metadata.Ecma335; using System.Reflection.PortableExecutable;
public static class AsmDiff {
  public static bool Loose;
  static string Norm(string s) { return System.Text.RegularExpressions.Regex.Replace(s, @"(<[^>]*>[A-Za-z_]*|__)\d+(_\d+)?", "$1#"); }
  static readonly Dictionary<short, OpCode> Ops = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (OpCode)f.GetValue(null)).GroupBy(o => o.Value).ToDictionary(g => g.Key, g => g.First());
  static string TypeName(MetadataReader md, EntityHandle h) {
    try {
      switch (h.Kind) {
        case HandleKind.TypeDefinition: { var t = md.GetTypeDefinition((TypeDefinitionHandle)h); return md.GetString(t.Name); }
        case HandleKind.TypeReference: { var t = md.GetTypeReference((TypeReferenceHandle)h); return md.GetString(t.Name); }
        case HandleKind.TypeSpecification: return "spec:" + BitConverter.ToString(md.GetBlobBytes(md.GetTypeSpecification((TypeSpecificationHandle)h).Signature)).Length;
      }
    } catch { }
    return h.Kind.ToString();
  }
  static string Tok(MetadataReader md, int token) {
    try {
      var h = MetadataTokens.EntityHandle(token);
      switch (h.Kind) {
        case HandleKind.MethodDefinition: { var m = md.GetMethodDefinition((MethodDefinitionHandle)h); return TypeName(md, m.GetDeclaringType()) + "::" + md.GetString(m.Name); }
        case HandleKind.FieldDefinition: { var f = md.GetFieldDefinition((FieldDefinitionHandle)h); return TypeName(md, f.GetDeclaringType()) + "::" + md.GetString(f.Name); }
        case HandleKind.MemberReference: { var r = md.GetMemberReference((MemberReferenceHandle)h); return TypeName(md, r.Parent) + "::" + md.GetString(r.Name); }
        case HandleKind.MethodSpecification: { var s = md.GetMethodSpecification((MethodSpecificationHandle)h); return Tok(md, MetadataTokens.GetToken(s.Method)) + "<>"; }
        case HandleKind.StandaloneSignature: return "sig";
        default: return TypeName(md, h);
      }
    } catch { return "tok"; }
  }
  static string Body(MetadataReader md, byte[] il) {
    var sb = new StringBuilder(); int i = 0; var bag = new List<string>();
    while (i < il.Length) {
      short v = il[i++]; if (v == 0xFE && i < il.Length) v = (short)(0xFE00 | il[i++]);
      OpCode op; if (!Ops.TryGetValue(v, out op)) { sb.Append("?;"); continue; }
      int mark = sb.Length; sb.Append(op.Name);
      switch (op.OperandType) {
        case OperandType.InlineNone: break;
        case OperandType.ShortInlineBrTarget: i += 1; break;
        case OperandType.ShortInlineI: case OperandType.ShortInlineVar: sb.Append(' ').Append(il[i]); i += 1; break;
        case OperandType.InlineVar: sb.Append(' ').Append(BitConverter.ToUInt16(il, i)); i += 2; break;
        case OperandType.InlineBrTarget: i += 4; break;
        case OperandType.InlineI: sb.Append(' ').Append(BitConverter.ToInt32(il, i)); i += 4; break;
        case OperandType.ShortInlineR: sb.Append(' ').Append(BitConverter.ToSingle(il, i).ToString("R")); i += 4; break;
        case OperandType.InlineI8: sb.Append(' ').Append(BitConverter.ToInt64(il, i)); i += 8; break;
        case OperandType.InlineR: sb.Append(' ').Append(BitConverter.ToDouble(il, i).ToString("R")); i += 8; break;
        case OperandType.InlineString: { int t = BitConverter.ToInt32(il, i); i += 4; string s; try { s = md.GetUserString(MetadataTokens.UserStringHandle(t & 0xFFFFFF)); } catch { s = "?"; } sb.Append(" \"").Append(s).Append('"'); break; }
        case OperandType.InlineSwitch: { int n = BitConverter.ToInt32(il, i); i += 4 + 4 * n; sb.Append(' ').Append(n); break; }
        default: { int t = BitConverter.ToInt32(il, i); i += 4; sb.Append(' ').Append(Tok(md, t)); break; }
      }
      sb.Append(';');
      if (Loose) { var ot = op.OperandType; string piece = sb.ToString(mark, sb.Length - mark); bool keep = ot == OperandType.InlineString || ot == OperandType.InlineMethod || ot == OperandType.InlineField || ot == OperandType.InlineType || ot == OperandType.InlineTok || ot == OperandType.InlineI8 || ot == OperandType.InlineR || ot == OperandType.ShortInlineR || (ot == OperandType.InlineI && op.Name == "ldc.i4") || op.Name == "ldc.i4.s"; if (keep) { int sp = piece.IndexOf(' '); string operand = sp < 0 ? piece : piece.Substring(sp + 1); if (ot == OperandType.InlineMethod || ot == OperandType.InlineField || ot == OperandType.InlineType || ot == OperandType.InlineTok) operand = Norm(operand); bag.Add(operand); } }
    }
    if (Loose) { bag.Sort(StringComparer.Ordinal); return string.Join("|", bag); }
    return sb.ToString();
  }
  public static Dictionary<string, Dictionary<string, string>> Read(string path) {
    var res = new Dictionary<string, Dictionary<string, string>>();
    using (var fs = File.OpenRead(path)) using (var pe = new PEReader(fs)) {
      var md = pe.GetMetadataReader();
      foreach (var th in md.TypeDefinitions) {
        var t = md.GetTypeDefinition(th); string full = Loose ? Norm(md.GetString(t.Name)) : md.GetString(t.Name); var dt = t.GetDeclaringType();
        while (!dt.IsNil) { var d = md.GetTypeDefinition(dt); full = md.GetString(d.Name) + "+" + full; dt = d.GetDeclaringType(); }
        var top = t; var dh = t.GetDeclaringType(); while (!dh.IsNil) { top = md.GetTypeDefinition(dh); dh = top.GetDeclaringType(); }
        string ns = md.GetString(top.Namespace); if (ns.Length > 0) full = ns + "." + full;
        var members = new Dictionary<string, string>();
        foreach (var fh in t.GetFields()) {
          var f = md.GetFieldDefinition(fh); string val = f.Attributes.ToString(); var ch = f.GetDefaultValue();
          if (!ch.IsNil) { var c = md.GetConstant(ch); var b = md.GetBlobBytes(c.Value); val += " = " + (c.TypeCode == ConstantTypeCode.String ? Encoding.Unicode.GetString(b) : BitConverter.ToString(b)); }
          members["field " + md.GetString(f.Name)] = val;
        }
        foreach (var mh in t.GetMethods()) {
          var m = md.GetMethodDefinition(mh); string key = "method " + (Loose ? Norm(md.GetString(m.Name)) : md.GetString(m.Name)) + "(" + m.GetParameters().Count + ")"; string val = "";
          if (m.RelativeVirtualAddress != 0) { try { val = Body(md, pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes()); } catch (Exception e) { val = "ERR " + e.Message; } }
          int n = 0; string k = key; while (members.ContainsKey(k)) k = key + "#" + (++n); members[k] = val;
        }
        res[full] = members;
      }
    }
    return res;
  }
}
'@
Add-Type -TypeDefinition $code -ReferencedAssemblies @('System.Text.RegularExpressions','System.Reflection.Metadata','System.Collections.Immutable','System.Reflection.Primitives','System.Reflection.Emit.ILGeneration','System.Linq','System.Collections','System.Runtime','System.IO.FileSystem','System.Runtime.Extensions','netstandard') -ErrorAction Stop
[AsmDiff]::Loose = [bool]$Loose
$a = [AsmDiff]::Read($Ref); $b = [AsmDiff]::Read($Cur)
if ($Loose) {
  function Bags($asm) { $h = @{}; foreach ($t in $asm.Keys) { $top = ($t -split '\+')[0]; if (-not $h.ContainsKey($top)) { $h[$top] = New-Object System.Collections.Generic.List[string] }; foreach ($k in $asm[$t].Keys) { if ($k -like 'method *') { $h[$top].Add((($k -replace '#\d+$','') + ' => ' + $asm[$t][$k])) } elseif ($t -notmatch '<') { $h[$top].Add($k + ' => ' + $asm[$t][$k]) } } }; $h }
  $ha = Bags $a; $hb = Bags $b; $rep = [ordered]@{}; $total = 0
  foreach ($top in ($ha.Keys | Sort-Object)) {
    if ($top -match 'PrivateImplementationDetails|UnitySourceGenerated|<Module>') { continue }
    if (-not $hb.ContainsKey($top)) { "   MISSING TYPE $top"; continue }
    $ga = $ha[$top] | Group-Object -AsHashTable -AsString; $gb = $hb[$top] | Group-Object -AsHashTable -AsString
    $onlyA = @(); $onlyB = @()
    foreach ($k in $ga.Keys) { $ca = $ga[$k].Count; $cb = if ($gb.ContainsKey($k)) { $gb[$k].Count } else { 0 }; if ($ca -gt $cb) { $onlyA += (($k -split ' => ')[0]) } }
    foreach ($k in $gb.Keys) { $cb = $gb[$k].Count; $ca = if ($ga.ContainsKey($k)) { $ga[$k].Count } else { 0 }; if ($cb -gt $ca) { $onlyB += (($k -split ' => ')[0]) } }
    if ($onlyA.Count -or $onlyB.Count) { $names = @($onlyA + $onlyB | Sort-Object -Unique); $rep[$top] = $names; $total += $names.Count; "   DIFF $top  ($($names.Count)): $((($names | Select-Object -First 6) -join ', '))" }
  }
  "loose comparison: $($ha.Count) top-level types | types with a difference: $($rep.Count) | members: $total"
  if ($Out) { $rep | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 $Out }
  return
}
$report = [ordered]@{}
function Top([string]$n) { ($n -split '\+')[0] }
$missingTypes = @($a.Keys | Where-Object { -not $b.ContainsKey($_) }); $newTypes = @($b.Keys | Where-Object { -not $a.ContainsKey($_) })
foreach ($t in ($a.Keys | Sort-Object)) {
  if (-not $b.ContainsKey($t)) { continue }
  $ma = $a[$t]; $mb = $b[$t]; $diff = @()
  foreach ($k in $ma.Keys) { if (-not $mb.ContainsKey($k)) { $diff += "- $k" } elseif ($ma[$k] -ne $mb[$k]) { $diff += "~ $k" } }
  foreach ($k in $mb.Keys) { if (-not $ma.ContainsKey($k)) { $diff += "+ $k" } }
  if ($diff.Count) { $report[$t] = $diff }
}
"reference types: $($a.Count) | current types: $($b.Count)"
"types only in reference (lost): $($missingTypes.Count)"; $missingTypes | Sort-Object | Group-Object { Top $_ } | ForEach-Object { "   LOST $($_.Name)  ($($_.Count) types)" }
"types only in current (new): $($newTypes.Count)"; $newTypes | Sort-Object | Group-Object { Top $_ } | ForEach-Object { "   NEW  $($_.Name)  ($($_.Count) types)" }
$byTop = $report.Keys | Group-Object { Top $_ }
"top-level types with differing members: $($byTop.Count)"
foreach ($g in $byTop) { $n = 0; foreach ($t in $g.Group) { $n += $report[$t].Count }; "   DIFF $($g.Name)  ($n members)" }
if ($Out) { [ordered]@{ lost = $missingTypes; new = $newTypes; diff = $report } | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 $Out }
