# Recovery 2026-11-22: show what differs inside given methods between two builds (loose bags: calls, fields, literals).
#   pwsh asm_show.ps1 <ref.dll> <cur.dll> "Type::method" ...
param([string]$Ref, [string]$Cur, [Parameter(ValueFromRemainingArguments = $true)][string[]]$What)
$src = Get-Content "$PSScriptRoot\asm_diff.ps1" -Raw
$code = [regex]::Match($src, "(?s)\`$code = @'\r?\n(.*?)\r?\n'@").Groups[1].Value
Add-Type -TypeDefinition $code -ReferencedAssemblies @('System.Text.RegularExpressions','System.Reflection.Metadata','System.Collections.Immutable','System.Reflection.Primitives','System.Reflection.Emit.ILGeneration','System.Linq','System.Collections','System.Runtime','System.IO.FileSystem','System.Runtime.Extensions','netstandard')
[AsmDiff]::Loose = $true
$a = [AsmDiff]::Read($Ref); $b = [AsmDiff]::Read($Cur)
foreach ($w in $What) {
  $type, $meth = $w -split '::'
  $ba = New-Object System.Collections.Generic.List[string]; $bb = New-Object System.Collections.Generic.List[string]
  foreach ($pair in @(@($a, $ba), @($b, $bb))) { $asm = $pair[0]; foreach ($t in $asm.Keys) { if ((($t -split '\+')[0]) -ne $type) { continue }; foreach ($k in $asm[$t].Keys) { if ($k -like "method $meth(*" -or ($meth -eq 'MoveNext' -and $k -like 'method MoveNext*')) { foreach ($x in ($asm[$t][$k] -split '\|')) { $pair[1].Add($x) } } } } }
  $ga = $ba | Group-Object -AsHashTable -AsString; $gb = $bb | Group-Object -AsHashTable -AsString; if (-not $ga) { $ga = @{} }; if (-not $gb) { $gb = @{} }
  "== $w   (ref items $($ba.Count), cur items $($bb.Count))"
  foreach ($k in ($ga.Keys + $gb.Keys | Sort-Object -Unique)) { $ca = if ($ga.ContainsKey($k)) { $ga[$k].Count } else { 0 }; $cb = if ($gb.ContainsKey($k)) { $gb[$k].Count } else { 0 }; if ($ca -ne $cb) { $s = "$k"; if ($s.Length -gt 90) { $s = $s.Substring(0, 90) }; "   ref x$ca  cur x$cb   $s" } }
}
